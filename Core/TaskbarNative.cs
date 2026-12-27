using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Watted.Core
{
    /// <summary>Położenie paska zadań i obszaru zegara, wykrywanie pełnego ekranu (Win32).</summary>
    public static class TaskbarNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        public enum Edge { Left = 0, Top = 1, Right = 2, Bottom = 3 }

        public sealed class TaskbarInfo
        {
            public RECT Bounds;
            public Edge Edge;
            public RECT? Tray;        // obszar ikon + zegara (jeśli udało się go znaleźć)
            public bool Visible;      // false, gdy pasek jest automatycznie schowany
            public bool Horizontal => Edge is Edge.Top or Edge.Bottom;
        }

        public static TaskbarInfo? Get()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return null;

            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
            if (SHAppBarMessage(ABM_GETTASKBARPOS, ref abd) == IntPtr.Zero) return null;

            var info = new TaskbarInfo { Edge = (Edge)abd.uEdge };
            if (!GetWindowRect(tray, out info.Bounds)) info.Bounds = abd.rc;

            // Pasek automatycznie chowany jest wtedy przesunięty prawie całkowicie poza ekran
            IntPtr mon = BarMonitor(info.Bounds, info.Edge);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(mon, ref mi))
            {
                var m = mi.rcMonitor;
                int visible = info.Edge switch
                {
                    Edge.Bottom => m.Bottom - Math.Max(info.Bounds.Top, m.Top),
                    Edge.Top => Math.Min(info.Bounds.Bottom, m.Bottom) - m.Top,
                    Edge.Left => Math.Min(info.Bounds.Right, m.Right) - m.Left,
                    _ => m.Right - Math.Max(info.Bounds.Left, m.Left),
                };
                info.Visible = visible >= 10;
            }
            else info.Visible = true;

            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero && GetWindowRect(notify, out var r) && r.Width > 20 && r.Height > 10 &&
                r.Left >= info.Bounds.Left - 2 && r.Right <= info.Bounds.Right + 2)
                info.Tray = r;

            return info;
        }

        /// <summary>
        /// Monitor paska. Schowany pasek prawie w całości leży już poza swoim ekranem - na sąsiednim, gdy jakiś tam jest -
        /// więc rozstrzyga miejsce tuż przed tym brzegiem, którym pasek trzyma się swojego.
        /// </summary>
        private static IntPtr BarMonitor(RECT r, Edge edge)
        {
            var (x, y) = BeforeBar(r, edge);
            return MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        }

        public static (int X, int Y) BeforeBar(RECT r, Edge edge)
        {
            const int before = 4;
            int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
            return edge switch
            {
                Edge.Top => (x, r.Bottom + before),
                Edge.Left => (r.Right + before, y),
                Edge.Right => (r.Left - before, y),
                _ => (x, r.Top - before),
            };
        }

        /// <summary>Monitor, do którego należy pasek (główny albo dodatkowy), także schowany.</summary>
        public static IntPtr BarMonitor(IntPtr bar)
        {
            if (bar == IntPtr.Zero || !GetWindowRect(bar, out var r)) return MonitorFromWindow(bar, MONITOR_DEFAULTTONEAREST);
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = TaskbarHandle() };
            var edge = SHAppBarMessage(ABM_GETTASKBARPOS, ref abd) != IntPtr.Zero ? (Edge)abd.uEdge : Edge.Bottom;
            // pasek na innym monitorze może stać przy innej krawędzi (Windows 10)
            return r.Width >= r.Height == edge is Edge.Top or Edge.Bottom ? BarMonitor(r, edge) : MonitorFromWindow(bar, MONITOR_DEFAULTTONEAREST);
        }

        /// <summary>Prostokąt monitora, do którego należy pasek.</summary>
        public static RECT BarScreen(IntPtr bar)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            return GetMonitorInfo(BarMonitor(bar), ref mi) ? mi.rcMonitor : default;
        }

        /// <summary>Czy na pierwszym planie jest aplikacja pełnoekranowa (gra, film, prezentacja).</summary>
        /// <param name="onBar">Liczy się tylko monitor z paskiem zadań: film na drugim ekranie mu nie przeszkadza.</param>
        public static bool IsFullscreenAppActive(bool onBar = false)
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                // Menu Start, wyszukiwanie, centrum powiadomień itp. to okna powłoki Windows na cały ekran -
                // to nie jest gra ani film, więc ich nie liczymy
                if (IsShellWindow(fg)) return false;

                if (onBar && MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST) != BarMonitor(TaskbarHandle())) return false;

                if (SHQueryUserNotificationState(out int state) == 0 && state is 3 or 4)
                    return true;

                // zmaksymalizowane okno (przy automatycznie chowanym pasku zajmuje cały ekran) albo okno z paskiem tytułu
                // to zwykła praca, a nie gra / film na pełnym ekranie
                if (IsZoomed(fg)) return false;
                long style = GetWindowLongPtr(fg, GWL_STYLE).ToInt64();
                if ((style & WS_CAPTION) == WS_CAPTION) return false;

                if (!GetWindowRect(fg, out var wr)) return false;
                IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(mon, ref mi)) return false;
                var m = mi.rcMonitor;
                return wr.Left <= m.Left && wr.Top <= m.Top && wr.Right >= m.Right && wr.Bottom >= m.Bottom;
            }
            catch { return false; }
        }

        private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "StartMenuExperienceHost", "SearchHost", "SearchApp", "SearchUI", "ShellExperienceHost",
            "ShellHost", "TextInputHost", "LockApp", "Widgets", "WidgetBoard", "WidgetService", "Watted",
        };
        private static readonly Dictionary<uint, (string Name, DateTime At)> ProcCache = new();

        private static bool IsShellWindow(IntPtr hwnd)
        {
            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            string c = cls.ToString();
            if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow"
                  or "XamlExplorerHostIslandWindow" or "TopLevelWindowForOverflowXamlIsland" or "NotifyIconOverflowWindow"
                  or "Xaml_WindowedPopupClass" or "ForegroundStaging" or "MultitaskingViewFrame" or "TaskSwitcherWnd")
                return true;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            if (!ProcCache.TryGetValue(pid, out var e) || (DateTime.Now - e.At).TotalMinutes > 5)
            {
                string name = "";
                try { using var p = Process.GetProcessById((int)pid); name = p.ProcessName; } catch { }
                if (ProcCache.Count > 200) ProcCache.Clear();
                e = (name, DateTime.Now);
                ProcCache[pid] = e;
            }
            return ShellProcesses.Contains(e.Name);
        }

        // ---------------------------------------------------------------- zdarzenia zmiany aktywnego okna

        public delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

        public static IntPtr HookForeground(WinEventDelegate callback) =>
            SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, callback, 0, 0, 0 /* OUTOFCONTEXT */);

        /// <summary>Ruch i zmiana rozmiaru okien z wątku podanego okna (chowany pasek jeździ).</summary>
        public static IntPtr HookMoves(IntPtr window, WinEventDelegate callback)
        {
            uint thread = GetWindowThreadProcessId(window, out uint pid);
            return SetWinEventHook(0x800B, 0x800B /*OBJECT_LOCATIONCHANGE*/, IntPtr.Zero, callback, pid, thread, 0);
        }

        public static void Unhook(IntPtr hook)
        {
            if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        }

        public static double DpiScale(IntPtr hwnd)
        {
            try { uint dpi = GetDpiForWindow(hwnd); return dpi > 0 ? dpi / 96.0 : 1.0; }
            catch { return 1.0; }
        }

        public static void PlaceTopmost(IntPtr hwnd, int x, int y)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        public static IntPtr TaskbarHandle() => FindWindow("Shell_TrayWnd", null);

        /// <summary>Pasek główny i paski na innych monitorach.</summary>
        public static IEnumerable<IntPtr> Taskbars()
        {
            var main = TaskbarHandle();
            if (main != IntPtr.Zero) yield return main;
            for (var h = IntPtr.Zero; (h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero;) yield return h;
        }

        public static void MakeToolWindow(IntPtr hwnd, bool topmost = true)
        {
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            if (topmost) ex |= WS_EX_TOPMOST;
            ex &= ~WS_EX_APPWINDOW;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        }

        /// <summary>Kliknięcia przechodzą przez okno do tego, co jest pod spodem (nakładka zablokowana).</summary>
        public static void SetClickThrough(IntPtr hwnd, bool on)
        {
            if (hwnd == IntPtr.Zero) return;
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex = on ? ex | WS_EX_TRANSPARENT | WS_EX_LAYERED : ex & ~WS_EX_TRANSPARENT;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        }

        private const long WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000;

        public static RECT WindowRect(IntPtr hwnd) => GetWindowRect(hwnd, out var r) ? r : default;

        /// <summary>Czy w Windows włączone jest "Automatycznie ukrywaj pasek zadań".</summary>
        public static bool IsAutoHide()
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray == IntPtr.Zero) return false;
            var abd = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
            return ((long)SHAppBarMessage(ABM_GETSTATE, ref abd) & ABS_AUTOHIDE) != 0;
        }

        /// <summary>Okno programu, które leży na samym wierzchu, a gdy żadnego nie ma - pulpit.</summary>
        public static IntPtr TopWindow()
        {
            for (var h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, 2 /*NEXT*/))
            {
                if (!IsWindowVisible(h) || IsIconic(h) || (GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) continue;
                if (DwmGetWindowAttribute(h, 14 /*CLOAKED*/, out int cloaked, 4) == 0 && cloaked != 0) continue;
                if (!GetWindowRect(h, out var r) || r.Width < 2 || r.Height < 2) continue;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != Environment.ProcessId && IsShellWindow(h)) continue;
                return h;
            }
            return GetShellWindow();
        }

        public static (int X, int Y) CursorPos() => GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

        // ---------------------------------------------------------------- P/Invoke

        private const uint ABM_GETTASKBARPOS = 5;
        private const uint ABM_GETSTATE = 4;
        private const long ABS_AUTOHIDE = 1;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8, WS_EX_APPWINDOW = 0x40000;

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT at, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetTopWindow(IntPtr parent);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint which);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr hmod, WinEventDelegate proc, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
        private const int GWL_STYLE = -16;
        private const long WS_CAPTION = 0x00C00000;
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }
}
