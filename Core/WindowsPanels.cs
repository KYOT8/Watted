using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Szybkie ustawienia i centrum powiadomień Windows otwierają się zawsze w prawym rogu ekranu. Przy doku ten róg jest pusty,
    /// więc przesuwamy je tak, żeby kończyły się równo z dokiem. Osobny wątek: przesunięcie ma zdążyć przed pierwszą klatką panelu.
    /// </summary>
    public sealed class WindowsPanels : IDisposable
    {
        private static readonly string[] Hosts = { "ShellHost", "ShellExperienceHost" };
        /// <summary>Odstęp panelu od krawędzi ekranu, taki sam w każdym Windows 11.</summary>
        private const int Pad = 12;

        private sealed class Panel { public int Gap = -1, Target = int.MinValue, Moves; public long Since; }

        private readonly Dictionary<IntPtr, Panel> _panels = new();
        private readonly Dictionary<uint, IntPtr[]> _hosts = new();
        private readonly TaskbarNative.WinEventDelegate _event;
        private readonly ManualResetEventSlim _ready = new();
        private uint _thread;
        private volatile int _right;
        private volatile bool _disposed;

        public WindowsPanels(int right)
        {
            _right = right;
            _event = OnEvent;
            new Thread(Run) { IsBackground = true, Name = "Windows panels" }.Start();
        }

        /// <summary>Prawy brzeg doku na ekranie (px).</summary>
        public int Right { get => _right; set => _right = value; }

        private void Run()
        {
            _thread = GetCurrentThreadId();
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);   // zakłada kolejkę wiadomości, zanim ktoś poprosi o koniec
            _ready.Set();
            var foreground = TaskbarNative.HookForeground(_event);
            foreach (var name in Hosts)
                foreach (var p in Process.GetProcessesByName(name))
                    using (p) Watch((uint)p.Id);
            while (!_disposed && GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref m);
            TaskbarNative.Unhook(foreground);
            foreach (var hooks in _hosts.Values) foreach (var h in hooks) TaskbarNative.Unhook(h);
        }

        /// <summary>Zdarzenia tylko z procesów, które rysują te panele - reszta systemu nic nie kosztuje.</summary>
        private void Watch(uint pid)
        {
            if (_hosts.ContainsKey(pid)) return;
            // pokazanie okna, zmiana miejsca, odsłonięcie
            _hosts[pid] = Array.ConvertAll(new uint[] { 0x8002, 0x800B, 0x8018 }, e => SetWinEventHook(e, e, IntPtr.Zero, _event, pid, 0, 0));
        }

        private void OnEvent(IntPtr hook, uint type, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || hwnd == IntPtr.Zero || _disposed) return;
            try { if (IsPanel(hwnd)) Place(hwnd); }
            catch (Exception ex) { Log.Write("Windows panel position", ex); }
        }

        private bool IsPanel(IntPtr hwnd)
        {
            var sb = new StringBuilder(64);
            GetClassName(hwnd, sb, sb.Capacity);
            string cls = sb.ToString();
            bool control = cls == "ControlCenterWindow";
            if (!control && cls != "Windows.UI.Core.CoreWindow") return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!_hosts.ContainsKey(pid))
            {
                using var p = Process.GetProcessById((int)pid);
                if (Array.IndexOf(Hosts, p.ProcessName) < 0) return false;
                Watch(pid);
            }
            if (control) return true;
            // w tym samym procesie są też dymki powiadomień - niskie, zostają w rogu
            return GetWindowRect(hwnd, out var r) && Monitor(hwnd, out var work) && r.Bottom - r.Top > (work.Bottom - work.Top) / 2;
        }

        private void Place(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out var r) || r.Right <= r.Left || !Monitor(hwnd, out var work)) return;
            if (MonitorFromWindow(hwnd, 2) != TaskbarNative.BarMonitor(TaskbarNative.TaskbarHandle())) return;
            if (!_panels.TryGetValue(hwnd, out var panel))
            {
                if (_panels.Count > 20) _panels.Clear();
                _panels[hwnd] = panel = new Panel();
            }
            double scale = TaskbarNative.DpiScale(hwnd);
            if (Target(r.Left, r.Right, work.Left, work.Right, _right, scale, ref panel.Gap, panel.Target) is not { } right) return;
            panel.Target = right;
            // gdyby Windows upierał się przy swoim miejscu, odpuszczamy
            long now = Environment.TickCount64;
            if (now - panel.Since > 1000) (panel.Since, panel.Moves) = (now, 0);
            if (++panel.Moves > 12) return;
            SetWindowPos(hwnd, IntPtr.Zero, right - (r.Right - r.Left), r.Top, 0, 0, 0x0001 | 0x0004 | 0x0010 | 0x0200 /*NOSIZE, NOZORDER, NOACTIVATE, NOOWNERZORDER*/);
        }

        /// <summary>
        /// Nowy prawy brzeg okna albo null, gdy ma zostać. Okno bywa równe z krawędzią ekranu (odstęp jest w środku) albo odsunięte -
        /// <paramref name="gap"/> pamięta, jak robi to ten Windows.
        /// </summary>
        /// <param name="dock">Prawy brzeg doku.</param>
        /// <param name="last">Brzeg z poprzedniego przesunięcia.</param>
        public static int? Target(int left, int right, int workLeft, int workRight, int dock, double scale, ref int gap, int last)
        {
            int pad = (int)Math.Round(Pad * scale), shift = Math.Min(0, dock - (workRight - pad));
            if (right != last && right <= workRight + 2 && right >= workRight - 2 * pad) gap = Math.Max(0, workRight - right);
            if (gap < 0) return null;       // nie wiadomo, skąd to okno wyszło
            int to = Math.Max(workRight - gap + shift, workLeft + (right - left));
            return to == right ? null : to;
        }

        private static bool Monitor(IntPtr hwnd, out RECT work)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            bool ok = GetMonitorInfo(MonitorFromWindow(hwnd, 2 /*NEAREST*/), ref mi);
            work = mi.rcWork;
            return ok;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _ready.Wait(1000);
            PostThreadMessage(_thread, 0x0012 /*WM_QUIT*/, IntPtr.Zero, IntPtr.Zero);
        }

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int max);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, TaskbarNative.WinEventDelegate proc, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG m, IntPtr h, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    }
}
