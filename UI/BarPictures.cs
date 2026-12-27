using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Zegar z ikonami systemu, widżet i ikona Start rysowane do obrazów, które biblioteka wstawia w sam pasek zadań
    /// (<see cref="BarBoard"/>). Pasek zawsze ma gotowy ostatni obraz, więc przy wysuwaniu nic nie musi się dorysować.
    /// Ruch kursora nad obrazem wraca jako wiadomość do ukrytego okna.
    /// </summary>
    public sealed class BarPictures : IDisposable
    {
        private const int Message = 0x8000 + 0x57;
        private enum Pointer { Move = 1, Leave, Down, Up, Menu, Wheel, Bar }

        private readonly AppSettings _s;
        private readonly BarBoard _board;
        private readonly HwndSource _window;
        private readonly TaskbarNative.WinEventDelegate _foreground;
        private readonly IntPtr _hook;
        private readonly TrayRenderer _tray, _extra;
        private readonly WidgetRenderer _widget;
        private readonly StableWidth _width = new(TimeSpan.FromSeconds(6));
        private readonly Surface[] _surfaces = Enum.GetValues<BarPicture>().Select(p => new Surface(p)).ToArray();
        private BarLook _look = new();
        private Snapshot? _snap;
        private double _scale = 1;
        private bool _disposed;

        /// <summary>Kliknięcie: "quick", "clock", "bell" albo "widget".</summary>
        public event Action<string>? Clicked;
        public event Action? MenuRequested;

        public BarPictures(AppSettings settings, BarBoard board)
        {
            (_s, _board) = (settings, board);
            _tray = new TrayRenderer(() => _scale);
            _extra = new TrayRenderer(() => _scale);
            _widget = new WidgetRenderer(settings, () => _scale);
            _window = new HwndSource(new HwndSourceParameters("Watted bar") { ParentWindow = new IntPtr(-3) /*HWND_MESSAGE*/, WindowStyle = 0, Width = 0, Height = 0 });
            _window.AddHook(OnMessage);
            // Eksplorator nie ma uprawnień administratora, a Watted ma - bez tego Windows nie przepuści wiadomości
            ChangeWindowMessageFilterEx(_window.Handle, Message, 1 /*MSGFLT_ALLOW*/, IntPtr.Zero);
            _foreground = (_, _, _, _, _, _, _) => TrayFeed.Quiet = TaskbarNative.IsFullscreenAppActive(onBar: true);
            _hook = TaskbarNative.HookForeground(_foreground);
            TrayFeed.Changed += DrawTray;
            ThemeManager.SystemColorsChanged += Redraw;
            ThemeManager.Changed += Redraw;
            Loc.Changed += Redraw;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplay;
        }

        /// <summary>Okno, do którego pisze biblioteka.</summary>
        public IntPtr Window => _window.Handle;

        /// <summary>Zasobnik na ekranie (px) - nad nim stają panele; znany od pierwszego ruchu kursora nad nim.</summary>
        public (int L, int T, int R, int B)? TrayOnScreen { get; private set; }

        /// <summary>Prawy brzeg tła, na którym stoi zasobnik (px ekranu); null, dopóki biblioteka go nie poda.</summary>
        public int? BarRight { get; private set; }
        public event Action? BarMoved;

        /// <summary>Które obrazy są na pasku. Rysuje je od razu, żeby były gotowe, zanim biblioteka po nie sięgnie.</summary>
        public void Use(BarLook look, Snapshot? snap)
        {
            _look = look;
            if (look.IsWindows) BarRight = null;
            _snap = snap ?? _snap;
            _width.Reset();
            if (look.TrayPicture) TrayFeed.Join(this); else TrayFeed.Leave(this);
            Redraw();
        }

        public void Update(Snapshot snap)
        {
            _snap = snap;
            if (!TrayFeed.Quiet) DrawWidget();
        }

        private void OnDisplay(object? sender, EventArgs e) => _window.Dispatcher.BeginInvoke(new Action(Redraw), DispatcherPriority.Background);

        private void Redraw()
        {
            if (_disposed) return;
            if (_look.StartPicture) Draw(BarPicture.Start, StartIcons.Picture(_s, ThemeManager.TaskbarIsLight()), null);
            DrawTray();
            DrawWidget();
        }

        // ------------------------------------------------------------------ rysowanie

        /// <summary>Wysokość paska i przycisków na nim: jak w Windows, a przy zaokrąglonym pasku - w jego środku.</summary>
        private double Tall(out double scale)
        {
            var bar = TaskbarNative.TaskbarHandle();
            var r = TaskbarNative.WindowRect(bar);
            scale = bar == IntPtr.Zero ? _scale : TaskbarNative.DpiScale(bar);
            double bh = r.Height > 0 && r.Height < r.Width ? r.Height / scale : 48;
            return Math.Max(18, bh - 2 * Math.Max(4, _look.Kind == BarKind.Plain ? 0 : _look.Margin + 2));
        }

        private void DrawTray()
        {
            if (_disposed || !_look.TrayPicture) return;
            var data = TrayFeed.Ready();
            var d = _s.Tray;
            var (left, right) = d.Split();
            var ink = ThemeManager.TaskbarIsLight() ? Color.FromRgb(17, 24, 39) : Colors.White;
            double tall = Tall(out _);
            void One(TrayRenderer tray, BarPicture p, IReadOnlyList<TrayItem> items)
            {
                tray.Ink = ink;
                Draw(p, tray.Row(items, d, data) ?? new StackPanel { Width = 1 }, tall);
            }
            One(_tray, BarPicture.Tray, right);
            if (_look.ExtraPicture) One(_extra, BarPicture.Extra, left);
        }

        private void DrawWidget()
        {
            if (_disposed || !_look.WidgetPicture) return;
            var view = _widget.Build(_snap);
            view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            view.MinWidth = _width.Of((int)Math.Ceiling(view.DesiredSize.Width), DateTime.UtcNow);
            view.MaxHeight = Tall(out _);
            Draw(BarPicture.Widget, view, null);
        }

        private void Draw(BarPicture picture, FrameworkElement view, double? height)
        {
            _ = Tall(out _scale);
            try { _surfaces[(int)picture].Draw(view, height, _scale, _board); }
            catch (Exception ex) { Log.Write("Taskbar picture " + picture, ex); }
        }

        /// <summary>Jeden obraz: ostatnio narysowany widok i jego piksele - takie same nie idą na pasek drugi raz.</summary>
        private sealed class Surface
        {
            private readonly BarPicture _picture;
            private RenderTargetBitmap? _target;
            private byte[] _shown = Array.Empty<byte>(), _next = Array.Empty<byte>();
            private (int W, int H, int Dpi) _size;

            public Surface(BarPicture picture) => _picture = picture;

            public FrameworkElement? View { get; private set; }

            public void Draw(FrameworkElement view, double? height, double scale, BarBoard board)
            {
                int dpi = (int)Math.Round(96 * scale);
                VisualTreeHelper.SetRootDpi(view, new DpiScale(scale, scale));
                view.UseLayoutRounding = true;
                if (height is { } h) view.Height = Math.Round(h * scale) / scale;
                view.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                int w = (int)Math.Ceiling(view.DesiredSize.Width * scale - 0.01), tall = (int)Math.Round(view.DesiredSize.Height * scale);
                if (!BarBoard.Fits(w, tall)) return;
                view.Arrange(new Rect(0, 0, w / scale, tall / scale));
                View = view;

                var size = (w, tall, dpi);
                if (_target == null || size != _size) (_target, _size, _shown, _next) = (new RenderTargetBitmap(w, tall, dpi, dpi, PixelFormats.Pbgra32), size, Array.Empty<byte>(), new byte[w * tall * 4]);
                else _target.Clear();
                _target.Render(view);
                _target.CopyPixels(_next, w * 4, 0);
                if (_next.AsSpan().SequenceEqual(_shown)) return;
                board.Put(_picture, _next, w, tall, dpi);
                (_shown, _next) = (_next, _shown.Length == _next.Length ? _shown : new byte[_next.Length]);
            }
        }

        // ------------------------------------------------------------------ kursor

        private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg != Message || _disposed) return IntPtr.Zero;
            handled = true;
            static int Part(IntPtr v, int i) => (short)(v.ToInt64() >> (16 * i));
            int what = Part(w, 0);
            if (what == (int)Pointer.Bar) { BarRight = Part(l, 2); BarMoved?.Invoke(); return IntPtr.Zero; }
            var picture = (BarPicture)(what >> 8);
            if (!Enum.IsDefined(picture)) return IntPtr.Zero;
            try { OnPointer((Pointer)(what & 0xFF), picture, new Point(Part(w, 1) / _scale, Part(w, 2) / _scale), Part(w, 3), (Part(l, 0), Part(l, 1), Part(l, 2), Part(l, 3))); }
            catch (Exception ex) { Log.Write("Taskbar pointer", ex); }
            return IntPtr.Zero;
        }

        private void OnPointer(Pointer what, BarPicture picture, Point at, int wheel, (int L, int T, int R, int B) screen)
        {
            if (what == Pointer.Menu) { MenuRequested?.Invoke(); return; }
            if (picture == BarPicture.Widget) { if (what == Pointer.Down) Clicked?.Invoke("widget"); return; }
            if (picture == BarPicture.Tray) TrayOnScreen = OnBar(screen);

            var tray = picture == BarPicture.Tray ? _tray : _extra;
            var hit = what == Pointer.Leave ? null : ButtonAt(_surfaces[(int)picture].View as Panel, at.X);
            string? tag = hit?.Tag as string, key = hit?.Uid;
            if (what == Pointer.Wheel)
            {
                if (tag == "quick" && wheel != 0)
                {
                    SystemControls.ChangeVolume(wheel > 0 ? 2 : -2);
                    TrayFeed.Tick();
                }
                return;
            }
            string? pressed = what == Pointer.Down ? key : what == Pointer.Move && tray.Pressed == key ? key : null;
            if (tray.Hovered != key || tray.Pressed != pressed)
            {
                (tray.Hovered, tray.Pressed) = (key, pressed);
                DrawTray();
            }
            if (what == Pointer.Down && !string.IsNullOrEmpty(tag)) Clicked?.Invoke(tag);
        }

        /// <summary>Przycisk pod kursorem; odstęp między przyciskami należy do bliższego.</summary>
        private static FrameworkElement? ButtonAt(Panel? row, double x)
        {
            if (row == null || x < 0 || x > row.ActualWidth) return null;
            return row.Children.OfType<Border>().MinBy(b =>
            {
                double l = b.TranslatePoint(default, row).X, r = l + b.ActualWidth;
                return x < l ? l - x : x > r ? x - r : 0;
            });
        }

        /// <summary>Panel staje nad paskiem, a nie nad samym obrazem, który jest od niego niższy.</summary>
        private (int L, int T, int R, int B) OnBar((int L, int T, int R, int B) picture)
        {
            var bar = TaskbarNative.WindowRect(TaskbarNative.TaskbarHandle());
            int m = _look.Kind == BarKind.Plain ? 0 : (int)Math.Round(_look.Margin * _scale);
            return bar.Height > 0 && bar.Height < bar.Width ? (picture.L, bar.Top + m, picture.R, bar.Bottom - m) : picture;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            TaskbarNative.Unhook(_hook);
            TrayFeed.Changed -= DrawTray;
            TrayFeed.Leave(this);
            ThemeManager.SystemColorsChanged -= Redraw;
            ThemeManager.Changed -= Redraw;
            Loc.Changed -= Redraw;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplay;
            _window.Dispose();
        }

        [DllImport("user32.dll")] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr info);
    }
}
