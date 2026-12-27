using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace Watted.Core
{
    /// <summary>Reguły rozpoznawania paska Windows (głośność / jasność) i tego, co go wywołało. Bez wywołań systemu - do testów.</summary>
    public static class OsdLogic
    {
        public enum Cause { Unknown, Brightness, Volume }

        private const long NoActivate = 0x08000000, Topmost = 0x8, ToolWindow = 0x80;

        public static bool IsOsdClass(string cls) => cls is "XamlExplorerHostIslandWindow" or "NativeHWNDHost";

        /// <summary>
        /// Windows 11: małe okno XAML bez tytułu, na środku w dolnej połowie ekranu. Windows 10: NativeHWNDHost przy lewej górnej krawędzi.
        /// Tej samej klasy są też duże okna (Alt+Tab, układy okien) - odpadają przez rozmiar i położenie.
        /// </summary>
        public static bool Matches(string cls, string title, long exStyle, (int L, int T, int R, int B) w, (int L, int T, int R, int B) mon, double scale)
        {
            if (!IsOsdClass(cls) || title.Length > 0 || (exStyle & Topmost) == 0) return false;
            if (scale <= 0) scale = 1;
            double width = (w.R - w.L) / scale, height = (w.B - w.T) / scale;
            if (width < 40 || height < 24) return false;
            if (cls == "NativeHWNDHost") return width <= 460 && height <= 260 && w.L - mon.L <= 140 * scale && w.T - mon.T <= 160 * scale;
            if ((exStyle & (NoActivate | ToolWindow)) == 0) return false;
            if (width > 520 || height > 170) return false;
            double off = Math.Abs((w.L + w.R) / 2.0 - (mon.L + mon.R) / 2.0);
            return off <= (mon.R - mon.L) * 0.04 && (w.T + w.B) / 2.0 > (mon.T + mon.B) / 2.0;
        }

        /// <summary>
        /// Ten sam pasek pokazuje też inne rzeczy (tryb samolotowy, kamera) - te zostają. Nasz zastępuje go tylko wtedy,
        /// gdy przed chwilą zmieniła się jasność albo głośność, albo gdy klawisz jasności jest dalej naciskany przy samym końcu skali.
        /// </summary>
        public static Cause Decide(long now, long brightAt, long brightOsdAt, bool volumeChanged)
        {
            if (brightAt > 0 && now - brightAt <= 800) return Cause.Brightness;
            if (volumeChanged) return Cause.Volume;
            if (brightOsdAt > 0 && now - brightOsdAt <= 4000) return Cause.Brightness;
            return Cause.Unknown;
        }

        /// <summary>Eksplorator pokazuje swój pasek także sam z siebie, zaraz po uruchomieniu - wtedy nikt o niego nie prosił.</summary>
        public static bool Starting(long now, long shellAt) => shellAt > 0 && now - shellAt <= 12_000;
    }

    /// <summary>
    /// Klawisze jasności laptopa obsługuje sprzęt - program ich nie widzi. Widzi za to zmianę jasności (powiadomienie zasilania)
    /// i chwilę, w której Windows pokazuje swój pasek. Wtedy chowamy jego pasek i pokazujemy własny.
    /// Nic nie chodzi w tle: tylko powiadomienia od Windows, i to wyłącznie przy włączonym pasku Watted.
    /// </summary>
    public sealed class OsdGuard : IDisposable
    {
        private const int WM_POWERBROADCAST = 0x0218, PBT_POWERSETTINGCHANGE = 0x8013, PBT_APMPOWERSTATUSCHANGE = 0x000A;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        // jasność ustawiona w planie zasilania (klawisze, suwak Windows) i bieżąca jasność ekranu
        private static readonly Guid PolicyBrightness = new("ADED5E82-B909-4619-9949-F5D71DAC0BCB");
        private static readonly Guid MonitorBrightness = new("8FFEE2C6-2D01-46BE-ADB9-398ADDC5B4FF");

        private readonly WinEventProc _proc;
        private readonly List<IntPtr> _power = new();
        private readonly List<string> _seen = new();
        private readonly uint _taskbarCreated;
        private IntPtr _hook;
        private uint _shell;            // Eksplorator, którego okien dotyczy _hook
        private long _shellAt;          // kiedy Eksplorator uruchomił się od nowa
        private DispatcherTimer? _wait;
        private int _bright = -1, _volume = -1;
        private bool _muted, _osdKnown, _disposed, _logged;
        private long _brightAt, _brightOsdAt, _sourceAt;

        /// <summary>Klawisz jasności: nowa jasność 0-100 (albo -1, gdy nieznana).</summary>
        public event Action<int>? BrightnessKey;
        /// <summary>Głośność zmieniona poza klawiaturą (np. przyciski słuchawek) - Windows chciał pokazać swój pasek.</summary>
        public event Action? VolumeShown;

        public OsdGuard(IntPtr hwnd)
        {
            _proc = OnShow;
            _taskbarCreated = ShellMessages.TaskbarCreated(hwnd);
            foreach (var g in new[] { PolicyBrightness, MonitorBrightness })
            {
                var id = g;
                var h = RegisterPowerSettingNotification(hwnd, ref id, 0);
                if (h != IntPtr.Zero) _power.Add(h);
            }
            RememberVolume();
            SystemControls.VolumeSet += RememberVolume;
            Hook();
        }

        private void Hook()
        {
            uint pid = Shell();
            if (pid == 0 || (pid == _shell && _hook != IntPtr.Zero)) return;
            if (_hook != IntPtr.Zero) { UnhookWinEvent(_hook); _shellAt = Environment.TickCount64; }
            _shell = pid;
            _hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, pid, 0, 0x2 /*bez własnych okien*/);
        }

        private static uint Shell()
        {
            var w = GetShellWindow();
            if (w == IntPtr.Zero) w = FindWindow("Shell_TrayWnd", null);
            if (w == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(w, out uint pid);
            return pid;
        }

        /// <summary>Eksplorator uruchomił się od nowa: nowe okna, a jego pasek mógł się już pokazać.</summary>
        private void OnShellRestarted()
        {
            _shellAt = Environment.TickCount64;
            Hook();
            Sweep();
            After(700, () => { Hook(); Sweep(); });
            After(2500, () => { Hook(); Sweep(); });
        }

        /// <summary>Pasek Windows, który jest już na ekranie, a jego pokazanie umknęło.</summary>
        private void Sweep()
        {
            if (_disposed) return;
            foreach (var cls in new[] { "XamlExplorerHostIslandWindow", "NativeHWNDHost" })
                for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero;)
                    if (IsWindowVisible(h)) OnShow(IntPtr.Zero, EVENT_OBJECT_SHOW, h, 0, 0, 0, 0);
        }

        /// <summary>Głośność znana Watted - żeby odróżnić zmianę zrobioną gdzie indziej.</summary>
        private void RememberVolume()
        {
            var v = SystemControls.Volume();
            _volume = v?.Level ?? -1;
            _muted = v?.Muted ?? false;
        }

        private bool VolumeChanged()
        {
            var v = SystemControls.Volume();
            return v is { } x && (x.Level != _volume || x.Muted != _muted);
        }

        /// <summary>Wiadomości okna głównego.</summary>
        public void OnMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (_disposed) return;
            if (msg == _taskbarCreated && msg != 0) { OnShellRestarted(); return; }
            if (msg != WM_POWERBROADCAST) return;
            int what = wParam.ToInt32();
            if (what == PBT_APMPOWERSTATUSCHANGE) { _sourceAt = Environment.TickCount64; return; }
            if (what != PBT_POWERSETTINGCHANGE || lParam == IntPtr.Zero) return;
            var id = Marshal.PtrToStructure<Guid>(lParam);
            bool policy = id == PolicyBrightness;
            if (!policy && id != MonitorBrightness) return;
            if (Marshal.ReadInt32(lParam, 16) < 4) return;
            OnBrightness(Marshal.ReadInt32(lParam, 20), policy);
        }

        internal void OnBrightness(int value, bool policy)
        {
            if (value is < 0 or > 100) return;
            bool first = _bright < 0;
            if (value == _bright) return;
            _bright = value;
            if (first) return;   // Windows zaraz po zapisaniu się podaje obecną wartość
            long now = Environment.TickCount64;
            if (now - SystemControls.OwnBrightnessAt < 1500) return;   // suwak w Watted
            _brightAt = now;
            Hook();
            Sweep();
            // pasek Windows schowany przed chwilą - kolejne naciśnięcia już go nie pokazują
            if (_brightOsdAt > 0 && now - _brightOsdAt <= 4000) { _brightOsdAt = now; Tell(); return; }
            // gdy pasek Windows był już rozpoznany, zmiana bez niego to czujnik światła albo suwak w szybkich ustawieniach
            if (_osdKnown || !policy) return;
            After(350, () =>
            {
                if (_osdKnown || (GetAsyncKeyState(0x01) & 0x8000) != 0 || Environment.TickCount64 - _sourceAt < 3000) return;
                if (!_logged)
                {
                    _logged = true;
                    Log.Write("Brightness bar of Windows not recognized, windows shown: " + (_seen.Count == 0 ? "none" : string.Join("; ", _seen)));
                }
                _brightOsdAt = Environment.TickCount64;   // przytrzymany klawisz: dalsze zmiany bez czekania
                Tell();
            });
        }

        private long _toldAt;
        private int _told = -1;

        /// <summary>Jeden klawisz to dwa zgłoszenia (zmiana jasności i pasek Windows) - nasz pasek dostaje jedno.</summary>
        private void Tell()
        {
            long now = Environment.TickCount64;
            if (_told == _bright && now - _toldAt < 120) return;
            _told = _bright;
            _toldAt = now;
            BrightnessKey?.Invoke(_bright);
        }

        private void OnShow(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (_disposed || obj != 0 || child != 0 || hwnd == IntPtr.Zero) return;
            try
            {
                var sb = new StringBuilder(64);
                if (GetClassName(hwnd, sb, sb.Capacity) == 0) return;
                string cls = sb.ToString();
                bool osd = OsdLogic.IsOsdClass(cls);
                bool watch = !_osdKnown && Environment.TickCount64 - _brightAt < 1000 && _seen.Count < 8;
                if (!osd && !watch) return;
                if (GetAncestor(hwnd, 1) != GetDesktopWindow() || !GetWindowRect(hwnd, out var r)) return;
                long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
                if (watch) _seen.Add($"{cls} {r.Right - r.Left}x{r.Bottom - r.Top} @{r.Left},{r.Top} ex {ex:X}");
                if (!osd) return;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref mi)) return;
                sb.Clear();
                GetWindowText(hwnd, sb, sb.Capacity);
                var m = mi.rcMonitor;
                if (!OwnThread(hwnd) && !OsdLogic.Matches(cls, sb.ToString(), ex, (r.Left, r.Top, r.Right, r.Bottom), (m.Left, m.Top, m.Right, m.Bottom), GetDpiForWindow(hwnd) / 96.0)) return;
                if (Take(hwnd)) return;
                // powiadomienie o jasności bywa kilka milisekund po pasku
                int tries = 0;
                _wait?.Stop();
                _wait = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(16) };
                _wait.Tick += (_, _) => { if (Take(hwnd) || ++tries >= 9) { _wait?.Stop(); _wait = null; } };
                _wait.Start();
            }
            catch (Exception e) { Log.Write("OSD", e); }
        }

        /// <summary>Pasek Windows od jasności albo głośności: chowamy go i pokazujemy własny. Inne (np. tryb samolotowy) zostają.</summary>
        private bool Take(IntPtr hwnd)
        {
            if (_disposed) return true;
            long now = Environment.TickCount64;
            var cause = OsdLogic.Decide(now, _brightAt, _brightOsdAt, VolumeChanged());
            if (cause == OsdLogic.Cause.Unknown)
            {
                if (!OsdLogic.Starting(now, _shellAt)) return false;
                ShowWindowAsync(hwnd, 0);
                return true;
            }
            ShowWindowAsync(hwnd, 0);
            if (!_osdKnown) { _osdKnown = true; Log.Write("OSD of Windows recognized: " + cause); }
            if (cause == OsdLogic.Cause.Brightness) { _brightOsdAt = now; Tell(); }
            else { RememberVolume(); VolumeShown?.Invoke(); }
            return true;
        }

        /// <summary>Windows 11 rysuje ten pasek w wątku o własnej nazwie - to pewniejsze niż rozmiar i położenie okna.</summary>
        private static bool OwnThread(IntPtr hwnd)
        {
            uint tid = GetWindowThreadProcessId(hwnd, out _);
            var h = OpenThread(0x0800 /*THREAD_QUERY_LIMITED_INFORMATION*/, false, tid);
            if (h == IntPtr.Zero) return false;
            try
            {
                if (GetThreadDescription(h, out var text) < 0 || text == IntPtr.Zero) return false;
                string name = Marshal.PtrToStringUni(text) ?? "";
                LocalFree(text);
                return name.StartsWith("HardwareConfirmator", StringComparison.Ordinal);
            }
            catch (EntryPointNotFoundException) { return false; }
            finally { CloseHandle(h); }
        }

        private static void After(int ms, Action run)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (_, _) => { t.Stop(); run(); };
            t.Start();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _wait?.Stop();
            SystemControls.VolumeSet -= RememberVolume;
            if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
            foreach (var h in _power) UnregisterPowerSettingNotification(h);
            _power.Clear();
            GC.KeepAlive(_proc);
        }

        // ------------------------------------------------------------------ Windows

        private delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint flags; }

        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, int flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string? title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
        [DllImport("kernel32.dll")] private static extern int GetThreadDescription(IntPtr thread, out IntPtr text);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    }
}
