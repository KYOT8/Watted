using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>
    /// Zaokrąglony pasek z odstępem tam, gdzie biblioteka nie działa (Windows 10, Windows na ARM): region okna paska. Schowany pasek
    /// nie ma regionu, żeby dało się go wysunąć kursorem przy krawędzi ekranu.
    /// </summary>
    public sealed class TaskbarRegion : IDisposable
    {
        private readonly Dictionary<IntPtr, (int W, int H)> _set = new();
        private readonly SeenTimer _timer;
        private readonly TaskbarNative.WinEventDelegate _moved;
        private (int Radius, int Margin, bool All)? _want;
        private IntPtr _hook, _hooked;

        public TaskbarRegion()
        {
            _timer = new SeenTimer(TimeSpan.FromSeconds(2), Check);
            _moved = (_, _, hwnd, _, _, _, _) => { if (_set.ContainsKey(hwnd)) Shape(hwnd); };
        }

        /// <summary>Kształt (px przy skali 100%) albo null - zwykły pasek.</summary>
        public void Apply((int Radius, int Margin, bool All)? shape)
        {
            if (shape == _want) return;
            _want = shape;
            Clear();
            if (shape == null) { _timer.Stop(); TaskbarNative.Unhook(_hook); _hook = _hooked = IntPtr.Zero; return; }
            _timer.Start();
            Check();
        }

        private void Check()
        {
            if (_want is not { } want) return;
            var main = TaskbarNative.TaskbarHandle();
            if (main != _hooked)
            {
                TaskbarNative.Unhook(_hook);
                _hook = main == IntPtr.Zero ? IntPtr.Zero : TaskbarNative.HookMoves(main, _moved);
                _hooked = main;
                _set.Clear();
            }
            foreach (var bar in TaskbarNative.Taskbars()) if (want.All || bar == main) Shape(bar);
        }

        private void Shape(IntPtr bar)
        {
            if (_want is not { } want) return;
            var r = TaskbarNative.WindowRect(bar);
            if (r.Width <= 0 || r.Height <= 0) return;
            var m = TaskbarNative.MonitorRect(bar);
            bool hidden = Math.Min(r.Right, m.Right) - Math.Max(r.Left, m.Left) < 10 || Math.Min(r.Bottom, m.Bottom) - Math.Max(r.Top, m.Top) < 10;
            var size = hidden ? (0, 0) : (r.Width, r.Height);
            // Eksplorator potrafi zdjąć region (np. po zmianie rozdzielczości)
            if (_set.TryGetValue(bar, out var last) && last == size && (hidden || GetWindowRgnBox(bar, out _) > 1)) return;
            _set[bar] = size;
            if (hidden) { SetWindowRgn(bar, IntPtr.Zero, true); return; }
            double dpi = TaskbarNative.DpiScale(bar);
            int thick = Math.Min(r.Width, r.Height), margin = Math.Min((int)Math.Round(want.Margin * dpi), Math.Max(0, thick / 2 - 8));
            int round = 2 * Math.Min((int)Math.Round(want.Radius * dpi), Math.Max(0, (thick - 2 * margin) / 2));
            var region = CreateRoundRectRgn(margin, margin, r.Width - margin + 1, r.Height - margin + 1, round, round);
            if (region != IntPtr.Zero && SetWindowRgn(bar, region, true) == 0) DeleteObject(region);   // po sukcesie region należy do systemu
        }

        private void Clear()
        {
            foreach (var bar in _set.Keys) SetWindowRgn(bar, IntPtr.Zero, true);
            _set.Clear();
        }

        public void Dispose() => Apply(null);

        /// <summary>Zwykły kształt wszystkich pasków (odinstalowanie).</summary>
        public static void RestoreDefault()
        {
            foreach (var bar in TaskbarNative.Taskbars())
                if (GetWindowRgnBox(bar, out _) > 1) SetWindowRgn(bar, IntPtr.Zero, true);
        }

        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
        [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr hwnd, out TaskbarNative.RECT box);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    }
}
