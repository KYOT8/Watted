using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Wybór stylu całego programu: karty z miniaturą okna w kolorach stylu.
    /// Używany na stronie Wygląd i przy pierwszym uruchomieniu.
    /// </summary>
    public sealed class StylePicker : Panel
    {
        public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
            nameof(Selected), typeof(string), typeof(StylePicker),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((StylePicker)d).Sync()));

        /// <summary>Klucz wybranego stylu (AppStyles).</summary>
        public string Selected { get => (string)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

        private const double Gap = 12, MinCard = 148;
        private readonly List<(string Key, RadioButton Card, TextBlock Name)> _cards = new();
        private bool _syncing;

        public StylePicker()
        {
            string group = "Style" + GetHashCode().ToString(CultureInfo.InvariantCulture);
            foreach (var st in AppStyles.All)
            {
                var name = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                var body = new StackPanel();
                body.Children.Add(new StylePreview { Style2 = st, Height = 92 });
                body.Children.Add(name);
                var card = new RadioButton { GroupName = group, Content = body };
                card.SetResourceReference(StyleProperty, "OptionCard");
                card.Margin = new Thickness(0);
                string key = st.Key;
                card.Checked += (_, _) => { if (!_syncing) SetCurrentValue(SelectedProperty, key); };
                _cards.Add((key, card, name));
                Children.Add(card);
            }
            Texts();
            Loaded += (_, _) => { Loc.Changed -= Texts; Loc.Changed += Texts; Texts(); Sync(); };
            Unloaded += (_, _) => Loc.Changed -= Texts;
        }

        private void Texts()
        {
            foreach (var (key, card, name) in _cards)
            {
                name.Text = Loc.T("Style_" + key);
                System.Windows.Automation.AutomationProperties.SetName(card, name.Text);
            }
        }

        private void Sync()
        {
            _syncing = true;
            try { foreach (var (key, card, _) in _cards) card.IsChecked = key == Selected; }
            finally { _syncing = false; }
        }

        // karty równej szerokości: tyle w rzędzie, ile się mieści
        private int Columns(double width)
        {
            int n = Math.Max(1, InternalChildren.Count);
            if (double.IsInfinity(width)) return n;
            int c = Math.Clamp((int)((width + Gap) / (MinCard + Gap)), 1, n);
            if (n == 5 && c == 4) c = 3;   // 3 + 2 wygląda równiej niż 4 + 1
            return c;
        }

        protected override Size MeasureOverride(Size available)
        {
            int c = Columns(available.Width);
            double w = double.IsInfinity(available.Width) ? 180 : Math.Max(0, (available.Width - Gap * (c - 1)) / c);
            double h = 0, row = 0;
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                InternalChildren[i].Measure(new Size(w, double.PositiveInfinity));
                row = Math.Max(row, InternalChildren[i].DesiredSize.Height);
                if (i % c == c - 1 || i == InternalChildren.Count - 1) { h += row + (h > 0 ? Gap : 0); row = 0; }
            }
            return new Size(double.IsInfinity(available.Width) ? w * c + Gap * (c - 1) : available.Width, h);
        }

        protected override Size ArrangeOverride(Size final)
        {
            int c = Columns(final.Width);
            double w = Math.Max(0, (final.Width - Gap * (c - 1)) / c), y = 0;
            for (int i = 0; i < InternalChildren.Count; i += c)
            {
                double row = 0;
                for (int k = i; k < Math.Min(i + c, InternalChildren.Count); k++) row = Math.Max(row, InternalChildren[k].DesiredSize.Height);
                for (int k = i; k < Math.Min(i + c, InternalChildren.Count); k++) InternalChildren[k].Arrange(new Rect((k - i) * (w + Gap), y, w, row));
                y += row + Gap;
            }
            return final;
        }
    }

    /// <summary>Miniatura okna Watted w kolorach stylu.</summary>
    public sealed class StylePreview : FrameworkElement
    {
        public AppStyle? Style2 { get; init; }

        private static Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

        protected override void OnRender(DrawingContext dc)
        {
            if (Style2 is not { } s) return;
            double w = ActualWidth, h = ActualHeight;
            if (w < 40 || h < 40) return;
            var edge = new Pen(B(s.Border), 1);
            edge.Freeze();
            var box = new Rect(0.5, 0.5, w - 1, h - 1);
            dc.PushClip(new RectangleGeometry(box, 7, 7));
            dc.DrawRectangle(B(s.Bg), null, new Rect(0, 0, w, h));
            double side = Math.Round(w * 0.25);
            dc.DrawRectangle(B(s.Sidebar), null, new Rect(0, 0, side, h));
            // menu
            for (int i = 0; i < 4; i++)
            {
                double y = 14 + i * 14;
                if (i == 1) dc.DrawRoundedRectangle(B(s.Button), null, new Rect(5, y - 5, side - 10, 13), 3, 3);
                dc.DrawRoundedRectangle(B(i == 1 ? s.Accent : s.Track), null, new Rect(9, y - 1, 5, 5), 1.5, 1.5);
                dc.DrawRoundedRectangle(B(i == 1 ? s.Text : s.Thumb), null, new Rect(18, y, Math.Max(4, side - 18 - (i == 2 ? 14 : 10)), 3), 1.5, 1.5);
            }
            double x = side + 9, cw = w - x - 9;
            dc.DrawRoundedRectangle(B(s.Text), null, new Rect(x, 11, cw * 0.34, 4), 2, 2);
            // pierwszy ekran: laptop z wykresem poboru mocy
            double top = 23, ch = h - top - 9, half = (cw - 7) / 2;
            dc.DrawRoundedRectangle(B(s.Card), edge, new Rect(x, top, half, ch), 5, 5);
            dc.DrawRoundedRectangle(B(s.Card), edge, new Rect(x + half + 7, top, half, ch), 5, 5);
            var c = new Point(x + half / 2, top + ch / 2);
            double u = Math.Min(half, ch) / 50;
            Point At(double px, double py) => new(c.X + px * u, c.Y + py * u);
            Shape(dc, B(s.Thumb), null, At(-13, 5), At(8, 13), At(17, 3), At(-4, -4));
            Shape(dc, B(s.Bg), new Pen(B(s.Thumb), 1.2), At(-4, -5), At(17, 2), At(20, -12), At(0, -19));
            Shape(dc, null, new Pen(B(s.Accent), 1.8), At(-1.5, -9), At(4, -11), At(8, -5), At(12, -8), At(17.4, -4.5));
            // wiersze i przycisk
            double rx = x + half + 7 + 8, rw = half - 16;
            dc.DrawRoundedRectangle(B(s.Text), null, new Rect(rx, top + 10, rw * 0.7, 3), 1.5, 1.5);
            dc.DrawRoundedRectangle(B(s.Muted), null, new Rect(rx, top + 18, rw * 0.95, 3), 1.5, 1.5);
            dc.DrawRoundedRectangle(B(s.Accent), null, new Rect(rx, top + ch - 19, rw * 0.62, 10), 3, 3);
            dc.Pop();
            dc.DrawRoundedRectangle(null, edge, box, 7, 7);
        }

        /// <summary>Wielokąt z wypełnieniem albo sama łamana (bez pędzla).</summary>
        private static void Shape(DrawingContext dc, Brush? fill, Pen? pen, params Point[] p)
        {
            var g = new StreamGeometry();
            using (var o = g.Open())
            {
                o.BeginFigure(p[0], fill != null, fill != null);
                o.PolyLineTo(p.Skip(1).ToArray(), true, true);
            }
            g.Freeze();
            pen?.Freeze();
            dc.DrawGeometry(fill, pen, g);
        }
    }

    /// <summary>Miniatura pulpitu Windows (okno i pasek zadań) - jak wyglądałby Windows w wybranym stylu.</summary>
    public sealed class WindowsStylePreview : FrameworkElement
    {
        public static readonly DependencyProperty StyleKeyProperty = DependencyProperty.Register(
            nameof(StyleKey), typeof(string), typeof(WindowsStylePreview), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty OnProperty = DependencyProperty.Register(
            nameof(On), typeof(bool), typeof(WindowsStylePreview), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
        public string StyleKey { get => (string)GetValue(StyleKeyProperty); set => SetValue(StyleKeyProperty, value); }
        public bool On { get => (bool)GetValue(OnProperty); set => SetValue(OnProperty, value); }

        private static Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

        protected override void OnRender(DrawingContext dc)
        {
            var s = AppStyles.Get(StyleKey);
            double w = ActualWidth, h = ActualHeight;
            if (w < 40 || h < 30) return;
            // wyłączone: niebieski Windows, włączone: kolory stylu
            string accent = On ? s.Accent : "#4CA3E0", win = On ? s.Card : "#2B2F36", bar = On ? s.Sidebar : "#20242B", line = On ? s.Thumb : "#565C66";
            string desk = On ? (s.Light ? "#CFCFC9" : s.Hover) : "#3A4A5E";
            var box = new Rect(0.5, 0.5, w - 1, h - 1);
            dc.PushClip(new RectangleGeometry(box, 7, 7));
            dc.DrawRectangle(B(desk), null, new Rect(0, 0, w, h));
            var r = new Rect(w * 0.2, h * 0.16, w * 0.6, h * 0.5);
            dc.DrawRoundedRectangle(B(win), null, r, 4, 4);
            dc.DrawRoundedRectangle(B(line), null, new Rect(r.X + 7, r.Y + 8, r.Width * 0.42, 3), 1.5, 1.5);
            dc.DrawRoundedRectangle(B(accent), null, new Rect(r.Right - 7 - r.Width * 0.3, r.Bottom - 14, r.Width * 0.3, 7), 2.5, 2.5);
            dc.DrawRectangle(B(bar), null, new Rect(0, h - 13, w, 13));
            for (int i = 0; i < 5; i++)
                dc.DrawRoundedRectangle(B(i == 1 ? accent : line), null, new Rect(w / 2 - 27 + i * 11, h - 10, 7, 7), 2, 2);
            dc.Pop();
            var pen = new Pen((Brush)(TryFindResource("CardBorderBrush") ?? Brushes.Gray), 1);
            dc.DrawRoundedRectangle(null, pen, box, 7, 7);
        }
    }

    /// <summary>Rząd próbek koloru: pierwsza to kolor domyślny, dalej gotowe kolory i kolor z Windows.</summary>
    public sealed class AccentPicker : WrapPanel
    {
        public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
            nameof(Selected), typeof(string), typeof(AccentPicker),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((AccentPicker)d).Sync()));
        public string Selected { get => (string)GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }

        /// <summary>Pierwsza próbka to bieżący kolor całego Watted, a nie kolor stylu.</summary>
        public bool FromApp { get; set; }

        private static readonly string[] Keys = { "style", "orange", "amber", "red", "pink", "purple", "blue", "teal", "green", "system" };
        private readonly List<(string Key, RadioButton Dot)> _dots = new();
        private bool _syncing;

        public AccentPicker()
        {
            string group = "Accent" + GetHashCode().ToString(CultureInfo.InvariantCulture);
            foreach (var k in Keys)
            {
                var dot = new RadioButton { GroupName = group };
                dot.SetResourceReference(StyleProperty, "Swatch");
                string key = k;
                dot.Checked += (_, _) => { if (!_syncing) SetCurrentValue(SelectedProperty, key); };
                _dots.Add((key, dot));
                Children.Add(dot);
            }
            Loaded += (_, _) => { Unhook(); Loc.Changed += Look; ThemeManager.Changed += Look; Look(); Sync(); };
            Unloaded += (_, _) => Unhook();
        }

        private void Unhook() { Loc.Changed -= Look; ThemeManager.Changed -= Look; }

        private void Look()
        {
            foreach (var (key, dot) in _dots)
            {
                dot.Background = new SolidColorBrush(key == "style" && FromApp ? ThemeManager.AccentColor : ThemeManager.AccentSample(key));
                string name = Loc.T(key == "style" ? (FromApp ? "FlColorApp" : "AccentStyle") : "Accent" + char.ToUpperInvariant(key[0]) + key[1..]);
                dot.ToolTip = name;
                System.Windows.Automation.AutomationProperties.SetName(dot, name);
            }
        }

        private void Sync()
        {
            _syncing = true;
            try { foreach (var (key, dot) in _dots) dot.IsChecked = key == Selected; }
            finally { _syncing = false; }
        }
    }
}
