using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Rysunek menu Start w wybranym układzie: edytor i miniatury gotowych układów. Wszystkie wymiary są w jednostkach
    /// prawdziwego menu (<see cref="StartLayout"/>), a <see cref="Scale"/> zmniejsza je do podglądu.
    /// Każda pozycja przechodzi przez <see cref="At"/> - edytor podstawia tam sprężyny, miniatura wartość docelową.
    /// </summary>
    internal sealed class StartPainter
    {
        private readonly FrameworkElement _host;
        public StartPainter(FrameworkElement host) { _host = host; }

        public double Scale { get; set; } = 1;
        public Point Origin { get; set; }
        public Func<string, double, double> At { get; set; } = (_, v) => v;
        /// <summary>Napisy, ikony i cień; bez nich rysunek nadaje się na miniaturę.</summary>
        public bool Details { get; set; } = true;
        public ImageSource? Wallpaper { get; set; }
        /// <summary>Widok wszystkich aplikacji: 0 kategorie, 1 siatka, 2 lista.</summary>
        public int View { get; set; }

        /// <summary>Gdzie menu i jego części są w tej klatce (jednostki ekranu Windows).</summary>
        public Rect Menu { get; private set; }
        public Dictionary<StartBlock, Rect> Blocks { get; } = new();
        public double Corner { get; private set; }

        private static readonly StartBlock[] All = Enum.GetValues<StartBlock>();
        private static readonly string[] KeyY = All.Select(b => b + ".y").ToArray(), KeyH = All.Select(b => b + ".h").ToArray(), KeyA = All.Select(b => b + ".a").ToArray();

        // ------------------------------------------------------------------ jednostki

        public Rect R(double x, double y, double w, double h) => new(Origin.X + x * Scale, Origin.Y + y * Scale, Math.Max(0, w * Scale), Math.Max(0, h * Scale));
        public Rect R(Rect r) => R(r.X, r.Y, r.Width, r.Height);
        public Rect R(StartBox r) => R(r.X, r.Y, r.Width, r.Height);
        public Point P(double x, double y) => new(Origin.X + x * Scale, Origin.Y + y * Scale);
        public Point Back(Point px) => new((px.X - Origin.X) / Scale, (px.Y - Origin.Y) / Scale);

        // ------------------------------------------------------------------ kolory

        private StartMenuRules.Colors _c;
        private Brush _back = Brushes.Black, _tile = Brushes.Gray, _text = Brushes.White, _muted = Brushes.Gray;
        private Pen _edge = new();
        private string _colorsFor = "";
        private Color _backTo, _tileTo;

        /// <summary>Kolor w drodze do wybranego - zmiana tła przechodzi płynnie.</summary>
        private Brush Toward(string key, Color to)
        {
            byte P(string part, byte v) => (byte)Math.Clamp(Math.Round(At(key + part, v)), 0, 255);
            var now = Color.FromArgb(P(".a", to.A), P(".r", to.R), P(".g", to.G), P(".b", to.B));
            if (now == to) return Solid(to);
            var b = new SolidColorBrush(now);
            b.Freeze();
            return b;
        }

        public Brush TextBrush => _text;

        private static readonly Dictionary<uint, Brush> Brushy = new();
        public static Brush Solid(Color c)
        {
            uint key = (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
            if (Brushy.TryGetValue(key, out var b)) return b;
            b = new SolidColorBrush(c);
            b.Freeze();
            return Brushy[key] = b;
        }
        private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        private static Pen Line(Brush b, double w) { var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }

        private void Colors(StartDesign d)
        {
            bool windows = d.Back == StartDesign.WindowsBack;
            bool light = windows && ThemeManager.TaskbarIsLight();
            string key = d.Back + d.Opacity + ThemeManager.Style.Key + light;
            if (key == _colorsFor) return;
            _colorsFor = key;
            _texts.Clear();
            _c = windows
                ? light ? new("#FFF2F2F2", "#FFF2F2F2", "#B8FFFFFF", "#1F000000", true) : new("#FF2A2A2A", "#FF2A2A2A", "#12FFFFFF", "#24FFFFFF", false)
                : StartMenuRules.Palette(ThemeManager.Style, d);
            var back = C(_c.Back);
            // rozmycie menu rozjaśnia i wygładza pulpit, więc samo krycie wygląda tu mocniej niż w Windows
            if (!windows && d.Opacity < 100) back.A = (byte)(255 * (0.25 + 0.75 * d.Opacity / 100));
            _backTo = back;
            _tileTo = C(_c.Tile);
            _text = Solid(C(_c.Light ? "#1B1B1B" : "#F5F5F5"));
            _muted = Solid(C(_c.Light ? "#6E6E6E" : "#A8A8AC"));
            _edge = Line(Solid(C(_c.Edge)), 1);
        }

        // ------------------------------------------------------------------ pulpit

        private ImageSource? _wallFor;
        private ImageBrush? _wall, _blur;

        /// <summary>Pulpit z tapetą i paskiem zadań.</summary>
        public void Desktop(DrawingContext dc, double w, double h, bool left)
        {
            var box = R(0, 0, w, h);
            if (Wallpaper != _wallFor || _wall == null)
            {
                _wallFor = Wallpaper;
                _wall = _blur = null;
                if (Wallpaper != null)
                {
                    _wall = new ImageBrush(Wallpaper) { Stretch = Stretch.UniformToFill };
                    _wall.Freeze();
                    _blur = new ImageBrush(Blur(Wallpaper)) { Stretch = Stretch.UniformToFill };
                    _blur.Freeze();
                }
            }
            dc.DrawRectangle(_wall ?? (Brush)(_host.TryFindResource("PreviewWallpaper") ?? Brushes.DimGray), null, box);

            bool light = ThemeManager.TaskbarIsLight();
            dc.DrawRectangle(Solid(C(light ? "#F0F0F0F0" : "#F01C1C1C")), null, R(0, h - StartLayout.Taskbar, w, StartLayout.Taskbar));
            int icons = Math.Min(5, Math.Max(3, StartApps.Pinned.Count));
            double x = left ? 12 : w / 2 - (icons + 1) * 22, y = h - StartLayout.Taskbar + 12;
            var logo = Solid(ThemeManager.AccentColor);
            for (int i = 0; i < 4; i++) dc.DrawRectangle(logo, null, R(x + 2 + i % 2 * 11, y + 2 + i / 2 * 11, 9.5, 9.5));
            for (int i = 0; i < icons; i++) Icon(dc, StartApps.Pinned.ElementAtOrDefault(i), i, x + 44 * (i + 1), y, 24, light);
        }

        /// <summary>Rozmyta tapeta pod przezroczyste menu: mały obraz uśredniony raz, a nie filtr liczony w każdej klatce.</summary>
        private static ImageSource Blur(ImageSource s)
        {
            if (s is not BitmapSource b || b.PixelWidth < 128) return s;
            double k = 96.0 / b.PixelWidth;
            var small = new FormatConvertedBitmap(new TransformedBitmap(b, new ScaleTransform(k, k)), PixelFormats.Bgr32, null, 0);
            int w = small.PixelWidth, h = small.PixelHeight, stride = w * 4;
            byte[] from = new byte[stride * h], to = new byte[stride * h];
            small.CopyPixels(from, stride, 0);
            const int r = 4;
            for (int pass = 0; pass < 6; pass++)
            {
                bool across = pass % 2 == 0;
                int n = across ? w : h, lines = across ? h : w, step = across ? 4 : stride, next = across ? stride : 4;
                for (int line = 0; line < lines; line++)
                    for (int c = 0; c < 3; c++)
                    {
                        int at = line * next + c, sum = 0;
                        for (int i = -r; i <= r; i++) sum += from[at + Math.Clamp(i, 0, n - 1) * step];
                        for (int i = 0; i < n; i++)
                        {
                            to[at + i * step] = (byte)(sum / (2 * r + 1));
                            sum += from[at + Math.Min(i + r + 1, n - 1) * step] - from[at + Math.Max(i - r, 0) * step];
                        }
                    }
                (from, to) = (to, from);
            }
            var done = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, from, stride);
            done.Freeze();
            return done;
        }

        // ------------------------------------------------------------------ menu

        public void DrawMenu(DrawingContext dc, StartDesign d, StartLayout l, StartBlock? lifted, Rect desk)
        {
            Colors(d);
            _back = Toward("bk", _backTo);
            _tile = Toward("tl", _tileTo);
            double x = At("m.x", l.Menu.X), y = At("m.y", l.Menu.Y), w = At("m.w", l.Menu.Width), h = At("m.h", l.Menu.Height);
            Corner = At("m.r", d.Radius);
            Menu = new Rect(x, y, w, h);
            var box = R(Menu);
            double r = Corner * Scale;
            if (Details)
                for (int i = 4; i > 0; i--)
                {
                    var s = box;
                    s.Inflate(i * 2.2, i * 2.2);
                    s.Offset(0, 3);
                    dc.DrawRoundedRectangle(Solid(Color.FromArgb(13, 0, 0, 0)), null, s, r + i * 2.2, r + i * 2.2);
                }
            dc.PushClip(new RectangleGeometry(box, r, r));
            if (_back is SolidColorBrush { Color.A: < 255 }) dc.DrawRectangle(_blur ?? (Brush)(_host.TryFindResource("PreviewWallpaper") ?? Brushes.DimGray), null, desk);
            dc.DrawRectangle(_back, null, box);
            foreach (var b in d.Order)
            {
                var t = l.Blocks[b];
                double by = At(KeyY[(int)b], t.Y), bh = At(KeyH[(int)b], t.Height), a = At(KeyA[(int)b], d.Hidden(b) ? 0 : 1);
                var rect = new Rect(x, y + by, w, Math.Max(0, bh));
                Blocks[b] = rect;
                if (b == lifted || a < 0.02 || bh < 2) continue;
                dc.PushClip(new RectangleGeometry(R(rect)));
                if (a < 0.99) dc.PushOpacity(a);
                DrawBlock(dc, b, rect, d);
                if (a < 0.99) dc.Pop();
                dc.Pop();
            }
            dc.Pop();
            dc.DrawRoundedRectangle(null, _edge, box, r, r);
        }

        /// <summary>Część niesiona myszą: na własnym tle, nad menu.</summary>
        public void DrawLifted(DrawingContext dc, StartBlock b, Rect at, StartDesign d, double opacity)
        {
            var box = R(at);
            double r = Math.Min(12, Math.Max(6, Corner * Scale));
            dc.PushOpacity(opacity);
            var s = box;
            s.Inflate(3, 3);
            s.Offset(0, 4);
            dc.DrawRoundedRectangle(Solid(Color.FromArgb(46, 0, 0, 0)), null, s, r + 3, r + 3);
            dc.PushClip(new RectangleGeometry(box, r, r));
            dc.DrawRectangle(Solid(C(_c.Solid)), null, box);
            DrawBlock(dc, b, at, d);
            dc.Pop();
            dc.DrawRoundedRectangle(null, Line(Solid(ThemeManager.AccentColor), 2), box, r, r);
            dc.Pop();
        }

        private void DrawBlock(DrawingContext dc, StartBlock b, Rect r, StartDesign d)
        {
            switch (b)
            {
                case StartBlock.Search: Search(dc, r); break;
                case StartBlock.Pinned: Pinned(dc, r, d); break;
                case StartBlock.Recommended: Recommended(dc, r); break;
                case StartBlock.All: Every(dc, r, d); break;
                case StartBlock.Bar: Bar(dc, r); break;
            }
        }

        private void Search(DrawingContext dc, Rect r)
        {
            double k = Math.Max(4, Corner / 2) * Scale;
            dc.DrawRoundedRectangle(_tile, _edge, R(r.X + 33, r.Y + 16, r.Width - 66, 32), k, k);
            dc.DrawEllipse(null, Line(_muted, Math.Max(1, 1.5 * Scale)), P(r.X + 56, r.Y + 31), 5 * Scale, 5 * Scale);
            dc.DrawLine(Line(_muted, Math.Max(1, 1.5 * Scale)), P(r.X + 60, r.Y + 35), P(r.X + 64, r.Y + 39));
            Text(dc, "StSearchBox", r.X + 77, r.Y + 32, r.Width - 130, 14, _muted);
        }

        private void Heading(DrawingContext dc, Rect r, string key) => Text(dc, key, r.X + 64, r.Y + 38, r.Width - 128, 14, _text, bold: true);

        private void Pinned(DrawingContext dc, Rect r, StartDesign d)
        {
            Heading(dc, r, "StPinned");
            int n = Pins;
            double icon = At("p.icon", d.Icon), names = At("p.names", d.Names ? 1 : 0), plates = At("p.plates", d.Plates ? 1 : 0), top = At("p.top", StartMenuRules.IconTop(d) + (d.Plates ? 3 : 0));
            double k = Math.Max(4, Corner - 6) * Scale;
            for (int i = 0; i < n; i++)
            {
                double tx = At("p" + i + ".x", 33 + i % d.Columns * StartLayout.Cell), ty = At("p" + i + ".y", 64 + i / d.Columns * StartLayout.RowHeight);
                if (ty >= r.Height - 8) continue;
                double x = r.X + tx, y = r.Y + ty;
                if (plates > 0.02)
                {
                    if (plates < 0.99) dc.PushOpacity(plates);
                    dc.DrawRoundedRectangle(_tile, null, R(x + 3, y + 3, 90, 78), k, k);
                    if (plates < 0.99) dc.Pop();
                }
                var app = StartApps.Pinned.ElementAtOrDefault(i);
                Icon(dc, app, i, x + 48 - icon / 2, y + top, icon, _c.Light);
                if (names > 0.02)
                {
                    if (names < 0.99) dc.PushOpacity(names);
                    Label(dc, app?.Name, i, x + 48, y + top + icon + 12, 90);
                    if (names < 0.99) dc.Pop();
                }
            }
        }

        /// <summary>Ile aplikacji jest przypiętych; dopóki lista się wczytuje - typowe trzy rzędy.</summary>
        public static int Pins => StartApps.Pinned.Count > 0 ? StartApps.Pinned.Count : StartApps.Counted > 0 ? StartApps.Counted : 18;

        private void Recommended(DrawingContext dc, Rect r)
        {
            Heading(dc, r, "StRecommended");
            int n = Math.Clamp((int)((r.Width - 2 - 52 + 20) / 256), 1, 4);
            for (int i = 0; i < n; i++)
            {
                double x = r.X + 53 + i * 256, y = r.Y + 64;
                if (Details)
                {
                    var g = (Geometry?)_host.TryFindResource(i % 2 == 0 ? "IcoFile" : "IcoFolder");
                    Glyph(dc, g, x + 14, y + 14, 28, _muted);
                    dc.DrawRoundedRectangle(_text, null, R(x + 56, y + 17, 120 - i % 3 * 22, 7), 3 * Scale, 3 * Scale);
                    dc.DrawRoundedRectangle(_muted, null, R(x + 56, y + 32, 84 + i % 2 * 26, 6), 3 * Scale, 3 * Scale);
                }
                else
                {
                    Plain(dc, 3 + i, x + 12, y + 12, 32, _c.Light);
                    dc.DrawRoundedRectangle(_muted, null, R(x + 56, y + 20, 110, 14), 2, 2);
                }
            }
        }

        private static readonly string[] Categories = { "StCatWork", "StCatTools", "StCatGames", "StCatWeb", "StCatMedia", "StCatOther" };

        private void Every(DrawingContext dc, Rect r, StartDesign d)
        {
            Heading(dc, r, "StAll");
            if (View == 1) { Grid(dc, r, d); return; }
            if (View == 2) { List(dc, r); return; }
            int per = d.Categories;
            double side = Math.Max(0, (d.Width - (per * 183 - 27)) / 2.0), k = Math.Max(4, Corner - 6) * Scale;
            for (int i = 0; i < 24; i++)
            {
                double x = r.X + At("c" + i + ".x", side + i % per * 183), y = r.Y + At("c" + i + ".y", 64 + i / per * StartLayout.CategoryRow);
                if (y > r.Bottom) { if (i >= per * 4) break; continue; }
                dc.DrawRoundedRectangle(_tile, _edge, R(x, y, 156, 156), k, k);
                for (int j = 0; j < 4; j++) Icon(dc, StartApps.All.ElementAtOrDefault((i * 4 + j) % Math.Max(1, StartApps.All.Count)), i * 3 + j, x + 28 + j % 2 * 68, y + 28 + j / 2 * 68, 32, _c.Light);
                if (Details) Text(dc, Categories[i % Categories.Length], x + 78, y + 172, 156, 12, _muted, center: true);
            }
        }

        private void Grid(DrawingContext dc, Rect r, StartDesign d)
        {
            for (int i = 0; i < 6 * d.Columns; i++)
            {
                double x = r.X + 33 + i % d.Columns * StartLayout.Cell, y = r.Y + 64 + i / d.Columns * StartLayout.RowHeight;
                if (y > r.Bottom) break;
                var app = StartApps.All.ElementAtOrDefault(i % Math.Max(1, StartApps.All.Count));
                Icon(dc, app, i, x + 32, y + 12, 32, _c.Light);
                Label(dc, app?.Name, i, x + 48, y + 56, 90);
            }
        }

        private void List(DrawingContext dc, Rect r)
        {
            for (int i = 0; i < 24; i++)
            {
                double y = r.Y + 64 + i * 44;
                if (y > r.Bottom) break;
                var app = StartApps.All.ElementAtOrDefault(i % Math.Max(1, StartApps.All.Count));
                Icon(dc, app, i, r.X + 64, y + 8, 28, _c.Light);
                if (app != null && Details) Raw(dc, app.Name, r.X + 108, y + 22, r.Width - 180, 14, _text);
                else dc.DrawRoundedRectangle(_muted, null, R(r.X + 108, y + 18, 90 + i % 4 * 24, 8), 3 * Scale, 3 * Scale);
            }
        }

        private void Bar(DrawingContext dc, Rect r)
        {
            dc.DrawEllipse(_tile, _edge, P(r.X + 81, r.Y + 32), 16 * Scale, 16 * Scale);
            if (!Details)
            {
                for (int i = 0; i < 3; i++) dc.DrawEllipse(_muted, null, P(r.Right - 73 - i * 44, r.Y + 32), 8 * Scale, 8 * Scale);
                return;
            }
            Raw(dc, Environment.UserName.Length > 0 ? Environment.UserName[..1].ToUpper(Loc.Culture) : "", r.X + 81, r.Y + 32, 40, 13, _text, center: true, bold: true);
            Raw(dc, Environment.UserName, r.X + 109, r.Y + 32, Math.Max(40, r.Width - 109 - 200), 12, _text);
            Glyph(dc, Power, r.Right - 83, r.Y + 22, 20, _text);
            Glyph(dc, (Geometry?)_host.TryFindResource("IcoSliders"), r.Right - 127, r.Y + 22, 20, _text);
            Glyph(dc, (Geometry?)_host.TryFindResource("IcoFolder"), r.Right - 171, r.Y + 22, 20, _text);
        }

        private static readonly Geometry Power = Freeze(Geometry.Parse("M12,3 V11 M7,6.5 A8,8 0 1 0 17,6.5"));
        private static Geometry Freeze(Geometry g) { g.Freeze(); return g; }

        // ------------------------------------------------------------------ ikony i napisy

        public void Glyph(DrawingContext dc, Geometry? g, double x, double y, double size, Brush brush)
        {
            if (g == null) return;
            double s = size * Scale / 24;
            var p = P(x, y);
            dc.PushTransform(new MatrixTransform(s, 0, 0, s, p.X, p.Y));
            dc.DrawGeometry(null, Line(brush, Math.Max(1.6, 1 / s)), g);
            dc.Pop();
        }

        private void Icon(DrawingContext dc, StartApp? app, int index, double x, double y, double size, bool light)
        {
            if (app == null || app.Icons.Count == 0 || !Details) { Plain(dc, index, x, y, size, light); return; }
            if (app.Icons.Count == 1) { dc.DrawImage(app.Icons[0], R(x, y, size, size)); return; }
            // folder: do czterech małych ikon na wspólnym tle
            double k = size / 5 * Scale;
            dc.DrawRoundedRectangle(_tile, _edge, R(x, y, size, size), k, k);
            for (int i = 0; i < Math.Min(4, app.Icons.Count); i++)
                dc.DrawImage(app.Icons[i], R(x + size * (0.12 + i % 2 * 0.4), y + size * (0.12 + i / 2 * 0.4), size * 0.36, size * 0.36));
        }

        private static readonly byte[] Tones = { 118, 82, 150, 100, 68, 132 };

        /// <summary>Ikona zastępcza: spokojny kafelek w kilku odcieniach.</summary>
        private void Plain(DrawingContext dc, int index, double x, double y, double size, bool light)
        {
            byte a = Tones[index % Tones.Length];
            double k = size * 0.24 * Scale;
            dc.DrawRoundedRectangle(Solid(light ? Color.FromArgb(a, 40, 44, 52) : Color.FromArgb(a, 222, 226, 234)), null, R(x, y, size, size), k, k);
        }

        private void Label(DrawingContext dc, string? name, int index, double x, double y, double width)
        {
            if (name is { Length: > 0 } && Details) { Raw(dc, name, x, y, width, 12, _text, center: true); return; }
            double w = 34 + index % 3 * 10;
            dc.DrawRoundedRectangle(_muted, null, R(x - w / 2, y - 3, w, 6), 3 * Scale, 3 * Scale);
        }

        private void Text(DrawingContext dc, string key, double x, double y, double width, double size, Brush brush, bool center = false, bool bold = false)
        {
            if (Details) { Raw(dc, Loc.T(key), x, y, width, size, brush, center, bold); return; }
            double w = Math.Min(width, 90);
            dc.DrawRoundedRectangle(brush, null, R(x, y - 6, w, 12), 2, 2);
        }

        private readonly Dictionary<(string, int, Brush, int, bool), FormattedText> _texts = new();

        /// <summary>Napis wyśrodkowany w pionie na <paramref name="y"/>. Małe napisy są w podglądzie większe niż ikony, żeby dało się je przeczytać.</summary>
        private void Raw(DrawingContext dc, string text, double x, double y, double width, double size, Brush brush, bool center = false, bool bold = false)
        {
            if (text.Length == 0) return;
            double px = Math.Max(size * Scale, Math.Min(size, 8.5)), max = Math.Max(4, width * Scale);
            var key = (text, (int)(px * 10), brush, (int)max, bold);
            if (!_texts.TryGetValue(key, out var ft))
            {
                if (_texts.Count > 400) _texts.Clear();
                ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(System.Windows.Documents.TextElement.GetFontFamily(_host), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                    px, brush, VisualTreeHelper.GetDpi(_host).PixelsPerDip) { MaxTextWidth = max, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                _texts[key] = ft;
            }
            var p = P(x, y);
            dc.DrawText(ft, new Point(center ? p.X - ft.WidthIncludingTrailingWhitespace / 2 : p.X, p.Y - ft.Height / 2));
        }

        public void Refresh() { _texts.Clear(); _colorsFor = ""; }
    }

    /// <summary>Miniatura gotowego układu.</summary>
    public sealed class StartThumb : FrameworkElement
    {
        public static readonly DependencyProperty DesignProperty = DependencyProperty.Register(
            nameof(Design), typeof(string), typeof(StartThumb), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
        public string Design { get => (string)GetValue(DesignProperty); set => SetValue(DesignProperty, value); }

        public static readonly DependencyProperty WallpaperProperty = DependencyProperty.Register(
            nameof(Wallpaper), typeof(ImageSource), typeof(StartThumb), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public ImageSource? Wallpaper { get => (ImageSource?)GetValue(WallpaperProperty); set => SetValue(WallpaperProperty, value); }

        /// <summary>Nazwa gotowego układu zamiast samego układu.</summary>
        public string Preset { set { foreach (var p in StartDesign.Presets) if (p.Key == value) Design = p.Design.ToString(); } }

        private readonly StartPainter _p;
        public StartThumb()
        {
            _p = new StartPainter(this) { Details = false };
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            Loaded += (_, _) => { ThemeManager.Changed -= InvalidateVisual; ThemeManager.Changed += InvalidateVisual; };
            Unloaded += (_, _) => ThemeManager.Changed -= InvalidateVisual;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth < 20 || ActualHeight < 20) return;
            const double sh = 1010;
            double sw = sh * ActualWidth / ActualHeight;
            var d = StartDesign.Parse(Design);
            _p.Refresh();
            _p.Wallpaper = Wallpaper;
            _p.Scale = ActualHeight / sh;
            var box = new Rect(0, 0, ActualWidth, ActualHeight);
            dc.PushClip(new RectangleGeometry(box, 6, 6));
            _p.Desktop(dc, sw, sh, false);
            _p.DrawMenu(dc, d, StartLayout.Of(d, sw, sh, 18, false), null, box);
            dc.Pop();
        }
    }

    /// <summary>Schemat przypiętej aplikacji: rozmiar ikony, nazwa i kafelek pod spodem.</summary>
    public sealed class StartTileSample : FrameworkElement
    {
        private static DependencyProperty Reg(string name, Type type, object def) =>
            DependencyProperty.Register(name, type, typeof(StartTileSample), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty IconProperty = Reg(nameof(Icon), typeof(int), 32);
        public static readonly DependencyProperty NamesProperty = Reg(nameof(Names), typeof(bool), true);
        public static readonly DependencyProperty PlatesProperty = Reg(nameof(Plates), typeof(bool), false);
        private static readonly DependencyProperty InkProperty = Reg("Ink", typeof(Brush), Brushes.Gray);
        private static readonly DependencyProperty TextProperty = Reg("Text", typeof(Brush), Brushes.Gray);
        private static readonly DependencyProperty PlateProperty = Reg("Plate", typeof(Brush), Brushes.Gray);
        public int Icon { get => (int)GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public bool Names { get => (bool)GetValue(NamesProperty); set => SetValue(NamesProperty, value); }
        public bool Plates { get => (bool)GetValue(PlatesProperty); set => SetValue(PlatesProperty, value); }

        public StartTileSample()
        {
            SetResourceReference(InkProperty, "AccentBrush");
            SetResourceReference(TextProperty, "MutedBrush");
            SetResourceReference(PlateProperty, "TrackOffBrush");
        }

        protected override void OnRender(DrawingContext dc)
        {
            double x = ActualWidth / 2, h = ActualHeight, icon = Icon * 0.66, all = icon + (Names ? 11 : 0), y = (h - all) / 2;
            if (Plates)
            {
                double w = Math.Min(ActualWidth, h * 1.15);
                dc.DrawRoundedRectangle((Brush)GetValue(PlateProperty), null, new Rect(x - w / 2, 0, w, h), 9, 9);
            }
            dc.DrawRoundedRectangle((Brush)GetValue(InkProperty), null, new Rect(x - icon / 2, y, icon, icon), icon * 0.26, icon * 0.26);
            if (Names) dc.DrawRoundedRectangle((Brush)GetValue(TextProperty), null, new Rect(x - 15, y + icon + 6, 30, 5), 2.5, 2.5);
        }
    }
}
