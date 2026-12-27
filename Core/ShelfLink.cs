using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>
    /// Półka na pliki i widżety z plikami: mały osobny program (native/shelf), uruchamiany ze zwykłymi uprawnieniami (<see cref="AsUser"/>), bo do okien
    /// administratora Windows nie przepuszcza przeciąganych plików. Watted wysyła mu wygląd i teksty, resztę robi on sam.
    /// Kończy się razem z Watted, także po nagłym zamknięciu (zadanie Windows, do którego należy).
    /// </summary>
    public sealed class ShelfLink : IDisposable
    {
        private const string File = "Watted.Shelf.exe", WindowClass = "WattedShelf";
        internal const int Magic = 0x57534C46;

        private static IntPtr _job;
        private static int _id;         // działający program

        private readonly object _gate = new();
        private Process? _process;
        private string _look = "", _sent = "";
        private bool _wanted, _busy;
        private int _falls;

        public bool IsRunning { get { lock (_gate) return _process is { HasExited: false }; } }

        /// <summary>Czy okno należy do uruchomionego przez Watted programu półki.</summary>
        internal static bool IsOurs(IntPtr hwnd) => GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid != 0 && pid == Volatile.Read(ref _id);

        /// <summary>false: półka nie ruszyła albo sama się zamyka. Z wątku w tle.</summary>
        public event Action<bool>? Changed;

        /// <param name="look">Wygląd i teksty (<see cref="Text"/>); wysyłane tylko po zmianie.</param>
        public void Apply(bool on, string look)
        {
            lock (_gate)
            {
                if (on && !_wanted) _falls = 0;
                (_wanted, _look) = (on, look);
                if (_busy) return;      // trwająca praca sama zauważy zmianę
                _busy = true;
            }
            Task.Run(Work);
        }

        /// <summary>Wysuwa półkę na chwilę, żeby było widać, gdzie jest.</summary>
        public void Show() => Tell("show\t1\n");

        /// <summary>Jednorazowe polecenie, bez zmiany wyglądu.</summary>
        public void Tell(string text) => Task.Run(() => Send(text));

        public static string Text(IEnumerable<(string Key, string Value)> lines)
        {
            var b = new System.Text.StringBuilder();
            foreach (var (k, v) in lines) b.Append(k).Append('\t').Append(v.Replace('\t', ' ').Replace('\n', ' ')).Append('\n');
            return b.ToString();
        }

        private void Work()
        {
            for (;;)
            {
                bool on;
                string look;
                lock (_gate)
                {
                    (on, look) = (_wanted, _look);
                    bool there = _process is { HasExited: false };
                    if (on == there && (!on || look == _sent)) { _busy = false; return; }
                }
                try
                {
                    if (!on) { Stop(); continue; }
                    if (!IsRunning && !Start()) { Give(false); return; }
                    if (Send(look)) lock (_gate) _sent = look;
                    else if (IsRunning) { Log.Write("Shelf: no answer"); Give(false); return; }
                    else Thread.Sleep(300);
                    Changed?.Invoke(true);
                }
                catch (Exception ex)
                {
                    Log.Write("Shelf", ex);
                    Give(false);
                    return;
                }
            }

            void Give(bool ok)
            {
                lock (_gate) (_busy, _wanted) = (false, ok);
                Stop();
                Changed?.Invoke(ok);
            }
        }

        private bool Start()
        {
            if (++_falls > 4) { Log.Write("Shelf keeps closing"); return false; }
            string exe = Prepare();
            var p = AsUser.Start(exe, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (p == null) return false;
            if (_job == IntPtr.Zero) _job = Job();
            if (_job != IntPtr.Zero && !AssignProcessToJobObject(_job, p.Handle)) Log.Write("Shelf job: " + Marshal.GetLastWin32Error());
            Volatile.Write(ref _id, p.Id);
            lock (_gate) (_process, _sent) = (p, "");
            // zamknięta z zewnątrz wraca sama; po czterech razach Watted odpuszcza
            p.EnableRaisingEvents = true;
            p.Exited += (_, _) =>
            {
                bool again;
                string look;
                lock (_gate) (again, look) = (_wanted && ReferenceEquals(_process, p), _look);
                if (again) Task.Delay(1500).ContinueWith(_ => Apply(true, look));
            };
            return true;
        }

        private void Stop()
        {
            Process? p;
            lock (_gate) { p = _process; _process = null; _sent = ""; }
            if (p == null) return;
            try
            {
                if (!p.HasExited)
                {
                    if (Window(p.Id, WindowClass) is var w && w != IntPtr.Zero) PostMessage(w, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
                    if (!p.WaitForExit(800)) p.Kill();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            finally { p.Dispose(); }
        }

        /// <summary>Program półki obok Watted.exe, z tej samej wersji.</summary>
        private static string Prepare()
        {
            string path = Path.Combine(AppContext.BaseDirectory, File);
            using var s = typeof(ShelfLink).Assembly.GetManifestResourceStream(File) ?? throw new FileNotFoundException(File);
            using var m = new MemoryStream();
            s.CopyTo(m);
            var data = m.ToArray();
            if (System.IO.File.Exists(path) && System.IO.File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return path;
            System.IO.File.WriteAllBytes(path, data);
            return path;
        }

        private bool Send(string text)
        {
            Process? p;
            lock (_gate) p = _process;
            if (p == null) return false;
            IntPtr w = IntPtr.Zero;
            for (int i = 0; i < 80 && w == IntPtr.Zero && !p.HasExited; i++)
                if ((w = Window(p.Id, WindowClass)) == IntPtr.Zero) Thread.Sleep(50);
            if (w == IntPtr.Zero) return false;
            return Send(w, Magic, System.Text.Encoding.Unicode.GetBytes(text));
        }

        private static bool Send(IntPtr w, int kind, byte[] bytes)
        {
            var data = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
            try
            {
                Marshal.Copy(bytes, 0, data, bytes.Length);
                var c = new CopyData { Kind = new IntPtr(kind), Size = bytes.Length, Data = data };
                return SendMessageTimeout(w, 0x004A /*WM_COPYDATA*/, IntPtr.Zero, ref c, 2 /*ABORTIFHUNG*/, 3000, out _) != IntPtr.Zero;
            }
            finally { Marshal.FreeHGlobal(data); }
        }

        private static IntPtr Window(int process, string cls)
        {
            for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero;)
                if (GetWindowThreadProcessId(h, out uint pid) != 0 && pid == process) return h;
            return IntPtr.Zero;
        }

        private static IntPtr Job()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            var limits = new JobLimits { Flags = 0x2000 /*KILL_ON_JOB_CLOSE*/ };
            if (job != IntPtr.Zero && !SetInformationJobObject(job, 9 /*ExtendedLimitInformation*/, ref limits, Marshal.SizeOf<JobLimits>())) Log.Write("Shelf job limits: " + Marshal.GetLastWin32Error());
            return job;
        }

        public void Dispose()
        {
            lock (_gate) _wanted = false;
            Stop();
        }

        [StructLayout(LayoutKind.Sequential)] internal struct CopyData { public IntPtr Kind; public int Size; public IntPtr Data; }

        /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION: potrzebne są tylko flagi.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct JobLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinSet, MaxSet;
            public uint Active;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
            public ulong Io1, Io2, Io3, Io4, Io5, Io6;
            public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, ref CopyData l, uint flags, uint timeout, out IntPtr result);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JobLimits info, int size);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    }
}
