using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Tapety gotowych zestawów, rysowane kształtami w kolorach stylu. Ten sam kod rysuje miniaturę i plik w rozmiarze ekranu,
    /// więc program nie wozi ze sobą żadnych obrazów.
    /// </summary>
    public static class SetArt
    {
        private static Brush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static void Draw(DrawingContext dc, string key, double w, double h)
        {
            void Back(string c) => dc.DrawRectangle(B(c), null, new Rect(0, 0, w, h));
            void Disc(string c, double x, double y, double r) => dc.DrawEllipse(B(c), null, new Point(x * w, y * h), r * h, r * h);
            // wzgórze: punkty (x, y) w ułamkach ekranu, wypełnione do dołu; wygładzone albo o ostrych krawędziach
            void Hill(string c, bool smooth, params double[] p)
            {
                var pts = Enumerable.Range(0, p.Length / 2).Select(i => new Point(p[2 * i] * w, p[2 * i + 1] * h)).ToArray();
                var g = new StreamGeometry();
                using (var o = g.Open())
                {
                    o.BeginFigure(new Point(pts[0].X, h + 2), true, true);
                    o.LineTo(pts[0], false, false);
                    for (int i = 1; i < pts.Length; i++)
                    {
                        if (!smooth) { o.LineTo(pts[i], false, false); continue; }
                        double mid = (pts[i - 1].X + pts[i].X) / 2;
                        o.BezierTo(new Point(mid, pts[i - 1].Y), new Point(mid, pts[i].Y), pts[i], false, true);
                    }
                    o.LineTo(new Point(pts[^1].X, h + 2), false, false);
                }
                g.Freeze();
                dc.DrawGeometry(B(c), null, g);
            }

            switch (key)
            {
                case "ridge":
                    Back("#0B0B0C");
                    Disc("#EC7016", 0.69, 0.56, 0.2);
                    Hill("#26262A", false, -0.02, 0.74, 0.1, 0.62, 0.2, 0.7, 0.36, 0.5, 0.47, 0.63, 0.58, 0.55, 0.74, 0.7, 0.88, 0.58, 1.02, 0.68);
                    Hill("#1B1B1E", false, -0.02, 0.8, 0.14, 0.73, 0.27, 0.81, 0.45, 0.68, 0.6, 0.8, 0.72, 0.73, 0.9, 0.84, 1.02, 0.76);
                    Hill("#121214", false, -0.02, 0.9, 0.2, 0.84, 0.38, 0.91, 0.55, 0.85, 0.8, 0.93, 1.02, 0.86);
                    break;
                case "rings":
                {
                    Back("#111113");
                    string[] shades = { "#151518", "#1A1A1D", "#202024", "#27272B", "#2F2F34", "#3A3A40" };
                    for (int i = 0; i < shades.Length; i++) Disc(shades[i], 0.8, 0.86, 1.12 - i * 0.17);
                    Disc("#E4E4E7", 0.8, 0.86, 0.1);
                    break;
                }
                case "waves":
                    Back("#0A0D14");
                    Disc("#D3DBEA", 0.24, 0.27, 0.075);
                    Hill("#28407A", true, -0.02, 0.6, 0.2, 0.52, 0.45, 0.63, 0.7, 0.5, 1.02, 0.6);
                    Hill("#1E3160", true, -0.02, 0.66, 0.15, 0.7, 0.4, 0.62, 0.66, 0.72, 0.88, 0.62, 1.02, 0.68);
                    Hill("#162446", true, -0.02, 0.8, 0.25, 0.73, 0.5, 0.81, 0.78, 0.73, 1.02, 0.8);
                    Hill("#0F182E", true, -0.02, 0.86, 0.18, 0.9, 0.46, 0.84, 0.72, 0.92, 1.02, 0.86);
                    break;
                case "pines":
                {
                    Back("#0A0D0B");
                    Disc("#4DB67A", 0.75, 0.27, 0.07);
                    Hill("#16211B", true, -0.02, 0.62, 0.22, 0.5, 0.5, 0.6, 0.76, 0.46, 1.02, 0.58);
                    void Tree(double x, double foot, double tall, string c)
                    {
                        // trzy trójkąty jeden nad drugim, u góry węższe
                        for (int i = 0; i < 3; i++)
                        {
                            double top = foot - tall * (0.45 + i * 0.275), low = foot - tall * i * 0.26, half = tall * (0.27 - i * 0.055) * h;
                            var g = new StreamGeometry();
                            using (var o = g.Open()) { o.BeginFigure(new Point(x * w, top * h), true, true); o.PolyLineTo(new[] { new Point(x * w + half, low * h), new Point(x * w - half, low * h) }, false, false); }
                            g.Freeze();
                            dc.DrawGeometry(B(c), null, g);
                        }
                    }
                    var r = new Random(7);
                    for (double x = 0.01; x < 1; x += 0.052) Tree(x + r.NextDouble() * 0.014, 0.8 + r.NextDouble() * 0.02, 0.17 + r.NextDouble() * 0.08, "#22362A");
                    Hill("#22362A", true, -0.02, 0.8, 0.3, 0.77, 0.6, 0.81, 1.02, 0.78);
                    // z przodu tylko po bokach: środek zostaje spokojny, tam zwykle leżą okna i menu Start
                    foreach (var (x, tall) in new[] { (0.02, 0.42), (0.085, 0.31), (0.145, 0.37), (0.21, 0.24), (0.26, 0.16), (0.79, 0.18), (0.85, 0.29), (0.915, 0.38), (0.985, 0.46) }) Tree(x, 0.965, tall, "#101A14");
                    Hill("#101A14", true, -0.02, 0.9, 0.2, 0.925, 0.5, 0.965, 0.78, 0.93, 1.02, 0.9);
                    break;
                }
                case "paper":
                    Back("#F1F1EE");
                    Disc("#E3E3DD", 0.24, 0.42, 0.52);
                    Disc("#FBFBFA", 0.4, 0.68, 0.34);
                    Disc("#C2560C", 0.73, 0.98, 0.36);
                    Disc("#3F3F46", 0.66, 0.34, 0.075);
                    break;
                case "line":
                {
                    Back("#000000");
                    var pen = new Pen(B("#3A3A40"), Math.Max(1, h * 0.0022)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    pen.Freeze();
                    var g = new StreamGeometry();
                    using (var o = g.Open())
                    {
                        o.BeginFigure(new Point(0.3 * w, 0.66 * h), false, false);
                        o.BezierTo(new Point(0.4 * w, 0.66 * h), new Point(0.42 * w, 0.42 * h), new Point(0.5 * w, 0.42 * h), true, true);
                        o.BezierTo(new Point(0.58 * w, 0.42 * h), new Point(0.6 * w, 0.66 * h), new Point(0.7 * w, 0.66 * h), true, true);
                    }
                    g.Freeze();
                    dc.DrawGeometry(null, pen, g);
                    Disc("#EC7016", 0.5, 0.42, 0.017);
                    break;
                }
                default:
                    Back("#55555E");
                    break;
            }
        }

        public static string Folder => Path.Combine(Log.Folder, "Wallpapers");

        /// <summary>Plik z tapetą w rozmiarze największego ekranu; gotowy zostaje na następny raz.</summary>
        public static string Save(string key)
        {
            int w = 1920, h = 1080;
            foreach (var s in System.Windows.Forms.Screen.AllScreens)
                if ((long)s.Bounds.Width * s.Bounds.Height > (long)w * h) (w, h) = (s.Bounds.Width, s.Bounds.Height);
            string file = Path.Combine(Folder, FormattableString.Invariant($"{key}-{w}x{h}.png"));
            if (File.Exists(file)) return file;
            Directory.CreateDirectory(Folder);
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen()) Draw(dc, key, w, h);
            var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            b.Render(v);
            var e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(b, PixelFormats.Bgr24, null, 0)));
            using (var f = File.Create(file + ".new")) e.Save(f);
            File.Move(file + ".new", file, true);
            return file;
        }
    }

    /// <summary>Miniatura pulpitu z zestawem: tapeta, widżety i pasek zadań.</summary>
    public sealed class SetPreview : FrameworkElement
    {
        public static readonly DependencyProperty LookProperty = DependencyProperty.Register(nameof(Look), typeof(LookSet), typeof(SetPreview), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public LookSet? Look { get => (LookSet?)GetValue(LookProperty); set => SetValue(LookProperty, value); }

        private static Brush? _desk;
        private static event Action? DeskChanged;

        /// <summary>Tapeta użytkownika - dla zestawów, które jej nie zmieniają.</summary>
        public static Brush? Desk
        {
            get => _desk;
            set { if (ReferenceEquals(_desk, value)) return; _desk = value; DeskChanged?.Invoke(); }
        }

        public SetPreview()
        {
            Loaded += (_, _) => { DeskChanged -= InvalidateVisual; DeskChanged += InvalidateVisual; ThemeManager.Changed -= InvalidateVisual; ThemeManager.Changed += InvalidateVisual; };
            Unloaded += (_, _) => { DeskChanged -= InvalidateVisual; ThemeManager.Changed -= InvalidateVisual; };
        }

        /// <summary>Umowny ekran, w którym liczone są wszystkie położenia.</summary>
        private const double W = 640, H = 400;

        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? 240 : available.Width;
            return new Size(w, Math.Round(w * H / W));
        }

        private static Brush B(string hex, double alpha = 1)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var b = new SolidColorBrush(Color.FromArgb((byte)(c.A * alpha), c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Look is not { } set || ActualWidth < 40) return;
            double k = ActualWidth / W;
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), 6, 6));
            dc.PushTransform(new ScaleTransform(k, k));
            if ((set.Art is "" or "windows") && _desk != null) dc.DrawRectangle(_desk, null, new Rect(0, 0, W, H));
            else SetArt.Draw(dc, set.Art, W, H);
            // kolory Windows, gdy zestaw ich nie zmienia
            var st = set.Style.Length > 0 ? AppStyles.Get(set.Style) : ThemeManager.Style;
            string accent = set.Style.Length > 0 ? st.Accent : ThemeManager.AccentColor.ToString(CultureInfo.InvariantCulture);
            Widgets(dc, set, st, accent);
            if (set.Start != "windows") Menu(dc, set, st, accent);
            Bar(dc, set, st, accent);
            dc.Pop();
            dc.Pop();
        }

        private void Text(DrawingContext dc, string text, double x, double y, double size, Brush brush, bool bold = false, bool right = false)
        {
            var t = new FormattedText(text, Loc.Culture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t, new Point(right ? x - t.Width : x, y));
        }

        private void Bar(DrawingContext dc, LookSet set, AppStyle st, string accent)
        {
            const double tall = 40;
            bool plain = set.Shape == "default";
            double m = plain ? 0 : set.Margin, h = tall - (plain ? 0 : 2), top = H - m - h, r = plain ? 0 : Math.Min(set.Radius, h / 2);
            Brush back = B(st.Light ? "#F3F3F5" : "#1C1D22", 0.96), ink = B(st.Light ? "#111827" : "#FFFFFF"), dot = B(st.Light ? "#111827" : "#FFFFFF", 0.42);
            var edge = plain ? null : new Pen(B(st.Light ? "#000000" : "#FFFFFF", 0.14), 1);
            const double step = 32, icons = 6 * step;
            double clock = set.Clock ? 74 : 92;
            double left = (W - icons) / 2, right = W - m - 14;
            void Box(double x, double w) => dc.DrawRoundedRectangle(back, edge, new Rect(x + 0.5, top + 0.5, w - 1, h - 1), r, r);
            switch (set.Shape)
            {
                case "dock":
                {
                    double all = icons + clock + 34;
                    left = (W - all) / 2 + 10;
                    right = (W + all) / 2 - 14;
                    Box((W - all) / 2, all);
                    break;
                }
                case "pill":
                    Box(left - 10, icons + 20);
                    Box(right - clock - 10, clock + 24);
                    break;
                default: Box(m, W - 2 * m); break;
            }
            for (int i = 0; i < 6; i++)
            {
                var at = new Rect(left + i * step + 6, top + h / 2 - 10, 20, 20);
                if (i > 0) { dc.DrawRoundedRectangle(dot, null, at, 5, 5); continue; }
                if (set.Icon == "default" || StartIcons.Get(set.Icon) is not { } icon)
                {
                    foreach (var (x, y) in new[] { (0, 0), (1, 0), (0, 1), (1, 1) }) dc.DrawRectangle(B(accent), null, new Rect(at.X + 1 + x * 9.5, at.Y + 1 + y * 9.5, 8.5, 8.5));
                    continue;
                }
                bool tile = set.Tile == "accent";
                if (tile) dc.DrawRoundedRectangle(B(accent), null, new Rect(at.X - 2, at.Y - 2, 24, 24), 7, 7);
                dc.PushTransform(new TranslateTransform(at.X + (tile ? 3 : 0), at.Y + (tile ? 3 : 0)));
                dc.PushTransform(new ScaleTransform((tile ? 14 : 20) / 24.0, (tile ? 14 : 20) / 24.0));
                dc.DrawGeometry(tile ? B(st.OnAccent) : set.Icon == "bolt" ? B(accent) : ink, null, icon);
                dc.Pop();
                dc.Pop();
            }
            if (set.Clock) Text(dc, "22:34", right, top + h / 2 - 11, 16, ink, true, true);
            else { Text(dc, "22:34", right, top + h / 2 - 16, 11.5, ink, false, true); Text(dc, "26.12.2026", right, top + h / 2 - 1, 11.5, ink, false, true); }
            foreach (int i in new[] { 0, 1 }) dc.DrawEllipse(ink, null, new Point(right - (set.Clock ? 56 : 72) - i * 12, top + h / 2), 3, 3);
        }

        /// <summary>Otwarte menu Start w układzie zestawu.</summary>
        private static void Menu(DrawingContext dc, LookSet set, AppStyle st, string accent)
        {
            bool wide = set.Start == "wide", small = set.Start == "compact";
            double w = wide ? 250 : small ? 150 : 176, h = wide ? 150 : small ? 128 : 206;
            var r = new Rect((W - w) / 2, H - 58 - h, w, h);
            dc.DrawRoundedRectangle(B(st.Popup, 0.97), new Pen(B(st.Border), 1), r, 12, 12);
            int columns = wide ? 7 : small ? 4 : 5, rows = wide ? 3 : small ? 3 : 4;
            double cell = (w - 28) / columns, line = Math.Min(cell, 32);
            double top = r.Y + 14;
            if (!small) { dc.DrawRoundedRectangle(B(st.Tile), null, new Rect(r.X + 14, top, w - 28, 16), 8, 8); top += 26; }
            for (int i = 0; i < columns * rows; i++)
                dc.DrawRoundedRectangle(i == 0 ? B(accent) : B(st.Thumb), null, new Rect(r.X + 14 + i % columns * cell + (cell - 17) / 2, top + i / columns * line, 17, 17), 5, 5);
        }

        private void Widgets(DrawingContext dc, LookSet set, AppStyle st, string accent)
        {
            const double w = 136;
            double y = 16, x = W - 16 - w;
            Brush text = B(st.Text), muted = B(st.Muted), track = B(st.Track);
            foreach (var kind in DesktopWidgets.Kinds.Where(set.Desk.Contains))
            {
                double h = kind switch { "clock" => 62, "weather" => 76, "calendar" => 104, "hardware" => 84, "battery" => 48, "photo" => 84, _ => 66 };
                if (y + h > H - 62) break;
                dc.DrawRoundedRectangle(B(st.Bg, 0.92), new Pen(B(st.Border), 1), new Rect(x, y, w, h), 10, 10);
                double l = x + 12, t = y + 10;
                switch (kind)
                {
                    case "clock":
                        Text(dc, "22:34", l, t - 6, 28, text, true);
                        dc.DrawRoundedRectangle(muted, null, new Rect(l, t + 34, 74, 4), 2, 2);
                        break;
                    case "weather":
                        Text(dc, "18°", l, t - 5, 24, text, true);
                        dc.DrawEllipse(B(accent), null, new Point(x + w - 26, t + 11), 9, 9);
                        for (int i = 0; i < 4; i++) dc.DrawRoundedRectangle(track, null, new Rect(l + i * 30, t + 40, 20, 14), 4, 4);
                        break;
                    case "calendar":
                        dc.DrawRoundedRectangle(text, null, new Rect(l, t + 1, 52, 5), 2.5, 2.5);
                        for (int i = 0; i < 31; i++)
                        {
                            var at = new Point(l + 5 + (i + 1) % 7 * 17, t + 20 + (i + 1) / 7 * 14);
                            if (i == 25) dc.DrawRoundedRectangle(B(accent), null, new Rect(at.X - 6, at.Y - 6, 12, 12), 4, 4);
                            else dc.DrawEllipse(muted, null, at, 2.1, 2.1);
                        }
                        break;
                    case "hardware":
                        for (int i = 0; i < 3; i++)
                        {
                            dc.DrawRoundedRectangle(muted, null, new Rect(l, t + 2 + i * 23, 34, 4), 2, 2);
                            dc.DrawRoundedRectangle(track, null, new Rect(l, t + 11 + i * 23, w - 24, 5), 2.5, 2.5);
                            dc.DrawRoundedRectangle(i == 0 ? B(accent) : i == 1 ? B(st.Gpu) : B(st.Rest), null, new Rect(l, t + 11 + i * 23, (w - 24) * (0.62 - i * 0.14), 5), 2.5, 2.5);
                        }
                        break;
                    case "battery":
                        dc.DrawRoundedRectangle(text, null, new Rect(l, t + 3, 40, 5), 2.5, 2.5);
                        dc.DrawRoundedRectangle(track, null, new Rect(l, t + 18, w - 24, 5), 2.5, 2.5);
                        dc.DrawRoundedRectangle(B("#4CC97F"), null, new Rect(l, t + 18, (w - 24) * 0.8, 5), 2.5, 2.5);
                        break;
                    case "shelf":
                    case "folders":
                    case "pins":
                        for (int i = 0; i < 4; i++) dc.DrawRoundedRectangle(i == 0 ? B(accent) : track, null, new Rect(l + 2 + i * 29, t + 8, 20, 20), 5, 5);
                        break;
                    case "countdown":
                        Text(dc, "24", l, t - 7, 28, B(accent), true);
                        dc.DrawRoundedRectangle(muted, null, new Rect(l, t + 36, 60, 4), 2, 2);
                        break;
                    case "photo":
                        dc.PushClip(new RectangleGeometry(new Rect(x + 1, y + 1, w - 2, h - 2), 9, 9));
                        dc.PushTransform(new TranslateTransform(x, y));
                        SetArt.Draw(dc, "waves", w, h);
                        dc.Pop();
                        dc.Pop();
                        break;
                    default:
                        for (int i = 0; i < 3; i++) dc.DrawRoundedRectangle(muted, null, new Rect(l, t + 4 + i * 14, (w - 24) * (0.9 - i * 0.2), 4), 2, 2);
                        break;
                }
                y += h + 8;
            }
        }
    }
}
