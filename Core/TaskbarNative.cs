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
            IntPtr mon = MonitorFromWindow(tray, MONITOR_DEFAULTTONEAREST);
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
        /// Czy na pierwszym planie jest aplikacja pełnoekranowa (gra, film, prezentacja)
        /// na monitorze z paskiem zadań.
        /// </summary>
        public static bool IsFullscreenAppActive()
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                // Menu Start, wyszukiwanie, centrum powiadomień itp. to okna powłoki Windows na cały ekran -
                // to nie jest gra ani film, więc ich nie liczymy
                if (IsShellWindow(fg)) return false;

                if (SHQueryUserNotificationState(out int state) == 0 && state is 3 or 4)
                    return true;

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
        public const uint EVENT_OBJECT_REORDER = 0x8004;

        public static IntPtr HookForeground(WinEventDelegate callback) =>
            SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, callback, 0, 0, 0 /* OUTOFCONTEXT */);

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

        /// <summary>
        /// Ustawia pasek zadań jako właściciela okna. Okno podrzędne Windows zawsze trzyma nad
        /// właścicielem, więc gdy pasek wychodzi na wierzch (klawisz Windows, kliknięcie), widżet idzie razem z nim.
        /// Zwraca uchwyt paska (do wykrycia restartu Eksploratora).
        /// </summary>
        public static IntPtr AttachToTaskbar(IntPtr hwnd)
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero) SetWindowLongPtr(hwnd, GWLP_HWNDPARENT, tray);
            return tray;
        }

        public static IntPtr TaskbarHandle() => FindWindow("Shell_TrayWnd", null);

        public static void MakeToolWindow(IntPtr hwnd)
        {
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            ex &= ~WS_EX_APPWINDOW;
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
        }

        public static RECT WindowRect(IntPtr hwnd) => GetWindowRect(hwnd, out var r) ? r : default;

        public static (int X, int Y) CursorPos() => GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

        // ---------------------------------------------------------------- P/Invoke

        private const uint ABM_GETTASKBARPOS = 5;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
        private const int GWL_EXSTYLE = -20;
        private const int GWLP_HWNDPARENT = -8;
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
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    }
}
