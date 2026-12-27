using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Watted.Core;
using static Watted.UI.Motion;

namespace Watted.UI
{
    /// <summary>
    /// Czarny ekran z zegarem: na OLED czarne punkty nie świecą, a godzina co minutę jest w innym miejscu.
    /// Znika po ruchu myszą, kliknięciu albo klawiszu. Dopóki stoi, widżety i pasek nic nie odświeżają (<see cref="ScreenState.Cover"/>).
    /// </summary>
    public sealed class OledClock
    {
        private const int Nudge = 8;    // px: drgnięcie myszy na biurku to jeszcze nie ruch

        private readonly List<Cover> _covers = new();
        private readonly SeenLitTimer _minute;
        private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(200) };
        private readonly Random _random = new();
        private Canvas? _room;
        private StackPanel? _clock;
        private TextBlock? _time, _date;
        private IntPtr _before;
        private (int X, int Y) _from, _last;
        private uint _input;
        private long _shown;

        public bool IsOpen => _covers.Count > 0;
        public event Action? Closed;

        public OledClock()
        {
            _minute = new SeenLitTimer(Tick);
            _watch.Tick += (_, _) => Look();
        }

        public void Open()
        {
            if (IsOpen) return;
            _before = GetForegroundWindow();
            _from = _last = TaskbarNative.CursorPos();
            _input = OledCare.LastInput();
            _shown = Environment.TickCount64;
            foreach (var s in System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary))
            {
                var c = new Cover(s.Bounds) { Content = s.Primary ? Clock() : null };
                c.PreviewKeyDown += (_, e) => { e.Handled = true; Close(); };
                c.PreviewMouseDown += (_, e) => { e.Handled = true; if (Settled) Close(); };
                c.Closed += (_, _) => Gone(c);
                _covers.Add(c);
                c.Show();
            }
            ScreenState.Cover(true);
            _covers[0].Activate();      // klawisz ma tylko zgasić zegar, a nie wpisać się w okno pod spodem
            _covers[0].Focus();
            Place(first: true);
            _minute.Start();
            _watch.Start();
        }

        /// <summary>Chwila na puszczenie przycisku, którym otwarto podgląd.</summary>
        private bool Settled => Environment.TickCount64 - _shown > 500;

        private void Look()
        {
            if (!ScreenState.Lit) return;
            uint input = OledCare.LastInput();
            if (input == _input) return;
            _input = input;
            var at = TaskbarNative.CursorPos();
            bool moved = at != _last, far = Math.Abs(at.X - _from.X) > Nudge || Math.Abs(at.Y - _from.Y) > Nudge;
            _last = at;
            if (!Settled) { _from = at; return; }
            // ruch bez zmiany miejsca kursora to klawisz, kółko albo dotyk
            if (far || !moved) Close();
        }

        private FrameworkElement Clock()
        {
            _time = new TextBlock { FontSize = 104, FontWeight = FontWeights.SemiBold, Foreground = Gray(0x9A), HorizontalAlignment = HorizontalAlignment.Center };
            _time.SetResourceReference(TextBlock.FontFamilyProperty, "NumberFont");
            _time.Typography.NumeralAlignment = FontNumeralAlignment.Tabular;
            _date = new TextBlock { FontSize = 20, Foreground = Gray(0x6C), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -8, 0, 0) };
            _date.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
            _clock = new StackPanel { Children = { _time, _date }, Opacity = 0 };
            return _room = new Canvas { Children = { _clock } };
        }

        private static Brush Gray(byte v)
        {
            var b = new SolidColorBrush(Color.FromRgb(v, v, v));
            b.Freeze();
            return b;
        }

        private void Tick()
        {
            if (_clock == null) return;
            // znika, przechodzi w inne miejsce i pokazuje się z nową godziną
            To(_clock, UIElement.OpacityProperty, 0, 700, InOut, done: () => { if (IsOpen) Place(first: false); });
        }

        private void Place(bool first)
        {
            if (_clock == null || _room == null || _time == null || _date == null) return;
            var now = DateTime.Now;
            var c = Loc.Culture;
            _time.Text = now.ToString("t", System.Globalization.CultureInfo.CurrentCulture);
            string day = now.ToString(c.TwoLetterISOLanguageName == "pl" ? "dddd, d MMMM" : "dddd, MMMM d", c);
            _date.Text = char.ToUpper(day[0], c) + day[1..];
            _clock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var (x, y) = Spot(_random, _clock.DesiredSize, new Size(_room.ActualWidth, _room.ActualHeight), first ? null : new Point(Canvas.GetLeft(_clock), Canvas.GetTop(_clock)));
            Canvas.SetLeft(_clock, x);
            Canvas.SetTop(_clock, y);
            To(_clock, UIElement.OpacityProperty, 1, 900, Out, first ? 350 : 0);
        }

        /// <summary>Miejsce na zegar: dowolne, byle nie na poprzednim. Za pierwszym razem środek ekranu.</summary>
        public static (double X, double Y) Spot(Random random, Size clock, Size room, Point? was)
        {
            double w = Math.Max(0, room.Width - clock.Width), h = Math.Max(0, room.Height - clock.Height);
            if (was is not { } p) return (w / 2, h / 2);
            double mx = Math.Min(48, w / 2), my = Math.Min(48, h / 2), x = p.X, y = p.Y;
            for (int i = 0; i < 12; i++)
            {
                x = mx + random.NextDouble() * (w - 2 * mx);
                y = my + random.NextDouble() * (h - 2 * my);
                if (Math.Abs(x - p.X) >= Math.Min(clock.Width, w / 3) || Math.Abs(y - p.Y) >= Math.Min(clock.Height, h / 3)) break;
            }
            return (Math.Round(x), Math.Round(y));
        }

        public void Close()
        {
            if (!IsOpen) return;
            var all = _covers.ToArray();
            _covers.Clear();
            Quiet();
            foreach (var c in all) c.Leave();
            if (GetForegroundWindow() is var now && all.Any(c => c.Handle == now) && _before != IntPtr.Zero) SetForegroundWindow(_before);
            Closed?.Invoke();
        }

        /// <summary>Okno zamknięte nie przez nas - reszta też ma zejść.</summary>
        private void Gone(Cover c)
        {
            if (!_covers.Remove(c)) return;
            if (IsOpen) { Close(); return; }
            Quiet();
            Closed?.Invoke();
        }

        private void Quiet()
        {
            _minute.Stop();
            _watch.Stop();
            (_room, _clock, _time, _date) = (null, null, null, null);
            ScreenState.Cover(false);
        }

        /// <summary>Równo z każdą pełną minutą, dopóki ekran świeci.</summary>
        private sealed class SeenLitTimer
        {
            private readonly DispatcherTimer _timer = new();
            private readonly Action _tick;

            public SeenLitTimer(Action tick)
            {
                _tick = tick;
                _timer.Tick += (_, _) => { Arm(); if (ScreenState.Lit) _tick(); };
            }

            public void Start() { Arm(); _timer.Start(); }
            public void Stop() => _timer.Stop();
            private void Arm() { var n = DateTime.Now; _timer.Interval = TimeSpan.FromMilliseconds(60040 - n.Second * 1000 - n.Millisecond); }
        }

        /// <summary>Czarne okno na cały jeden ekran, nad wszystkim.</summary>
        private sealed class Cover : Window
        {
            private readonly System.Drawing.Rectangle _screen;
            private DispatcherTimer? _fade;
            private double _alpha;

            public IntPtr Handle { get; private set; }

            public Cover(System.Drawing.Rectangle screen)
            {
                _screen = screen;
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                Background = Brushes.Black;
                Cursor = Cursors.None;
                Title = "Watted black screen";
                WindowStartupLocation = WindowStartupLocation.Manual;
                UseLayoutRounding = true;
                Left = Top = 0;
                Width = Height = 100;
                SourceInitialized += (_, _) =>
                {
                    Handle = new WindowInteropHelper(this).Handle;
                    SetWindowLongPtr(Handle, -20, new IntPtr(GetWindowLongPtr(Handle, -20).ToInt64() | 0x80080 /*LAYERED TOOLWINDOW*/));
                    Alpha(Anim.Enabled ? 0 : 1);
                    Fit();
                };
                Loaded += (_, _) => { Fit(); if (Anim.Enabled) Fade(1, 420, null); };
            }

            private void Fit() => SetWindowPos(Handle, new IntPtr(-1), _screen.X, _screen.Y, _screen.Width, _screen.Height, 0x10 /*NOACTIVATE*/);

            private void Alpha(double v)
            {
                _alpha = v;
                SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(255 * v), 2 /*LWA_ALPHA*/);
            }

            private void Fade(double to, int ms, Action? done)
            {
                _fade?.Stop();
                double from = _alpha;
                long start = Environment.TickCount64;
                var t = _fade = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
                t.Tick += (_, _) =>
                {
                    double p = Math.Min(1, (Environment.TickCount64 - start) / (double)ms);
                    Alpha(from + (to - from) * p);
                    if (p < 1) return;
                    t.Stop();
                    done?.Invoke();
                };
                t.Start();
            }

            public void Leave()
            {
                IsHitTestVisible = false;
                Cursor = null;
                if (Anim.Enabled) Fade(0, 160, Close); else Close();
            }

            [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
            [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
            [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint key, byte alpha, uint flags);
            [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    }
}
