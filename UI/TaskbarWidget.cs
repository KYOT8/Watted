using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Widżet jako małe okno nad paskiem - tylko tam, gdzie nie da się wstawić go w sam pasek (Windows 10, Windows na ARM).
    /// Stoi przy zegarze albo przy lewej krawędzi i rusza się razem z paskiem.
    /// </summary>
    public sealed class TaskbarWidget : Window
    {
        private readonly AppSettings _s;
        private readonly WidgetRenderer _render;
        private readonly StableWidth _stable = new(TimeSpan.FromSeconds(6));
        private readonly SeenTimer _timer;
        private readonly DispatcherTimer _raise;
        private readonly TaskbarNative.WinEventDelegate _event;
        private IntPtr _hwnd, _hook, _moves, _hooked;
        private DateTime _raiseUntil;
        private Snapshot? _last;
        private bool _off;

        public event Action? OpenRequested;
        public event Action? MenuRequested;

        public TaskbarWidget(AppSettings settings)
        {
            _s = settings;
            _render = new WidgetRenderer(settings, () => VisualTreeHelper.GetDpi(this).PixelsPerDip);
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            // prawie przezroczyste - inaczej puste miejsca nie łapałyby kliknięć
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            ShowInTaskbar = ShowActivated = Focusable = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "Watted widget";
            MouseLeftButtonDown += (_, _) => OpenRequested?.Invoke();
            MouseRightButtonUp += (_, _) => MenuRequested?.Invoke();
            SizeChanged += (_, _) => Place();

            // po kliknięciu paska albo klawiszu Windows pasek wychodzi na wierzch i przykrywa widżet - przez chwilę wraca on częściej
            _raise = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
            _raise.Tick += (_, _) => { if (DateTime.UtcNow > _raiseUntil) _raise.Stop(); Place(); };
            _event = (_, type, hwnd, _, _, _, _) =>
            {
                if (type != TaskbarNative.EVENT_SYSTEM_FOREGROUND && hwnd != _hooked) return;
                Place();
                if (type != TaskbarNative.EVENT_SYSTEM_FOREGROUND) return;
                _raiseUntil = DateTime.UtcNow.AddSeconds(3);
                _raise.Start();
            };
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                TaskbarNative.MakeToolWindow(_hwnd);
                _hook = TaskbarNative.HookForeground(_event);
            };
            _timer = new SeenTimer(TimeSpan.FromSeconds(1), Place);
            _timer.Start();
            ThemeManager.SystemColorsChanged += Rebuild;
            Loc.Changed += Rebuild;
            Closed += (_, _) => Detach();
        }

        public void Update(Snapshot snap)
        {
            _last = snap;
            Rebuild();
        }

        public void Rebuild()
        {
            if (_off) return;
            var view = _render.Build(_last);
            view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            view.MinWidth = _stable.Of((int)Math.Ceiling(view.DesiredSize.Width), DateTime.UtcNow);
            Content = view;
        }

        private void Place()
        {
            if (_hwnd == IntPtr.Zero || _off) return;
            try
            {
                var bar = TaskbarNative.Get();
                var handle = TaskbarNative.TaskbarHandle();
                if (handle != _hooked)
                {
                    TaskbarNative.Unhook(_moves);
                    _moves = handle == IntPtr.Zero ? IntPtr.Zero : TaskbarNative.HookMoves(handle, _event);
                    _hooked = handle;
                }
                bool show = bar is { Visible: true } && !TaskbarNative.IsFullscreenAppActive(onBar: true);
                Visibility = show ? Visibility.Visible : Visibility.Hidden;
                var me = TaskbarNative.WindowRect(_hwnd);
                if (!show || me.Width <= 0) return;
                double scale = TaskbarNative.DpiScale(_hwnd);
                var b = bar!.Bounds;
                int gap = (int)Math.Round(8 * scale), edge = _s.TbShape == "default" ? gap : (int)Math.Round((_s.TbMargin + 14) * scale), tray = (int)Math.Round(300 * scale), x, y;
                bool left = _s.WidgetAnchor == "left";
                if (bar.Horizontal)
                {
                    x = left ? b.Left + edge : (bar.Tray?.Left ?? b.Right - tray) - me.Width - gap;
                    (x, y) = (Math.Clamp(x, b.Left, Math.Max(b.Left, b.Right - me.Width)), b.Top + (b.Height - me.Height) / 2);
                }
                else
                {
                    y = left ? b.Top + edge : (bar.Tray?.Top ?? b.Bottom - tray) - me.Height - gap;
                    (x, y) = (b.Left + (b.Width - me.Width) / 2, Math.Clamp(y, b.Top, Math.Max(b.Top, b.Bottom - me.Height)));
                }
                TaskbarNative.PlaceTopmost(_hwnd, x, y);
            }
            catch (Exception ex) { Log.Write("Widget position", ex); }
        }

        private void Detach()
        {
            if (_off) return;
            _off = true;
            _timer.Stop();
            _raise.Stop();
            TaskbarNative.Unhook(_hook);
            TaskbarNative.Unhook(_moves);
            ThemeManager.SystemColorsChanged -= Rebuild;
            Loc.Changed -= Rebuild;
        }
    }
}
