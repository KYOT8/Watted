using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Podgląd zasobnika na kawałku paska zadań. Pozycje przestawia się przeciąganiem (albo strzałkami na klawiaturze),
    /// a wyciągnięta poza pasek znika. Rysuje je ten sam kod, co na prawdziwym pasku.
    /// </summary>
    public sealed class TrayEditor : Grid
    {
        public static readonly DependencyProperty DesignProperty = DependencyProperty.Register(nameof(Design), typeof(string), typeof(TrayEditor),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((TrayEditor)d).Refresh()));
        public string Design { get => (string)GetValue(DesignProperty); set => SetValue(DesignProperty, value); }

        /// <summary>Zasobnik Watted; bez niego podgląd pokazuje ten z Windows i niczego nie da się przestawić.</summary>
        public static readonly DependencyProperty EditableProperty = DependencyProperty.Register(nameof(Editable), typeof(bool), typeof(TrayEditor),
            new PropertyMetadata(true, (d, _) => ((TrayEditor)d).Refresh()));
        public bool Editable { get => (bool)GetValue(EditableProperty); set => SetValue(EditableProperty, value); }

        public static readonly DependencyProperty HasBatteryProperty = DependencyProperty.Register(nameof(HasBattery), typeof(bool), typeof(TrayEditor),
            new PropertyMetadata(false, (d, _) => ((TrayEditor)d).Refresh()));
        public bool HasBattery { get => (bool)GetValue(HasBatteryProperty); set => SetValue(HasBatteryProperty, value); }

        private const double Bar = 48, MaxZoom = 1.35, Edge = 10, Away = 46;

        private sealed class Chip
        {
            public TrayItem Item;
            public Border Box = null!;
            public readonly TranslateTransform At = new();
            public double Width, X;
            public bool New = true;
        }

        private readonly Border _strip = new() { VerticalAlignment = VerticalAlignment.Bottom, BorderThickness = new Thickness(0, 1, 0, 0) };
        private readonly StackPanel _apps = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        private readonly Canvas _canvas = new();
        private readonly Dictionary<TrayItem, Chip> _chips = new();
        private readonly TrayRenderer _tray = new(() => 1) { Zoomed = true };
        private readonly DispatcherTimer _clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        private List<TrayItem> _order = new();
        private double _zoom = 1;

        private Chip? _held;
        private bool _moved, _away;
        private Point _down;
        private double _from;

        public TrayEditor()
        {
            Height = 150;
            ClipToBounds = true;
            _strip.Child = new Grid { Children = { _apps, _canvas } };
            Children.Add(_strip);
            SizeChanged += (_, _) =>
            {
                Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), 12, 12);
                Place(false);
            };
            _clock.Tick += (_, _) => { if (_held == null) Refresh(); };
            void Again() => Dispatcher.BeginInvoke(new Action(Refresh));
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) { _clock.Start(); ThemeManager.Changed += Again; Loc.Changed += Again; Refresh(); }
                else { _clock.Stop(); ThemeManager.Changed -= Again; Loc.Changed -= Again; Release(false); }
            };
        }

        private TrayDesign D => Editable ? TrayDesign.Parse(Design) : TrayDesign.Default;

        // ------------------------------------------------------------------ zawartość

        private void Refresh()
        {
            if (!IsVisible || _held != null) return;
            bool light = ThemeManager.TaskbarIsLight();
            _tray.Ink = light ? Color.FromRgb(17, 24, 39) : Colors.White;
            _strip.Background = Solid(light ? Color.FromArgb(0xF4, 0xF3, 0xF3, 0xF5) : Color.FromArgb(0xF4, 0x1C, 0x1D, 0x22));
            _strip.BorderBrush = Solid(light ? Color.FromArgb(0x18, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));

            var d = D;
            var data = TrayData.Read(d, DateTime.Now, WinTweaks.ClockSeconds, sample: true);
            _order = d.Items.Where(i => i != TrayItem.Battery || HasBattery).ToList();
            foreach (var gone in _chips.Keys.Except(_order).ToList()) { _canvas.Children.Remove(_chips[gone].Box); _chips.Remove(gone); }
            foreach (var item in _order)
            {
                if (!_chips.TryGetValue(item, out var c)) { _chips[item] = c = Make(item); _canvas.Children.Add(c.Box); }
                var face = item == TrayItem.Apps ? Apps() : _tray.Face(item, d, data)!;
                face.HorizontalAlignment = HorizontalAlignment.Center;
                c.Box.Child = face;
                c.Box.IsHitTestVisible = Editable;
                c.Box.Focusable = Editable;
                string name = NameOf(item);
                c.Box.ToolTip = name;
                AutomationProperties.SetName(c.Box, name);
                c.Box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            Place(true);
        }

        public static string NameOf(TrayItem item) => Loc.T("TrItem_" + item.ToString().ToLowerInvariant());

        /// <summary>Ikony aplikacji Windows zostają na swoim miejscu - na podglądzie strzałka i dwa kwadraty.</summary>
        private FrameworkElement Apps()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(new TextBlock { Text = "\uE70E", FontFamily = TrayRenderer.IconFont, FontSize = 12, Foreground = Solid(_tray.Ink), VerticalAlignment = VerticalAlignment.Center });
            for (int i = 0; i < 2; i++)
                row.Children.Add(new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(4), Background = Solid(_tray.Ink), Opacity = 0.38, Margin = new Thickness(9, 0, 0, 0) });
            return row;
        }

        private Chip Make(TrayItem item)
        {
            var c = new Chip { Item = item };
            var b = new Border
            {
                Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(1, 3, 1, 3), Height = Bar - 6, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1.5),
                BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, RenderTransform = c.At, FocusVisualStyle = null,
            };
            c.Box = b;
            void Paint()
            {
                bool light = ThemeManager.TaskbarIsLight(), held = _held == c && _moved;
                b.Background = held ? Solid(light ? Colors.White : Color.FromRgb(0x2E, 0x30, 0x36)) : b.IsMouseOver && Editable ? Solid(light ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent;
                b.BorderBrush = held || b.IsKeyboardFocused ? Solid(ThemeManager.AccentColor) : Brushes.Transparent;
            }
            b.MouseEnter += (_, _) => Paint();
            b.MouseLeave += (_, _) => Paint();
            b.GotKeyboardFocus += (_, _) => Paint();
            b.LostKeyboardFocus += (_, _) => Paint();
            b.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                b.Focus();
                _held = c;
                _moved = _away = false;
                _down = e.GetPosition(_canvas);
                _from = c.At.X;
                b.CaptureMouse();
            };
            b.MouseMove += (_, e) =>
            {
                if (_held != c) return;
                var p = e.GetPosition(_canvas);
                if (!_moved && Math.Abs(p.X - _down.X) < 4 && Math.Abs(p.Y - _down.Y) < 4) return;
                if (!_moved) { _moved = true; Panel.SetZIndex(b, 2); Paint(); }
                Drag(c, p);
            };
            b.MouseLeftButtonUp += (_, _) => { Release(true); Paint(); };
            b.LostMouseCapture += (_, _) => { if (_held == c) { Release(false); Paint(); } };
            b.KeyDown += (_, e) =>
            {
                int by = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
                if (by != 0)
                {
                    int at = _order.IndexOf(item), to = Math.Clamp(at + by, 0, _order.Count - 1);
                    if (to != at) { _order.RemoveAt(at); _order.Insert(to, item); Commit(); }
                }
                else if (e.Key == Key.Delete && TrayDesign.CanHide(item)) SetCurrentValue(DesignProperty, D.Toggle(item).ToString());
                else return;
                e.Handled = true;
            };
            return c;
        }

        // ------------------------------------------------------------------ miejsca

        private void Place(bool animate)
        {
            if (ActualWidth < 50 || _order.Count == 0) return;
            double total = _order.Sum(i => _chips[i].Box.DesiredSize.Width);
            _zoom = Math.Min(MaxZoom, (ActualWidth - 2 * Edge) / total);
            _strip.Height = Bar * MaxZoom;
            _canvas.LayoutTransform = new ScaleTransform(_zoom, _zoom);
            double width = ActualWidth / _zoom, x = width - Edge / _zoom - total, top = (Bar * MaxZoom / _zoom - Bar) / 2;
            foreach (var i in _order)
            {
                var c = _chips[i];
                c.Width = c.Box.DesiredSize.Width;
                Canvas.SetTop(c.Box, top);
                if (c != _held || !_moved) Slide(c, x, animate && !c.New);
                c.X = x;
                if (c.New) { c.New = false; if (animate && Anim.Enabled) c.Box.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))); }
                x += c.Width;
            }
            Icons(width - total);
        }

        private static void Slide(Chip c, double x, bool animate)
        {
            if (Math.Abs(c.X - x) < 0.1 && !animate) { c.At.BeginAnimation(TranslateTransform.XProperty, null); c.At.X = x; return; }
            if (!animate || !Anim.Enabled) { c.At.BeginAnimation(TranslateTransform.XProperty, null); c.At.X = x; }
            else c.At.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, TimeSpan.FromMilliseconds(190)) { EasingFunction = Motion.Out });
        }

        /// <summary>Kilka ikon aplikacji po lewej, o ile jest miejsce - żeby było widać, że to pasek zadań.</summary>
        private void Icons(double room)
        {
            int n = Math.Clamp((int)((room * _zoom - 40) / 44), 0, 5);
            var accent = ThemeManager.AccentColor;
            _apps.Margin = new Thickness(18, 0, 0, 0);
            _apps.Children.Clear();
            for (int i = 0; i < n; i++)
                _apps.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 16, 0), Background = Solid(i == 0 ? accent : _tray.Ink), Opacity = i == 0 ? 1 : 0.24 });
        }

        // ------------------------------------------------------------------ przeciąganie

        private void Drag(Chip c, Point p)
        {
            c.At.BeginAnimation(TranslateTransform.XProperty, null);
            c.At.X = _from + p.X - _down.X;
            double off = p.Y < 0 ? -p.Y : 0;
            c.At.Y = Math.Clamp(p.Y - _down.Y, (_strip.Height - ActualHeight) / _zoom, 0);   // zostaje w podglądzie
            bool away = off * _zoom > Away && TrayDesign.CanHide(c.Item);
            if (away != _away) { _away = away; c.Box.Opacity = away ? 0.45 : 1; }

            double center = c.At.X + c.Width / 2;
            var rest = _order.Where(i => i != c.Item).ToList();
            // sąsiad ustępuje, gdy niesiona pozycja minie jego środek
            double x = ActualWidth / _zoom - Edge / _zoom - _order.Sum(i => _chips[i].Width);
            int at = 0;
            foreach (var i in rest) { if (center > x + _chips[i].Width / 2 + (at >= _order.IndexOf(c.Item) ? c.Width : 0)) at++; x += _chips[i].Width; }
            rest.Insert(at, c.Item);
            if (rest.SequenceEqual(_order)) return;
            _order = rest;
            Place(true);
        }

        private void Release(bool done)
        {
            if (_held is not { } c) return;
            bool moved = _moved, away = _away;
            _held = null;
            _moved = _away = false;
            c.Box.ReleaseMouseCapture();
            Panel.SetZIndex(c.Box, 0);
            c.Box.Opacity = 1;
            if (!moved) return;
            if (Anim.Enabled) c.At.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(190)) { EasingFunction = Motion.Out, FillBehavior = FillBehavior.Stop });
            c.At.Y = 0;
            c.X = double.NaN;
            if (done && away) SetCurrentValue(DesignProperty, D.Toggle(c.Item).ToString());
            else if (done) Commit();
            Refresh();
        }

        /// <summary>Kolejność z podglądu do szkicu. Pozycja, której tu nie widać (bateria w komputerze bez niej), zostaje przy sąsiadach.</summary>
        private void Commit()
        {
            var d = D;
            var list = _order.ToList();
            for (int i = 0; i < d.Items.Count; i++)
                if (!list.Contains(d.Items[i])) list.Insert(i == 0 ? 0 : Math.Min(list.Count, list.IndexOf(d.Items[i - 1]) + 1), d.Items[i]);
            SetCurrentValue(DesignProperty, (d with { Items = list }).ToString());
        }

        private static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    }

    /// <summary>Kafelek z zegarem w jednym z układów - rysowany tak, jak stanie na pasku.</summary>
    public sealed class TrayClockSample : Decorator
    {
        private readonly TrayRenderer _tray = new(() => 1) { Zoomed = true };

        /// <summary>Jak <see cref="TrayVM.Clock"/>.</summary>
        public string Kind { get; set; } = "date";

        public TrayClockSample()
        {
            Height = 40;
            IsHitTestVisible = false;
            void Draw() => Dispatcher.BeginInvoke(new Action(Show));
            IsVisibleChanged += (_, _) =>
            {
                ThemeManager.Changed -= Draw;
                Loc.Changed -= Draw;
                if (!IsVisible) return;
                ThemeManager.Changed += Draw;
                Loc.Changed += Draw;
                Show();
            };
        }

        private void Show()
        {
            _tray.Ink = ((SolidColorBrush)FindResource("TextBrush")).Color;
            _ = Enum.TryParse<TrayDate>(Kind.TrimEnd('1'), true, out var date);
            var d = TrayDesign.Default with { Date = date, OneLine = Kind.EndsWith('1') };
            var face = _tray.Face(TrayItem.Clock, d, TrayData.Read(d, DateTime.Now, false))!;
            face.HorizontalAlignment = HorizontalAlignment.Center;
            face.VerticalAlignment = VerticalAlignment.Center;
            Child = new Viewbox { Child = face, StretchDirection = StretchDirection.DownOnly };
        }
    }
}
