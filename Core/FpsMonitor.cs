using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Licznik klatek na sekundę dla programu na pierwszym planie - jak w nakładkach do gier, bez wstrzykiwania
    /// czegokolwiek do gry. Watted nasłuchuje zdarzeń systemowych (ETW) o wyświetleniu klatki: DXGI
    /// (DirectX 10/11/12) i D3D9. Sesja działa tylko wtedy, gdy nakładka z licznikiem jest włączona.
    /// Gry na Vulkanie i OpenGL bez warstwy DXGI nie są liczone.
    /// </summary>
    public sealed class FpsMonitor : IDisposable
    {
        private const string SessionName = "Watted-FPS";
        private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        private static readonly Guid D3D9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
        private const int DxgiPresentStart = 42, D3D9PresentStart = 1;

        private ulong _session, _trace = InvalidTrace;
        private Thread? _thread;
        private EventRecordCallback? _callback;
        private IntPtr _loggerName;
        private readonly object _gate = new();
        // proces → znaczniki czasu ostatnich klatek (pierścień)
        private readonly Dictionary<int, FrameRing> _frames = new();
        private volatile bool _running;

        public bool IsRunning => _running;
        public string? Error { get; private set; }

        public bool Start()
        {
            if (_running) return true;
            try
            {
                StopExisting();
                var props = Properties(out int size);
                try
                {
                    int r = StartTraceW(out _session, SessionName, props);
                    if (r != 0) throw new InvalidOperationException("StartTrace " + r);
                }
                finally { Marshal.FreeHGlobal(props); }

                Enable(DxgiProvider);
                Enable(D3D9Provider);

                _callback = OnEvent;
                _loggerName = Marshal.StringToHGlobalUni(SessionName);
                var log = new EventTraceLogfile
                {
                    LoggerName = _loggerName,
                    ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                    EventRecordCallback = Marshal.GetFunctionPointerForDelegate(_callback),
                };
                _trace = OpenTraceW(ref log);
                if (_trace == InvalidTrace) throw new InvalidOperationException("OpenTrace " + Marshal.GetLastWin32Error());

                _running = true;
                _thread = new Thread(() =>
                {
                    var handles = new[] { _trace };
                    int r = ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
                    if (r != 0 && _running) Log.Write("FPS ProcessTrace " + r);
                }) { IsBackground = true, Name = "Watted.Fps" };
                _thread.Start();
                Log.Write("FPS monitor started");
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                Log.Write("FPS monitor", ex);
                Stop();
                return false;
            }
        }

        private void Enable(Guid provider)
        {
            var g = provider;
            int r = EnableTraceEx2(_session, ref g, 1 /* ENABLE_PROVIDER */, 4 /* informacje */, 0, 0, 0, IntPtr.Zero);
            if (r != 0) Log.Write($"FPS enable {provider}: {r}");
        }

        public void Stop()
        {
            _running = false;
            try
            {
                if (_session != 0)
                {
                    var props = Properties(out _);
                    try { ControlTraceW(_session, null, props, 1 /* STOP */); }
                    finally { Marshal.FreeHGlobal(props); }
                    _session = 0;
                }
                if (_trace != InvalidTrace)
                {
                    CloseTrace(_trace);
                    _trace = InvalidTrace;
                }
                _thread?.Join(1000);
            }
            catch (Exception ex) { Log.Write("FPS stop", ex); }
            finally
            {
                _thread = null;
                if (_loggerName != IntPtr.Zero) { Marshal.FreeHGlobal(_loggerName); _loggerName = IntPtr.Zero; }
                lock (_gate) _frames.Clear();
            }
        }

        /// <summary>Sesja po poprzednim uruchomieniu (np. po awarii) - zamykamy ją, zanim zaczniemy nową.</summary>
        private static void StopExisting()
        {
            var props = Properties(out _);
            try { ControlTraceW(0, SessionName, props, 1); }
            finally { Marshal.FreeHGlobal(props); }
        }

        /// <summary>Klatki na sekundę programu (ostatnia sekunda); null - program nie wyświetla klatek przez DirectX.</summary>
        public double? Fps(int pid)
        {
            lock (_gate)
            {
                if (!_frames.TryGetValue(pid, out var ring)) return null;
                long now = Stopwatch.GetTimestamp();
                int n = ring.CountSince(now - Stopwatch.Frequency);
                if (n == 0 && now - ring.Last > Stopwatch.Frequency * 2) return null;
                return n;
            }
        }

        /// <summary>Klatki programu, którego okno jest teraz na pierwszym planie.</summary>
        public (double? Fps, string Process) Foreground()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid == 0 || pid == Environment.ProcessId) return (null, "");
            var fps = Fps((int)pid);
            if (fps == null) return (null, "");
            string name = "";
            try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
            return (fps, name);
        }

        private void OnEvent(IntPtr record)
        {
            // EVENT_RECORD: EventHeader.ProcessId @12, ProviderId @24, EventDescriptor.Id @40
            try
            {
                ushort id = (ushort)Marshal.ReadInt16(record, 40);
                if (id != DxgiPresentStart && id != D3D9PresentStart) return;
                var provider = Marshal.PtrToStructure<Guid>(record + 24);
                if (!(id == DxgiPresentStart && provider == DxgiProvider) && !(id == D3D9PresentStart && provider == D3D9Provider)) return;
                int pid = Marshal.ReadInt32(record, 12);
                long now = Stopwatch.GetTimestamp();
                lock (_gate)
                {
                    if (!_frames.TryGetValue(pid, out var ring))
                    {
                        if (_frames.Count > 64) Prune(now);
                        _frames[pid] = ring = new FrameRing();
                    }
                    ring.Add(now);
                }
            }
            catch { /* callback ETW nie może rzucić wyjątku */ }
        }

        private void Prune(long now)
        {
            var old = new List<int>();
            foreach (var (pid, ring) in _frames)
                if (now - ring.Last > Stopwatch.Frequency * 10) old.Add(pid);
            foreach (var pid in old) _frames.Remove(pid);
        }

        public void Dispose() => Stop();

        /// <summary>Ostatnie 1024 klatki (wystarczy do 1000 kl./s).</summary>
        private sealed class FrameRing
        {
            private readonly long[] _t = new long[1024];
            private int _next, _count;
            public long Last;

            public void Add(long t)
            {
                _t[_next] = t;
                _next = (_next + 1) % _t.Length;
                if (_count < _t.Length) _count++;
                Last = t;
            }

            public int CountSince(long since)
            {
                int n = 0;
                for (int i = 1; i <= _count; i++)
                {
                    long t = _t[(_next - i + _t.Length) % _t.Length];
                    if (t < since) break;
                    n++;
                }
                return n;
            }
        }

        // ------------------------------------------------------------------ ETW

        private const ulong InvalidTrace = ulong.MaxValue;
        private const uint ProcessTraceModeRealTime = 0x00000100, ProcessTraceModeEventRecord = 0x10000000;
        private const int PropertiesSize = 120, NameSpace = 1024;

        /// <summary>EVENT_TRACE_PROPERTIES + miejsce na nazwę sesji.</summary>
        private static IntPtr Properties(out int size)
        {
            size = PropertiesSize + NameSpace;
            IntPtr p = Marshal.AllocHGlobal(size);
            for (int i = 0; i < size; i++) Marshal.WriteByte(p, i, 0);
            Marshal.WriteInt32(p, 0, size);                 // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);                   // Wnode.ClientContext: QPC
            Marshal.WriteInt32(p, 44, 0x00020000);          // Wnode.Flags: WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64);                  // BufferSize (KB)
            Marshal.WriteInt32(p, 52, 4);                   // MinimumBuffers
            Marshal.WriteInt32(p, 56, 16);                  // MaximumBuffers
            Marshal.WriteInt32(p, 64, 0x00000100);          // LogFileMode: EVENT_TRACE_REAL_TIME_MODE
            Marshal.WriteInt32(p, 68, 1);                   // FlushTimer (s)
            Marshal.WriteInt32(p, 116, PropertiesSize);     // LoggerNameOffset
            return p;
        }

        [StructLayout(LayoutKind.Explicit, Size = 448)]
        private struct EventTraceLogfile
        {
            [FieldOffset(8)] public IntPtr LoggerName;
            [FieldOffset(28)] public uint ProcessTraceMode;
            [FieldOffset(424)] public IntPtr EventRecordCallback;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void EventRecordCallback(IntPtr record);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int StartTraceW(out ulong handle, string name, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int ControlTraceW(ulong handle, string? name, IntPtr properties, uint code);

        [DllImport("advapi32.dll")]
        private static extern int EnableTraceEx2(ulong handle, ref Guid provider, uint control, byte level, ulong any, ulong all, uint timeout, IntPtr parameters);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern ulong OpenTraceW(ref EventTraceLogfile logfile);

        [DllImport("advapi32.dll")]
        private static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        private static extern int CloseTrace(ulong handle);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }
}
