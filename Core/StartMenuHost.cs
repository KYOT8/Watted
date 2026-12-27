using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Watted.Core
{
    /// <summary>Okna Windows 11, których wygląd ustawia biblioteka Watted.</summary>
    public enum StartWindow { Menu, Search, Taskbar }

    /// <summary>
    /// Proces menu Start w Windows 11, okna wyszukiwania albo paska zadań (Eksplorator). Podłączenie idzie przez udokumentowane
    /// InitializeXamlDiagnosticsEx - Windows sam wczytuje wskazaną bibliotekę do wskazanego procesu. Pliki leżą w ProgramData\Watted:
    /// zapis tylko dla administratorów, odczyt także dla aplikacji ze Sklepu, bo tak działają menu Start i wyszukiwanie. Folder i wpis
    /// w rejestrze są wspólne: znikają, gdy nie używa ich już żaden z nich.
    /// </summary>
    public sealed class StartMenuHost : IStartHost
    {
        /// <param name="Name">Proces.</param>
        /// <param name="Package">Pakiet Windows, do którego należy; proces może mieć w nim własny folder tymczasowy.</param>
        /// <param name="Rules">Plik z zasadami dla biblioteki.</param>
        /// <param name="Report">Dziennik biblioteki.</param>
        /// <param name="Copy">Jego kopia obok dziennika Watted.</param>
        private sealed record Target(string Name, string Package, string Rules, string Report, string Copy);

        private static readonly Target[] All =
        {
            new("StartMenuExperienceHost", "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy", "rules.txt", "watted-start.log", "start-menu.log"),
            new("SearchHost", "MicrosoftWindows.Client.CBS_cw5n1h2txyewy", "search.txt", "watted-search.log", "search-menu.log"),
            new("explorer", "", "taskbar.txt", "watted-taskbar.log", "taskbar.log"),
        };

        private readonly StartWindow _window;
        private readonly Target _is;

        public StartMenuHost(StartWindow window = StartWindow.Menu) => (_window, _is) = (window, All[(int)window]);

        /// <summary>W zasadach zamiast ścieżki biblioteki - zna ją dopiero <see cref="Install"/>.</summary>
        public const string LibraryHere = "{library}";

        private const string Library = "Watted.Start";
        private const string XamlDebug = @"SOFTWARE\Microsoft\XAML\Debug";
        private static readonly Guid Class = new("5252785f-5a49-48fe-8755-c0c5301f2510");

        public static bool Supported => WinTweaks.IsWindows11 && RuntimeInformation.OSArchitecture == Architecture.X64;

        /// <summary>W Windows działa już nowe okno wyszukiwania (proces ShellHost, wprowadzane stopniowo od jesieni 2026); tego Watted jeszcze nie zmienia.</summary>
        public static bool NewSearch
        {
            get
            {
                for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "ShellUXFrameWindowClass", null)) != IntPtr.Zero;)
                    try
                    {
                        _ = GetWindowThreadProcessId(h, out uint pid);
                        using var p = Process.GetProcessById((int)pid);
                        if (p.ProcessName.Equals("ShellHost", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
                return false;
            }
        }

        public const string ViewKey = @"Software\Microsoft\Windows\CurrentVersion\Start";

        /// <summary>Widok wszystkich aplikacji wybrany w samym menu Start: 0 kategorie, 1 siatka, 2 lista.</summary>
        public static int AppsView => WinTweaks.GetDword(ViewKey, "AllAppsViewMode") ?? 0;

        private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Watted");

        /// <summary>Zostały zasady po włączonym stylu (np. Watted zakończyło się nagle).</summary>
        public static bool HasLeftovers => File.Exists(Path.Combine(Folder, All[0].Rules)) || File.Exists(Path.Combine(Folder, All[1].Rules));

        /// <summary>Wygląd Windows i żadnych plików po stylu (odinstalowanie).</summary>
        public static void RestoreDefault()
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var window in Enum.GetValues<StartWindow>())
            {
                var host = new StartMenuHost(window);
                if (host.Find() is { } p && host.Report(p).Length > 0) host.Restart(p);
                host.Cleanup();
            }
            // bibliotekę paska trzyma jeszcze Eksplorator (już nic nie robi) - Windows usunie ją przy następnym uruchomieniu
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.GetFiles(Folder)) MoveFileEx(f, null, 4 /*DELAY_UNTIL_REBOOT*/);
            MoveFileEx(Folder, null, 4);
        }

        public TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

        public StartProcess? Find()
        {
            if (_window == StartWindow.Taskbar)
            {
                // okna folderów mogą mieć osobny proces: liczy się ten z paskiem zadań
                try
                {
                    if (GetWindowThreadProcessId(TaskbarNative.TaskbarHandle(), out uint pid) == 0) return null;
                    using var p = Process.GetProcessById((int)pid);
                    return p.ProcessName.Equals(_is.Name, StringComparison.OrdinalIgnoreCase) ? new StartProcess(p.Id, p.StartTime) : null;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
            }
            int session = Process.GetCurrentProcess().SessionId;
            StartProcess? found = null;
            foreach (var p in Process.GetProcessesByName(_is.Name))
            {
                try { if (found == null && p.SessionId == session && !p.HasExited) found = new StartProcess(p.Id, p.StartTime); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                finally { p.Dispose(); }
            }
            return found;
        }

        // ------------------------------------------------------------------ pliki

        /// <summary>Każde okno ma osobny wątek, a folder jest wspólny.</summary>
        private static readonly object Disk = new();

        public string Install(string rules) { lock (Disk) return Prepare(rules); }

        private string Prepare(string rules)
        {
            var dll = Read();
            string name = Library + "." + Convert.ToHexString(SHA256.HashData(dll))[..8] + ".dll";
            string path = Path.Combine(Folder, name);

            rules = rules.Replace(LibraryHere, path);
            if (_ready == path && File.Exists(path)) { Write(rules); return path; }

            var dir = new DirectoryInfo(Folder);
            if (dir.Exists && !OwnedByAdmins(dir)) dir.Delete(true);
            dir.Create();
            var access = new DirectorySecurity();
            // administratorzy i system - wszystko; użytkownicy i aplikacje ze Sklepu - odczyt i uruchamianie
            access.SetSecurityDescriptorSddlForm("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)(A;OICI;0x1200a9;;;AC)(A;OICI;0x1200a9;;;S-1-15-2-2)");
            dir.SetAccessControl(access);

            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(dll)) File.WriteAllBytes(path, dll);
            Write(rules);
            foreach (var old in dir.GetFiles(Library + ".*.dll").Where(f => f.Name != name))
                try { old.Delete(); } catch { /* używana przez działające jeszcze menu */ }
            return _ready = path;
        }

        /// <summary>Folder i biblioteka przygotowane przez to uruchomienie Watted, wspólne dla wszystkich okien; kolejne zmiany to już tylko zasady.</summary>
        private static string? _ready;

        /// <summary>Podmiana całego pliku: menu nigdy nie przeczyta połowy zasad.</summary>
        private void Write(string rules)
        {
            string file = Path.Combine(Folder, _is.Rules), next = file + ".new";
            File.WriteAllText(next, rules, new UTF8Encoding(false));
            for (int i = 0; ; i++)
            {
                try { File.Move(next, file, true); return; }
                // biblioteka właśnie czyta poprzednie zasady
                catch (Exception ex) when (i < 10 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(20); }
            }
        }

        private static byte[] Read()
        {
            using var s = typeof(StartMenuHost).Assembly.GetManifestResourceStream(Library + ".dll") ?? throw new FileNotFoundException(Library + ".dll");
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }

        private static bool OwnedByAdmins(DirectoryInfo dir)
        {
            try
            {
                var owner = dir.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(System.Security.Principal.SecurityIdentifier))?.Value;
                return owner is "S-1-5-32-544" or "S-1-5-18";
            }
            catch (UnauthorizedAccessException) { return false; }
        }

        /// <summary>Folder tymczasowy procesu menu: w nowszych wydaniach Windows 11 zwykły, w starszych własny folder aplikacji.</summary>
        private string[] ReportFiles()
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (_is.Package.Length == 0) return new[] { Path.Combine(local, "Temp"), Path.GetTempPath() }.Select(d => Path.Combine(d, _is.Report)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string package = Path.Combine(local, "Packages", _is.Package);
            return new[] { Path.Combine(local, "Temp"), Path.GetTempPath(), Path.Combine(package, @"AC\Temp"), Path.Combine(package, "TempState") }
                .Select(d => Path.Combine(d, _is.Report)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public string Report(StartProcess p)
        {
            foreach (var path in ReportFiles())
            {
                try
                {
                    var f = new FileInfo(path);
                    if (!f.Exists || f.Length > 1 << 20 || f.LastWriteTime < p.Started) continue;
                    using var s = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    var text = s.ReadToEnd();
                    if (StartReport.Parse(text).Pid == p.Pid) { Keep(text); return text; }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return "";
        }

        private string _kept = "";

        /// <summary>Kopia obok dziennika Watted: układ menu z tego wydania Windows, potrzebny przy zgłoszeniach i nowych wersjach.</summary>
        private void Keep(string text)
        {
            if (text == _kept) return;
            _kept = text;
            try { File.WriteAllText(Copy, "Windows " + Build() + "\n" + text); }
            catch (IOException) { }
        }

        private string Copy => Path.Combine(Log.Folder, _is.Copy);

        /// <summary>Kopia dziennika ma już pełny opis układu okna z tego wydania Windows, zrobiony przy otwartym oknie (z wymiarami).</summary>
        public bool Described
        {
            get
            {
                try { return File.ReadAllText(Copy) is var t && t.StartsWith("Windows " + Build() + "\n", StringComparison.Ordinal) && Regex.IsMatch(t, @"\ntree\t\d+\t[^\t\n]+\t-?\d+\t-?\d+\t[1-9]\d*\t[1-9]"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            }
        }

        /// <summary>Wydanie Windows z numerem poprawki (np. 26200.8524) - układ menu zmienia się także w poprawkach.</summary>
        private static string Build()
        {
            return Environment.OSVersion.Version.Build + "." + Revision();
        }

        private static int Revision()
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return k?.GetValue("UBR") is int v ? v : 0;
        }

        /// <summary>Przewijane menu Start z jesieni 2025 (poprawka KB5067036 dla 24H2 i 25H2, w nowszych od początku).</summary>
        public static bool NewMenu => Environment.OSVersion.Version.Build is var b && (b > 26200 || (b is 26100 or 26200 && Revision() >= 7019));

        public void Cleanup() { lock (Disk) Clean(); }

        private void Clean()
        {
            foreach (var path in ReportFiles().Append(Path.Combine(Folder, _is.Rules)))
                try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            // inne okno dalej ma swój styl
            if (All.Any(t => File.Exists(Path.Combine(Folder, t.Rules)))) return;
            _ready = null;

            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using (var k = root.OpenSubKey(XamlDebug, true))
                {
                    if (k?.GetValue("Watted") != null)
                    {
                        k.DeleteValue("DisableCompositionDiag", false);
                        k.DeleteValue("Watted", false);
                    }
                }
                using (var k = root.OpenSubKey(XamlDebug))
                    if (k is { ValueCount: 0, SubKeyCount: 0 }) root.DeleteSubKey(XamlDebug, false);
            }
            catch (Exception ex) { Log.Write("Start menu registry", ex); }

            // biblioteka jest wolna dopiero po końcu procesu menu, a z Eksploratora wychodzi razem z nim
            for (int i = 0; i < (_inExplorer ? 1 : 10) && Directory.Exists(Folder); i++)
            {
                try { Directory.Delete(Folder, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }

        // ------------------------------------------------------------------ podłączenie

        private static bool _inExplorer;

        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
        private delegate int InitializeXamlDiagnosticsEx(string endPoint, uint pid, string? diagnostics, string library, Guid clsid, string? data);

        public int Connect(int pid, string dll)
        {
            Quiet();
            Watch(pid);
            if (_window == StartWindow.Taskbar) _inExplorer = true;
            // po udanym podłączeniu Windows ignoruje kolejne prośby z tego samego wątku, więc każda idzie z nowego
            int result = NotFound;
            Exception? error = null;
            var t = new Thread(() => { try { result = Ask(pid, dll); } catch (Exception ex) { error = ex; } }) { IsBackground = true, Name = "XAML diagnostics" };
            t.Start();
            t.Join();
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            return result;
        }

        private static int Ask(int pid, string dll)
        {
            string xaml = Path.Combine(Environment.SystemDirectory, "Windows.UI.Xaml.dll");
            var module = NativeLibrary.Load(xaml);
            try
            {
                var init = Marshal.GetDelegateForFunctionPointer<InitializeXamlDiagnosticsEx>(NativeLibrary.GetExport(module, "InitializeXamlDiagnosticsEx"));
                // okno zgłasza się pod kolejnym numerem; pierwszy wolny kanał to właściwe
                int hr = NotFound;
                for (int i = 1; i <= 64 && hr == NotFound; i++) hr = init("VisualDiagConnection" + i, (uint)pid, "", dll, Class, null);
                return hr;
            }
            finally { NativeLibrary.Free(module); }
        }

        private const int NotFound = unchecked((int)0x80070490);

        /// <summary>
        /// Wyłącza w diagnostyce XAML część kompozycji: Watted jej nie używa, a przy kilku wątkach okien potrafi zamknąć proces.
        /// Wartość znika razem ze stylem (<see cref="Cleanup"/>).
        /// </summary>
        private static void Quiet()
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var k = root.CreateSubKey(XamlDebug, true);
                if (k.GetValue("DisableCompositionDiag") != null) return;
                k.SetValue("DisableCompositionDiag", 1, RegistryValueKind.DWord);
                k.SetValue("Watted", 1, RegistryValueKind.DWord);
            }
            catch (Exception ex) { Log.Write("Start menu registry", ex); }
        }

        // ------------------------------------------------------------------ proces

        /// <summary>Biblioteka paska ma w Eksploratorze ukryte okno o nazwie z numerem wydania.</summary>
        public bool Present(StartProcess p)
        {
            if (_window != StartWindow.Taskbar) return false;
            for (int n = 4; n <= StartMenuRules.Library; n++)
                for (var h = IntPtr.Zero; (h = FindWindowEx(new IntPtr(-3) /*HWND_MESSAGE*/, h, BarBoard.WindowClass + n, null)) != IntPtr.Zero;)
                    if (GetWindowThreadProcessId(h, out uint owner) != 0 && owner == p.Pid) return true;
            return false;
        }

        /// <summary>Menu i wyszukiwanie wracają same po chwili. Eksploratora Watted nie zamyka: biblioteka oddaje pasek bez tego.</summary>
        public void Restart(StartProcess p)
        {
            if (_window == StartWindow.Taskbar) return;
            try
            {
                using var proc = Process.GetProcessById(p.Pid);
                if (!proc.ProcessName.Equals(_is.Name, StringComparison.OrdinalIgnoreCase)) return;
                proc.Kill();
                proc.WaitForExit(2000);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { /* już zamknięte */ }
        }

        /// <summary>Okno menu istnieje cały czas; zamknięte jest tylko ukryte przez kompozytor.</summary>
        public bool IsOpen(int pid)
        {
            for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "Windows.UI.Core.CoreWindow", null)) != IntPtr.Zero;)
                if (GetWindowThreadProcessId(h, out uint owner) != 0 && owner == pid && IsWindowVisible(h)
                    && DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out int cloaked, sizeof(int)) == 0 && cloaked == 0) return true;
            return false;
        }

        private SafeWaitHandle? _watched;
        private int _watchedPid;

        /// <summary>Uchwyt procesu trzymany od podłączenia - bez niego po zamknięciu nie widać już przyczyny.</summary>
        private SafeWaitHandle Watch(int pid)
        {
            if (_watched is { IsInvalid: false } && _watchedPid == pid) return _watched;
            _watched?.Dispose();
            _watchedPid = pid;
            return _watched = OpenProcess(0x00100000 /*SYNCHRONIZE*/ | 0x1000 /*QUERY_LIMITED_INFORMATION*/, false, pid);
        }

        public bool Crashed(int pid) =>
            _watchedPid != pid || _watched is not { IsInvalid: false } h || !GetExitCodeProcess(h, out uint code) || (code >> 28) == 0xC;

        public bool IsSuspended(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.Threads.Count > 0 && p.Threads.Cast<ProcessThread>()
                    .All(t => t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.Suspended);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
        }

        public long Memory(int pid)
        {
            try { using var p = Process.GetProcessById(pid); return p.PrivateMemorySize64; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return 0; }
        }

        public StartWait Wait(StartProcess p, WaitHandle signal, int ms)
        {
            var h = Watch(p.Pid);
            if (h.IsInvalid) return StartWait.Exited;
            using var process = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(h.DangerousGetHandle(), ownsHandle: false) };
            return WaitHandle.WaitAny(new[] { signal, process }, ms) switch { 0 => StartWait.Signal, 1 => StartWait.Exited, _ => StartWait.Timeout };
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeWaitHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string from, string? to, uint flags);
        [DllImport("kernel32.dll")]
        private static extern bool GetExitCodeProcess(SafeWaitHandle process, out uint code);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }
}
