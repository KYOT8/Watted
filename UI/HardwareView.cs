using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Odczyt części dla modelu: temperatura (kolor) i poziom 0..1 (naładowanie, zajętość, obciążenie).</summary>
    public readonly record struct PartReading(double? Temp, double Level);

    /// <summary>Co pokazuje ekran laptopa: nazwa wykresu, bieżąca wartość, zakres czasu i skala (High = 0: dopasuj do danych).</summary>
    public sealed record RigScreen(string Title, string Value, string Span, IReadOnlyList<double> Points, double Low = 0, double High = 0);

    /// <summary>
    /// Model 3D komputera rysowany zwykłymi wielokątami WPF: bez Viewport3D, bez tekstur i bez dodatkowych bibliotek.
    /// Obraz składa się z arkuszy (klapa, obudowa z częściami, klawiatura, wyróżniona część). Od nowa rysuje się tylko ten,
    /// w którym coś się zmieniło, a unoszenie klawiatury, przybliżanie i ustępowanie miejsca panelowi to samo przesuwanie
    /// gotowych bitmap przez kartę graficzną. Przy obracaniu rysuje się wszystko, ale nie w każdej klatce: arkusze laptopa są
    /// prawie płaskie, więc małe obroty to też tylko ich przekształcenie.
    /// </summary>
    public sealed class HardwareView : FrameworkElement
    {
        /// <summary>Warstwa obrazu z własnymi elementami; między nieruchomymi leżą łopaty wentylatorów.</summary>
        private sealed class Sheet
        {
            public readonly ContainerVisual V = new();
            public readonly List<DrawingVisual> Pool = new();
            public readonly List<Blade> Blades = new();
            public int Used;
        }

        private sealed class Blade { public required DrawingVisual Visual; public Matrix Plane; public string Key = ""; public int Dir; public double Phase; }

        [Flags] public enum Part { None = 0, Lid = 1, Body = 2, Deck = 4, Focus = 8, All = 15 }

        private readonly VisualCollection _kids;
        private readonly ContainerVisual _root = new();
        private readonly DrawingVisual _front = new();
        private readonly Sheet _far = new(), _lid = new(), _body = new(), _shade = new(), _deck = new(), _near = new(), _lidTop = new(), _focus = new();
        private readonly Sheet[] _sheets;
        private RigScene? _scene;
        private Dictionary<string, PartReading> _read = new();
        private readonly List<RigShape> _order = new();
        private Part _dirty = Part.All;

        // kamera
        private double _cy = 1, _sy, _cp = 1, _sp, _k = 1, _ox, _oy, _dist = 95;
        private Rect _fit = new(-10, -10, 20, 20);
        /// <summary>Ustawienie, w którym narysowano arkusze: kąty i otwarcie oraz skala i przesunięcie.</summary>
        private (double Yaw, double Pitch, double Open) _shot = (double.NaN, 0, 0);
        private (double K, double X, double Y) _base = (1, 0, 0);
        private bool _inside;

        public HardwareView()
        {
            _kids = new VisualCollection(this) { _root, _front };
            _sheets = new[] { _far, _lid, _body, _shade, _deck, _near, _lidTop, _focus };
            foreach (var s in _sheets) _root.Children.Add(s.V);
            ClipToBounds = false;
            IsVisibleChanged += (_, e) => { if (e.NewValue is true) Draw(); };
        }

        protected override void OnDpiChanged(DpiScale old, DpiScale now)
        {
            base.OnDpiChanged(old, now);
            Draw();
        }

        protected override int VisualChildrenCount => _kids.Count;
        protected override Visual GetVisualChild(int index) => _kids[index];

        // ------------------------------------------------------------------ stan z zewnątrz

        public RigScene? Scene
        {
            get => _scene;
            set
            {
                _scene = value;
                _dirty = Part.All;
                if (value != null) MeasureFit(value);
            }
        }

        public double Yaw { get; set; }
        public double Pitch { get; set; }
        public double Zoom { get; set; } = 1;
        /// <summary>0 - złożony (laptop zamknięty), 1 - rozłożony.</summary>
        public double Open { get; set; } = 1;
        /// <summary>Miejsce na model wewnątrz elementu.</summary>
        public Rect Frame { get; set; }
        /// <summary>Przejście do wyróżnienia części: 0 - wszystkie jednakowo, 1 - reszta przygaszona.</summary>
        public double Highlight { get; set; }
        /// <summary>Czy kształt o tym kluczu należy do wyróżnionej części.</summary>
        public Func<string, bool>? InFocus { get; set; }
        public Func<string, bool>? InHover { get; set; }
        /// <summary>Laptop: 0 - klawiatura na miejscu, 1 - uniesiona, widać podzespoły.</summary>
        public double Lift { get; set; } = 1;
        /// <summary>Treść ekranu laptopa.</summary>
        public RigScreen? Screen { get; set; }
        /// <summary>Podpisy na częściach (pojemność dysku, naładowanie...) według klucza.</summary>
        public Func<string, string>? CaptionOf { get; set; }
        /// <summary>Ekran startowy laptopa: sekundy od włączenia, wartość ujemna - zwykły wykres.</summary>
        public double BootTime { get; set; } = -1;
        public IReadOnlyList<string> BootLines { get; set; } = Array.Empty<string>();
        /// <summary>Linie od etykiet do części.</summary>
        public List<(Point From, Point Elbow, Point To)> Leaders { get; } = new();
        public double LeadersOpacity { get; set; }
        /// <summary>Jak bardzo klawiatura laptopa już zniknęła (0-1); null - razem z uniesieniem.</summary>
        public double? Gone { get; set; }

        public void SetReadings(Dictionary<string, PartReading> r) { _read = r; _dirty |= Part.Body | Part.Focus; }

        /// <summary>Zaznacza, co trzeba narysować od nowa przy najbliższej okazji.</summary>
        public void Touch(Part what) => _dirty |= what;

        private double Lid => Clamp(Open * 1.7);
        private double Inside => _scene is { HasLid: true } ? Clamp(Lift) : 1;
        private double Spread => _scene is { HasLid: true } ? 0 : Clamp(Open * 1.6 - 0.6);

        private static double Clamp(double v) => Math.Clamp(v, 0, 1);
        private static double Smooth(double t) { t = Clamp(t); return t * t * (3 - 2 * t); }

        // ------------------------------------------------------------------ rzut

        private double Depth(V3 p)
        {
            var m = _scene!.Middle;
            return ((p.X - m.X) * _sy + (p.Y - m.Y) * _cy) * _cp - (p.Z - m.Z) * _sp;
        }

        private Point Project(V3 p)
        {
            var m = _scene!.Middle;
            double x = p.X - m.X, y = p.Y - m.Y, z = p.Z - m.Z;
            double b = x * _sy + y * _cy, k = _dist / (_dist + b * _cp - z * _sp) * _k;
            return new Point(_ox + (x * _cy - y * _sy) * k, _oy - (z * _cp + b * _sp) * k);
        }

        private void Aim(double yaw, double pitch)
        {
            _cy = Math.Cos(yaw); _sy = Math.Sin(yaw); _cp = Math.Cos(pitch); _sp = Math.Sin(pitch);
        }

        /// <summary>Rozmiar modelu w widoku początkowym - z niego wynika skala, więc każdy komputer wypełnia tyle samo miejsca.</summary>
        private void MeasureFit(RigScene s)
        {
            double span = s.Shapes.Where(x => x.Poly.Length > 0 && !x.Deck).Select(x => x.Center).Select(c => Math.Abs(c.X - s.Middle.X) + Math.Abs(c.Z - s.Middle.Z)).DefaultIfEmpty(30).Max();
            _dist = Math.Max(95, span * 2.4);
            _hull = Hull(s);
            _fit = Bounds(s.Yaw, s.Pitch);
            _nowAt = (double.NaN, 0);
        }

        private Rect _now;
        private (double Yaw, double Pitch) _nowAt = (double.NaN, 0);
        private V3[] _hull = Array.Empty<V3>();

        /// <summary>
        /// Skrajne punkty rozłożonego modelu: tylko one wyznaczają jego obrys, więc przy obracaniu nie trzeba liczyć
        /// wszystkich kilku tysięcy.
        /// </summary>
        private V3[] Hull(RigScene s)
        {
            double open = Open;
            Open = 1;
            var all = new List<V3>();
            foreach (var sh in s.Shapes)
            {
                if (sh.Deck || sh.Poly.Length == 0) continue;
                var b = Place(sh, 0);
                var o = sh.Out * Spread;
                foreach (var p in sh.Poly) { all.Add(b.At(p.X, p.Y, sh.H0) + o); all.Add(b.At(p.X, p.Y, sh.H1) + o); }
            }
            Open = open;
            if (all.Count == 0) return Array.Empty<V3>();
            var keep = new HashSet<int>();
            void Extremes(V3 d)
            {
                int lo = 0, hi = 0;
                double min = double.MaxValue, max = double.MinValue;
                for (int i = 0; i < all.Count; i++)
                {
                    double v = all[i].Dot(d);
                    if (v < min) { min = v; lo = i; }
                    if (v > max) { max = v; hi = i; }
                }
                keep.Add(lo);
                keep.Add(hi);
            }
            for (int i = -8; i <= 8; i++)
            {
                Aim(i * 0.15, 0);
                Extremes(new V3(_cy, -_sy, 0));
                for (double pitch = 0; pitch < 1.4; pitch += 0.3)
                {
                    Aim(i * 0.15, pitch);
                    Extremes(new V3(_sy * _sp, _cy * _sp, _cp));
                }
            }
            return keep.Select(i => all[i]).ToArray();
        }

        /// <summary>Obrys całego (rozłożonego) modelu pod danym kątem, w skali 1.</summary>
        private Rect Bounds(double yaw, double pitch)
        {
            _k = 1; _ox = _oy = 0;
            Aim(yaw, pitch);
            double x0 = 1e9, x1 = -1e9, y0 = 1e9, y1 = -1e9;
            foreach (var p in _hull)
            {
                var q = Project(p);
                x0 = Math.Min(x0, q.X); x1 = Math.Max(x1, q.X); y0 = Math.Min(y0, q.Y); y1 = Math.Max(y1, q.Y);
            }
            return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        }

        /// <summary>Układ kształtu: klapa na zawiasie, klawiatura uniesiona o lift (0..1).</summary>
        private Basis Place(RigShape s, double lift)
        {
            if (s.Lid)
            {
                double a = 0.02 + (1.9 - 0.02) * Lid, c = Math.Cos(a), n = Math.Sin(a);
                return new Basis(new V3(0, _scene!.Depth / 2, _scene.Deck + 0.2), new V3(1, 0, 0), new V3(0, -c, n), new V3(0, -n, -c));
            }
            if (s.Deck && lift > 0)
            {
                // klawiatura unosi się i lekko odchyla na tylnej krawędzi, jak podnoszona pokrywa
                double a = 0.2 * lift, c = Math.Cos(a), n = Math.Sin(a), back = _scene!.Depth / 2, h = _scene.Deck;
                V3 v = new(0, c, -n), w = new(0, n, c), hinge = new(0, back, h + 5.2 * lift);
                return new Basis(hinge - v * back - w * h, new V3(1, 0, 0), v, w);
            }
            return s.B;
        }

        /// <summary>Gdzie na ekranie jest część (początek linii od etykiety).</summary>
        public Point? AnchorOf(string key)
        {
            if (_scene == null || !_scene.Anchors.TryGetValue(key, out var a)) return null;
            SetCamera();
            return Project(a.At + a.Out * Spread);
        }

        private void SetCamera()
        {
            // po obróceniu model może być wyższy albo szerszy: wtedy lekko się oddala, zamiast wychodzić poza swoje miejsce
            if (_nowAt != (Yaw, Pitch))
            {
                _now = Bounds(Yaw, Pitch);
                _nowAt = (Yaw, Pitch);
            }
            Aim(Yaw, Pitch);
            double k = Math.Min(Math.Min(Frame.Width / _fit.Width, Frame.Height / _fit.Height), Math.Min(Frame.Width * 1.12 / _now.Width, Frame.Height / _now.Height));
            _k = Math.Max(0.1, k * Zoom);
            _ox = Frame.X + Frame.Width / 2 - (_now.X + _now.Width / 2) * _k;
            _oy = Frame.Y + Frame.Height / 2 - (_now.Y + _now.Height / 2) * _k;
        }

        // ------------------------------------------------------------------ kolory

        private static readonly Color Hot = Color.FromRgb(242, 112, 26), VeryHot = Color.FromRgb(232, 58, 40);

        private static readonly Dictionary<Tone, (Color Dark, Color Light)> Tones = new()
        {
            [Tone.Body] = (C(98, 99, 106), C(186, 188, 194)), [Tone.BodyTop] = (C(94, 95, 101), C(200, 202, 207)),
            [Tone.Cavity] = (C(15, 15, 17), C(36, 37, 41)), [Tone.Wall] = (C(58, 59, 64), C(128, 130, 137)), [Tone.Frame] = (C(72, 73, 80), C(150, 152, 159)),
            [Tone.Tray] = (C(37, 38, 42), C(204, 206, 211)), [Tone.Board] = (C(40, 43, 47), C(58, 61, 68)), [Tone.Trace] = (C(60, 64, 70), C(84, 88, 96)),
            [Tone.Sink] = (C(90, 91, 98), C(126, 128, 136)), [Tone.Part] = (C(74, 75, 82), C(104, 106, 113)), [Tone.Pad] = (C(56, 57, 62), C(74, 76, 82)),
            [Tone.Dark] = (C(31, 31, 34), C(42, 43, 47)), [Tone.Chip] = (C(152, 153, 160), C(178, 180, 187)),
            [Tone.Substrate] = (C(52, 62, 60), C(76, 92, 88)), [Tone.Copper] = (C(142, 108, 84), C(178, 138, 108)),
            [Tone.Light] = (C(212, 212, 218), C(238, 239, 242)), [Tone.Cell] = (C(176, 177, 184), C(226, 228, 232)), [Tone.Rotor] = (C(60, 61, 67), C(90, 92, 98)),
            [Tone.Blade] = (C(116, 117, 125), C(150, 152, 159)), [Tone.Hub] = (C(88, 89, 96), C(134, 136, 143)),
            [Tone.Key] = (C(48, 49, 54), C(62, 64, 70)), [Tone.Pcb] = (C(43, 66, 61), C(66, 102, 94)), [Tone.Ink] = (C(20, 20, 22), C(24, 24, 27)), [Tone.Mark] = (C(226, 227, 232), C(240, 241, 244)), [Tone.Tube] = (C(24, 24, 26), C(52, 53, 57)),
        };

        private static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
        private static Color ToneColor(Tone t) => ThemeManager.IsLight ? Tones[t].Light : Tones[t].Dark;

        private static Color Mix(Color a, Color b, double t) =>
            Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

        /// <summary>Poniżej 48 °C część ma swój kolor, potem coraz szybciej robi się pomarańczowa (90 °C), a jeszcze wyżej wpada w czerwień.</summary>
        internal static Color Heated(Color basis, double? temp, double amount)
        {
            if (temp is not { } t || amount <= 0) return basis;
            double x = Clamp((t - 48) / 42);
            var c = Mix(basis, Hot, x * x * (3 - 2 * x) * amount);
            return t > 88 ? Mix(c, VeryHot, Clamp((t - 88) / 12) * amount) : c;
        }

        private static readonly V3 Lamp = new(-0.42, -0.5, 0.76);
        private static double Lit(V3 n) => 0.5 + 0.62 * Math.Max(0, n.Dot(Lamp));

        private static readonly Dictionary<uint, SolidColorBrush> Paints = new();

        private static SolidColorBrush Paint(Color c, double light = 1, double alpha = 1)
        {
            static byte Q(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
            byte r = Q(c.R * light), g = Q(c.G * light), b = Q(c.B * light), a = Q(alpha * 255);
            uint key = (uint)(a << 24 | r << 16 | g << 8 | b);
            if (Paints.TryGetValue(key, out var hit)) return hit;
            if (Paints.Count > 3000) Paints.Clear();
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return Paints[key] = brush;
        }

        private static readonly Dictionary<(uint, int), Brush> Sheens = new();

        /// <summary>Duża powierzchnia: jaśniejsza od strony światła, ciemniejsza po przeciwnej - tylko o kilka procent.</summary>
        private static Brush Surface(Color c, double light, double sheen)
        {
            var flat = Paint(c, light);
            if (sheen <= 0) return flat;
            var k = ((uint)(flat.Color.R << 16 | flat.Color.G << 8 | flat.Color.B), (int)(sheen * 1000));
            if (Sheens.TryGetValue(k, out var hit)) return hit;
            if (Sheens.Count > 1200) Sheens.Clear();
            var g = new LinearGradientBrush(Paint(c, light * (1 + sheen)).Color, Paint(c, light * (1 - sheen)).Color, new Point(0.1, 0), new Point(0.9, 1));
            g.Freeze();
            return Sheens[k] = g;
        }

        private static readonly Dictionary<(Brush, int), Pen> Strokes = new();

        private static Pen Stroke(Brush b, double width, bool round = false)
        {
            var k = (b, (int)Math.Round(width * 8) * (round ? -1 : 1));
            if (Strokes.TryGetValue(k, out var hit)) return hit;
            if (Strokes.Count > 600) Strokes.Clear();
            var p = new Pen(b, Math.Max(1, Math.Abs(k.Item2)) / 8.0) { LineJoin = PenLineJoin.Round };
            if (round) p.StartLineCap = p.EndLineCap = PenLineCap.Round;
            p.Freeze();
            return Strokes[k] = p;
        }

        /// <summary>Cienka jasna krawędź; na tle okna w jasnym stylu - ciemna.</summary>
        private static Pen Line(double alpha, double width = 1, bool onBackground = false)
        {
            byte v = onBackground && ThemeManager.IsLight ? (byte)0 : (byte)255;
            return Stroke(Paint(Color.FromRgb(v, v, v), 1, alpha), width);
        }

        // ------------------------------------------------------------------ łopaty

        /// <summary>Przesuwa łopaty; reszta obrazu zostaje.</summary>
        public void Spin(Func<string, double> radians)
        {
            foreach (var sheet in _sheets)
                foreach (var b in sheet.Blades)
                {
                    double step = radians(b.Key);
                    if (step == 0) continue;
                    b.Phase = (b.Phase + step * b.Dir) % (Math.PI * 2);
                    SetBlade(b);
                }
        }

        public bool HasBlades => _body.Blades.Count > 0;

        private static void SetBlade(Blade b)
        {
            double c = Math.Cos(b.Phase), s = Math.Sin(b.Phase);
            var m = new Matrix(c, s, -s, c, 0, 0);
            m.Append(b.Plane);
            var t = new MatrixTransform(m);
            t.Freeze();
            b.Visual.Transform = t;
        }

        private static readonly Geometry BladeShape = MakeBlades();

        private static Geometry MakeBlades()
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
                for (int i = 0; i < 9; i++)
                {
                    double a = i * 2 * Math.PI / 9;
                    Point At(double t, double off) => new(Math.Cos(a + off + t * 0.1) * (0.3 + 0.6 * t / 5), Math.Sin(a + off + t * 0.1) * (0.3 + 0.6 * t / 5));
                    c.BeginFigure(At(0, 0), true, true);
                    for (int t = 1; t <= 5; t++) c.LineTo(At(t, 0), false, true);
                    for (int t = 5; t >= 0; t--) c.LineTo(At(t, 0.42), false, true);
                }
            g.Freeze();
            return g;
        }

        // ------------------------------------------------------------------ arkusze

        private static DrawingVisual Take(Sheet s)
        {
            if (s.Used == s.Pool.Count)
            {
                var v = new DrawingVisual();
                s.Pool.Add(v);
                s.V.Children.Add(v);
            }
            var next = s.Pool[s.Used++];
            next.Transform = null;   // wcześniej mogła to być łopata wentylatora
            return next;
        }

        private static void Close(Sheet s)
        {
            for (int i = s.Used; i < s.Pool.Count; i++)
            {
                s.Pool[i].Transform = null;
                s.Pool[i].CacheMode = null;
                s.Pool[i].RenderOpen().Close();
            }
        }

        private static void Clear(Sheet s)
        {
            if (s.Used == 0) return;
            s.Used = 0;
            s.Blades.Clear();
            Close(s);
        }

        private bool _cached;

        /// <summary>
        /// Poza obracaniem nieruchome elementy są gotowymi bitmapami: klatka tylko je składa, a nie liczy setek krawędzi od nowa.
        /// </summary>
        private void Cache(bool on)
        {
            _cached = on;
            double scale = on ? VisualTreeHelper.GetDpi(this).DpiScaleX : 1;
            foreach (var s in _sheets)
                for (int i = 0; i < s.Used; i++)
                {
                    var v = s.Pool[i];
                    bool want = on && !s.Blades.Any(b => ReferenceEquals(b.Visual, v));
                    if (want && v.CacheMode is BitmapCache c && c.RenderAtScale == scale) continue;
                    if (!want && v.CacheMode == null) continue;
                    v.CacheMode = want ? new BitmapCache(scale) { SnapsToDevicePixels = true } : null;
                }
        }

        /// <summary>Część pod klawiaturą laptopa.</summary>
        private bool Under(RigShape s) => _scene!.HasLid && !s.Lid && !s.Deck && !s.Rim && !s.Apart && s.Layer is > 1 and < 9;

        /// <summary>Całość od nowa, w docelowej skali.</summary>
        public void Draw()
        {
            _dirty = Part.All;
            Step(settled: true);
        }

        /// <summary>
        /// O tyle (w radianach) można obrócić model bez rysowania go od nowa. Arkusze laptopa są prawie płaskie, więc przekształcenie
        /// myli się wtedy o mniej niż piksel; komputer stacjonarny ma głębię i czeka tylko na ruch, który w ogóle widać.
        /// </summary>
        private double Slack => _scene!.HasLid ? 0.016 : 0.0025;

        /// <summary>Najkrótszy odstęp między rysowaniem całości: 60 razy na sekundę, także na ekranie 120 Hz i szybszym.</summary>
        internal const double RedrawMs = 15;
        private long _drawnAt;

        /// <summary>Komputer stacjonarny się obraca: następna klatka narysuje wszystko od nowa.</summary>
        public bool RedrawsAll => _scene is { HasLid: false } && _shot != (Yaw, Pitch, Open);

        private bool Turned()
        {
            if (double.IsNaN(_shot.Yaw)) return true;
            double by = Math.Max(Math.Max(Math.Abs(Yaw - _shot.Yaw), Math.Abs(Pitch - _shot.Pitch)), Math.Abs(Open - _shot.Open) * 3.2);
            if (by <= Slack) return false;
            return !_scene!.HasLid || by > 0.12 || System.Diagnostics.Stopwatch.GetElapsedTime(_drawnAt).TotalMilliseconds >= RedrawMs;
        }

        /// <summary>
        /// Kolejna klatka. Obrócenie albo otwieranie rysuje wszystko; zmiana rozmiaru, uniesienie klawiatury i wyróżnienie części
        /// to samo przekształcenie i przezroczystość arkuszy. Po ruchu (settled) obraz jest rysowany dokładnie, w ostrej skali 1:1.
        /// </summary>
        public void Step(bool settled)
        {
            if (_scene == null || !IsVisible || Frame.Width < 40 || Frame.Height < 40) return;
            SetCamera();
            bool turned = settled ? _shot != (Yaw, Pitch, Open) : Turned(), inside = !_scene.HasLid || Inside > 0 || _inside;
            if (turned || (settled && (Math.Abs(_k / _base.K - 1) > 1e-6 || Math.Abs(_ox - _base.X) + Math.Abs(_oy - _base.Y) > 0.01))) _dirty = Part.All;
            if (_scene.HasLid && inside != _drewInside) _dirty |= Part.Body;
            bool drew = _dirty != Part.None;
            if (drew)
            {
                var (k, x, y) = (_k, _ox, _oy);
                if (_dirty == Part.All)
                {
                    _base = (k, x, y);
                    _shot = (Yaw, Pitch, Open);
                    _drawnAt = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                // część arkuszy zmieniona w trakcie obracania: rysuje się w tym samym ustawieniu co pozostałe
                var view = (Yaw, Pitch, Open);
                (Yaw, Pitch, Open) = _shot;
                (_k, _ox, _oy) = _base;
                Aim(Yaw, Pitch);
                Redraw(inside);
                _redraws++;
                (Yaw, Pitch, Open) = view;
                (_k, _ox, _oy) = (k, x, y);
                Aim(Yaw, Pitch);
                _dirty = Part.None;
            }
            // przy obracaniu komputera stacjonarnego bitmapy żyłyby jedną klatkę
            bool cache = settled || !turned || _scene.HasLid;
            if (drew || cache != _cached) Cache(cache);
            Compose();
            DrawLeaders();
        }

        private bool _drewInside, _focusUnder;
        /// <summary>Ile razy coś narysowano od nowa (sprawdzają to testy płynności).</summary>
        private int _redraws;

        /// <summary>Laptop: części pod klawiaturą mają być gotowe, zanim zacznie się unosić.</summary>
        public void Prepare(bool inside)
        {
            if (_inside == inside) return;
            _inside = inside;
            Step(settled: false);
        }

        /// <summary>Składa gotowe arkusze: skala i miejsce modelu, uniesiona klawiatura, cień pod nią, wyróżnienie.</summary>
        private void Compose()
        {
            double s = _k / _base.K;
            _root.Transform = Math.Abs(s - 1) < 1e-9 && _ox == _base.X && _oy == _base.Y ? null : Fixed(new Matrix(s, 0, 0, s, _ox - _base.X * s, _oy - _base.Y * s));
            // wyróżniona część leży na osobnym arkuszu, więc reszta przygasa jako całość; w laptopie dopiero spod uniesionej klawiatury
            double t = Inside, rest = 1 - 0.68 * Highlight * t, bare = Smooth(Gone ?? (t - 0.3) / 0.66);
            _body.V.Opacity = _far.V.Opacity = _near.V.Opacity = rest;
            _focus.V.Opacity = Highlight <= 0 ? 0 : _focusUnder ? bare : 1;
            bool still = _shot == (Yaw, Pitch, Open);
            var deck = _scene!.HasLid ? _scene.Shapes.First(x => x.Deck) : null;
            var body = still || deck == null ? null : Fixed(Carry(deck, _scene.Deck * 0.6, 0));
            _far.V.Transform = _body.V.Transform = _shade.V.Transform = _near.V.Transform = _focus.V.Transform = body;
            _lid.V.Transform = _lidTop.V.Transform = still || deck == null ? null : Fixed(Carry(_scene.Shapes.First(x => x.Lid), 0.1, 0));
            if (deck == null) return;
            double shown = 1 - bare;
            _shade.V.Opacity = _drewInside ? 0.6 * (1 - Smooth(t * 1.25)) * rest : 0;
            _deck.V.Opacity = shown;
            _deck.V.Transform = shown > 0 && (t > 0 || !still) ? Fixed(Carry(deck, deck.H1, t)) : null;
        }

        private static MatrixTransform Fixed(Matrix m) { var t = new MatrixTransform(m); t.Freeze(); return t; }

        /// <summary>
        /// Płaskie przekształcenie, które przenosi narysowany arkusz (płaszczyzna kształtu na wysokości h) tam, gdzie leży teraz:
        /// po małym obrocie, otwarciu klapy i uniesieniu klawiatury. Liczone ze środka i czterech krawędzi, więc różnica
        /// wobec prawdziwej perspektywy rozkłada się po równo na wszystkie rogi.
        /// </summary>
        private Matrix Carry(RigShape s, double h, double lift)
        {
            double x0 = 1e9, x1 = -1e9, y0 = 1e9, y1 = -1e9;
            foreach (var p in s.Poly) { x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y); }
            double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
            Matrix Plane(double l)
            {
                var b = Place(s, l);
                Point o = Project(b.At(cx, cy, h)), r = Project(b.At(x1, cy, h)), q = Project(b.At(x0, cy, h)), u = Project(b.At(cx, y1, h)), d = Project(b.At(cx, y0, h));
                return new Matrix((r.X - q.X) / 2, (r.Y - q.Y) / 2, (u.X - d.X) / 2, (u.Y - d.Y) / 2,
                                  o.X / 2 + (r.X + q.X + u.X + d.X) / 8, o.Y / 2 + (r.Y + q.Y + u.Y + d.Y) / 8);
            }
            var view = (Yaw, Pitch, Open);
            var cam = (_k, _ox, _oy);
            (_k, _ox, _oy) = _base;
            (Yaw, Pitch, Open) = _shot;
            Aim(Yaw, Pitch);
            var m = Plane(0);
            (Yaw, Pitch, Open) = view;
            Aim(Yaw, Pitch);
            m.Invert();
            m.Append(Plane(lift));
            (_k, _ox, _oy) = cam;
            return m;
        }

        private readonly List<(RigShape S, double D)> _sort = new();
        private readonly List<RigShape>[] _groups = { new(), new(), new(), new(), new() };

        /// <summary>Rysuje zaznaczone arkusze (kamera stoi już w ustawieniu bazowym).</summary>
        private void Redraw(bool inside)
        {
            var scene = _scene!;
            bool lid = scene.HasLid;
            _order.Clear();
            _drewInside = inside && lid;
            foreach (var s in scene.Shapes)
                if (Shown(s) && (inside || !Under(s))) _sort.Add((s, Depth(s.Center + s.Out * Spread)));
            _sort.Sort((a, b) => a.S.Layer != b.S.Layer ? a.S.Layer.CompareTo(b.S.Layer) : b.D.CompareTo(a.D));

            var (far, near, cover, deck, body) = (_groups[0], _groups[1], _groups[2], _groups[3], _groups[4]);
            foreach (var g in _groups) g.Clear();
            foreach (var (s, d) in _sort) (s.Lid ? cover : s.Deck ? deck : !s.Apart ? body : d >= 0 ? far : near).Add(s);
            _sort.Clear();
            bool lidLast = lid && Lid <= 0.5;
            _order.AddRange(far);
            if (!lidLast) _order.AddRange(cover);
            _order.AddRange(body);
            _order.AddRange(deck);
            _order.AddRange(near);
            if (lidLast) _order.AddRange(cover);

            if ((_dirty & Part.Body) != 0)
            {
                Fill(_far, far);
                Fill(_body, body, ghosts: true);
                Fill(_near, near);
                Clear(_shade);
                if (_drewInside && scene.Shapes.FirstOrDefault(x => x.Hole.Length > 0 && x.Rim) is { } rim)
                {
                    using (var dc = Take(_shade).RenderOpen()) dc.DrawGeometry(Brushes.Black, null, Shape(rim.Hole, rim.B, rim.H1, default));
                    Close(_shade);
                }
            }
            if ((_dirty & Part.Lid) != 0)
            {
                Clear(lidLast ? _lid : _lidTop);
                Fill(lidLast ? _lidTop : _lid, cover);
            }
            if ((_dirty & Part.Deck) != 0) Fill(_deck, deck);
            if ((_dirty & Part.Focus) != 0)
            {
                var picked = _order.Where(s => s.Key.Length > 0 && !s.Lid && InFocus?.Invoke(s.Key) == true).ToList();
                _focusUnder = picked.Any(Under);
                Fill(_focus, picked);
            }
        }

        /// <summary>
        /// Jeden arkusz: kształty od najdalszych. Na każdej warstwie najpierw cienie, potem bryły, a na końcu łopaty wentylatorów,
        /// które dostają własne elementy, żeby mogły się kręcić bez przerysowywania reszty.
        /// </summary>
        private void Fill(Sheet sheet, List<RigShape> shapes, bool ghosts = false)
        {
            if (shapes.Count == 0) { Clear(sheet); return; }
            var phases = sheet.Blades.Select(b => b.Phase).ToArray();
            sheet.Blades.Clear();
            sheet.Used = 0;
            var dc = Take(sheet).RenderOpen();
            for (int at = 0; at < shapes.Count;)
            {
                int end = at;
                while (end < shapes.Count && shapes[end].Layer == shapes[at].Layer) end++;
                DrawShadows(dc, shapes, at, end);
                bool fans = false;
                for (int i = at; i < end; i++)
                {
                    var s = shapes[i];
                    switch (s.Kind)
                    {
                        case ShapeKind.Edge: dc.DrawLine(Line(s.Edge, 1, onBackground: true), Project(s.Path[0]), Project(s.Path[1])); break;
                        case ShapeKind.Glass:
                            _buf.Clear();
                            foreach (var q in s.Path) _buf.Add(Project(q));
                            dc.DrawGeometry(Paint(Colors.White, 1, s.Edge * (ThemeManager.IsLight ? 5 : 1)), null, Shape());
                            break;
                        case ShapeKind.Tube: DrawTube(dc, s); break;
                        default: DrawSolid(dc, s); fans |= s.Kind == ShapeKind.Fan; break;
                    }
                }
                if (fans)
                {
                    dc.Close();
                    for (int i = at; i < end; i++) if (shapes[i].Kind == ShapeKind.Fan) AddBlade(sheet, shapes[i], phases);
                    dc = Take(sheet).RenderOpen();
                }
                at = end;
            }
            // przednia ścianka oglądana z zewnątrz nie zasłania wnętrza: po chłodnicy i wentylatorach zostaje sam zarys
            if (ghosts)
                foreach (var g in _scene!.Shapes)
                    if (g.InnerOnly && g.Key.Length > 0 && !Shown(g)) dc.DrawGeometry(null, Line(0.13, 1, onBackground: true), Shape(g.Poly, g.B, g.H1, g.Out * Spread));
            dc.Close();
            Close(sheet);
        }

        private void AddBlade(Sheet sheet, RigShape s, double[] phases)
        {
            var blade = new Blade { Visual = Take(sheet), Key = s.Key, Dir = s.Dir };
            var o = s.Out * Spread;
            double h = s.H1 + 0.02;
            Point c = Project(s.B.At(s.C.X, s.C.Y, h) + o), u = Project(s.B.At(s.C.X + s.R, s.C.Y, h) + o), v = Project(s.B.At(s.C.X, s.C.Y + s.R, h) + o);
            blade.Plane = new Matrix(u.X - c.X, u.Y - c.Y, v.X - c.X, v.Y - c.Y, c.X, c.Y);
            blade.Phase = sheet.Blades.Count < phases.Length ? phases[sheet.Blades.Count] : sheet.Blades.Count * 0.7;
            double lit = Lit(s.B.W);
            blade.Visual.CacheMode = null;
            using (var bc = blade.Visual.RenderOpen())
            {
                bc.DrawGeometry(Paint(ToneColor(Tone.Blade), lit), null, BladeShape);
                // piasta: koło obraca się razem z łopatami, ale tego nie widać
                bc.DrawEllipse(Paint(ToneColor(Tone.Rotor), lit * 0.9), null, default, 0.32, 0.32);
                bc.DrawEllipse(Paint(ToneColor(Tone.Hub), lit), null, default, 0.28, 0.28);
            }
            SetBlade(blade);
            sheet.Blades.Add(blade);
        }

        private bool Shown(RigShape s)
        {
            if (!s.InnerOnly) return true;
            // ściana obudowy: widać ją tylko od środka, z drugiej strony byłaby przeszkodą
            var c = s.Center;
            return Depth(c + s.B.W * 0.1) < Depth(c) - 0.004;
        }

        public void DrawLeaders()
        {
            using var dc = _front.RenderOpen();
            if (LeadersOpacity < 0.02) return;
            double o = Math.Round(LeadersOpacity * 32) / 32;
            var line = Line(0.36 * o, 1, onBackground: true);
            var dot = Paint(ThemeManager.IsLight ? Colors.Black : Colors.White, 1, 0.92 * o);
            var halo = Line(0.35 * o, 2);
            foreach (var (from, elbow, to) in Leaders)
            {
                dc.DrawLine(line, from, elbow);
                dc.DrawLine(line, elbow, to);
                dc.DrawEllipse(dot, ThemeManager.IsLight ? halo : null, to, 2.6, 2.6);
            }
        }

        // ------------------------------------------------------------------ ścieżki

        private readonly List<Point> _buf = new(128);

        /// <summary>Zamknięty wielokąt z punktów w buforze.</summary>
        private StreamGeometry Shape()
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) Figure(c);
            g.Freeze();
            return g;
        }

        private void Figure(StreamGeometryContext c)
        {
            c.BeginFigure(_buf[0], true, true);
            c.PolyLineTo(_buf, true, false);
        }

        private StreamGeometry Shape(P2[] poly, Basis b, double h, V3 o)
        {
            _buf.Clear();
            foreach (var p in poly) _buf.Add(Project(b.At(p.X, p.Y, h) + o));
            return Shape();
        }

        /// <summary>Zbiera wielokąty o tym samym kolorze w jedną ścieżkę: mniej elementów do narysowania.</summary>
        private sealed class Mesh
        {
            private readonly List<(Brush B, Pen? P, StreamGeometry G, StreamGeometryContext C)> _runs = new();

            public StreamGeometryContext this[Brush b, Pen? p = null]
            {
                get
                {
                    for (int i = _runs.Count - 1; i >= 0; i--) if (ReferenceEquals(_runs[i].B, b) && ReferenceEquals(_runs[i].P, p)) return _runs[i].C;
                    var g = new StreamGeometry { FillRule = FillRule.Nonzero };
                    var c = g.Open();
                    _runs.Add((b, p, g, c));
                    return c;
                }
            }

            /// <summary>Kolejny kolor przykrywa poprzedni, więc przy zmianie trzeba najpierw narysować to, co zebrane.</summary>
            public bool Holds(Brush b, Pen? p) => _runs.Count == 0 || (ReferenceEquals(_runs[^1].B, b) && ReferenceEquals(_runs[^1].P, p));

            public void Flush(DrawingContext dc)
            {
                foreach (var (b, p, g, c) in _runs)
                {
                    c.Close();
                    g.Freeze();
                    dc.DrawGeometry(b, p, g);
                }
                _runs.Clear();
            }
        }

        private readonly Mesh _mesh = new();
        private Point[] _lo = new Point[96], _hi = new Point[96], _mid = new Point[96];

        private Point[] Into(ref Point[] at, P2[] poly, Basis b, double h, V3 o)
        {
            if (at.Length < poly.Length) at = new Point[poly.Length * 2];
            for (int i = 0; i < poly.Length; i++) at[i] = Project(b.At(poly[i].X, poly[i].Y, h) + o);
            return at;
        }

        private static double Cross(Point a, Point b) => a.X * b.Y - b.X * a.Y;

        /// <summary>
        /// Pas ścianek między dwoma obrysami; odwrócone tyłem są pomijane, a sąsiednie o tym samym kolorze łączą się w jeden wielokąt.
        /// Pas wchodzi odrobinę pod to, co rysuje się po nim - inaczej między ściankami prześwitywałoby tło.
        /// </summary>
        private void Walls(P2[] poly, Point[] lo, Point[] hi, Basis b, Color color, double glow, double slope, bool inward = false)
        {
            int n = poly.Length;
            double sign = b.Handed * (inward ? -1 : 1), m = Math.Sqrt(1 + slope * slope), side = inward ? -1 : 1;
            Span<int> tint = stackalloc int[n];
            for (int i = 0; i < n; i++)
            {
                int j = i + 1 == n ? 0 : i + 1;
                double area = Cross(lo[i], lo[j]) + Cross(lo[j], hi[j]) + Cross(hi[j], hi[i]) + Cross(hi[i], lo[i]);
                double ex = poly[j].X - poly[i].X, ey = poly[j].Y - poly[i].Y, len = Math.Sqrt(ex * ex + ey * ey);
                if (area * sign >= 0 || len < 1e-6) { tint[i] = -1; continue; }
                double u = ey / len * side / m, v = -ex / len * side / m, w = slope / m;
                tint[i] = (int)Math.Round((0.5 + 0.62 * Math.Max(0, b.U.Dot(Lamp) * u + b.V.Dot(Lamp) * v + b.W.Dot(Lamp) * w)) * 14);
            }
            int start = 0;
            while (start < n && tint[start] == tint[(start + n - 1) % n]) start++;
            if (start == n)
            {
                if (tint[0] < 0) return;
                start = 0;
            }
            for (int done = 0; done < n;)
            {
                int from = (start + done) % n, count = 1;
                while (done + count < n && tint[(from + count) % n] == tint[from]) count++;
                done += count;
                if (tint[from] < 0) continue;
                bool more = tint[(from + count) % n] >= 0;
                _buf.Clear();
                for (int i = 0; i <= count; i++) _buf.Add(lo[(from + i) % n]);
                if (more) _buf[^1] = Past(_buf[^2], _buf[^1], 0.6);
                for (int i = count; i >= 0; i--)
                {
                    int q = (from + i) % n;
                    var p = Past(lo[q], hi[q], 0.7);
                    if (i == count && more) p = new Point(p.X + _buf[count].X - lo[q].X, p.Y + _buf[count].Y - lo[q].Y);
                    _buf.Add(p);
                }
                Figure(_mesh[Paint(color, tint[from] / 14.0 * glow)]);
            }
        }

        /// <summary>Punkt za b, w kierunku od a, o px pikseli dalej.</summary>
        private static Point Past(Point a, Point b, double px)
        {
            double x = b.X - a.X, y = b.Y - a.Y, l = Math.Sqrt(x * x + y * y);
            return l < 1e-6 ? b : new Point(b.X + x / l * px, b.Y + y / l * px);
        }

        // ------------------------------------------------------------------ bryły

        /// <summary>Czy wierzch w tym układzie jest zwrócony do patrzącego.</summary>
        private bool Faces(Basis b, V3 o)
        {
            Point c = Project(b.O + o), u = Project(b.O + b.U + o), v = Project(b.O + b.V + o);
            return ((u.X - c.X) * (v.Y - c.Y) - (u.Y - c.Y) * (v.X - c.X)) * b.Handed < 0;
        }

        /// <summary>Miękkie ślady pod elementami jednej warstwy: ich obrysy odsunięte w stronę przeciwną do światła.</summary>
        private void DrawShadows(DrawingContext dc, List<RigShape> shapes, int from, int to)
        {
            var brush = Paint(Colors.Black, 1, 0.2);
            for (int pass = 0; pass < 2; pass++)
            {
                bool any = false;
                for (int i = from; i < to; i++)
                {
                    var s = shapes[i];
                    if (s.Shadow <= 0) continue;
                    var b = s.B;
                    var o = s.Out * Spread;
                    double up = Lamp.Dot(b.W);
                    if (up < 0.15 || !Faces(b, o)) continue;
                    double k = (pass == 0 ? 1 : 0.55) * s.Shadow, dx = Math.Clamp(-Lamp.Dot(b.U) / up, -1.4, 1.4) * k, dy = Math.Clamp(-Lamp.Dot(b.V) / up, -1.4, 1.4) * k;
                    _buf.Clear();
                    foreach (var p in pass == 0 ? s.Halo : s.Poly) _buf.Add(Project(b.At(p.X + dx, p.Y + dy, s.H0 + 0.004) + o));
                    Figure(_mesh[brush]);
                    any = true;
                }
                if (any) _mesh.Flush(dc);
            }
        }

        private void DrawTube(DrawingContext dc, RigShape s)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                _buf.Clear();
                for (int i = 0; i < s.Path.Length; i++) _buf.Add(Project(s.Path[i] + new V3(0, -2.5, 0) * (Spread * (1 - i / (double)s.Path.Length))));
                c.BeginFigure(_buf[0], false, false);
                c.PolyLineTo(_buf, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, Stroke(Paint(ToneColor(Tone.Tube)), Math.Max(1, 1.15 * _k), round: true), g);
            dc.DrawGeometry(null, Stroke(Paint(ToneColor(Tone.Key)), Math.Max(1, 0.45 * _k), round: true), g);
        }

        private double? TempOf(RigShape s) => _read.TryGetValue(s.HeatKey.Length > 0 ? s.HeatKey : s.Key, out var r) ? r.Temp : null;

        private void DrawSolid(DrawingContext dc, RigShape s)
        {
            var b = Place(s, 0);
            var o = s.Out * Spread;
            bool hover = s.Key.Length > 0 && InHover?.Invoke(s.Key) == true;
            double glow = hover ? 1.14 : 1;
            var temp = s.Heat > 0 ? TempOf(s) : null;
            var side = Heated(ToneColor(s.Side), temp, s.Heat);
            var top = Heated(ToneColor(s.Top), temp, s.Heat);

            if (s.Hole.Length > 0 && !s.Rim)
            {
                // wnętrze wgłębienia: dno i te ścianki, które widać przez otwór
                if (_scene!.HasLid && !_drewInside) return;
                dc.DrawGeometry(Surface(top, Lit(b.W), 0.1), null, Shape(s.Hole, b, s.Floor, o));
                Walls(s.Hole, Into(ref _lo, s.Hole, b, s.Floor, o), Into(ref _hi, s.Hole, b, s.H1, o), b, side, 1, 0, inward: true);
                _mesh.Flush(dc);
                return;
            }

            bool front = Faces(b, o);
            double cut = Math.Min(s.Bevel, (s.H1 - s.H0) * 0.6);
            Into(ref _lo, s.Poly, b, s.H0, o);
            Into(ref _mid, s.Poly, b, s.H1 - cut, o);
            Walls(s.Poly, _lo, _mid, b, side, glow, 0);
            _mesh.Flush(dc);
            if (s.Bevel > 0)
            {
                Walls(s.Poly, _mid, Into(ref _hi, s.Inner, b, s.H1, o), b, top, glow * 1.1, s.Bevel / Math.Max(0.02, cut));
                _mesh.Flush(dc);
            }

            double edge = s.Edge * (ThemeManager.IsLight ? 1.6 : 1) + (hover ? 0.3 : 0);
            // od tyłu (przymknięta klapa laptopa) widać spód zamiast wierzchu
            var face = front ? Shape(s.Inner, b, s.H1, o) : Shape(s.Poly, b, s.H0, o);
            if (s.Rim)
            {
                // sama krawędź: wierzch z otworem w środku
                face = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var c = face.Open())
                    foreach (var (q, h) in new[] { (s.Inner, s.H1), (s.Hole, s.H1) })
                    {
                        _buf.Clear();
                        foreach (var p in q) _buf.Add(Project(b.At(p.X, p.Y, h) + o));
                        Figure(c);
                    }
                face.Freeze();
            }
            dc.DrawGeometry(Surface(front ? top : side, Lit(front ? b.W : b.W * -1) * glow, s.Sheen), edge > 0.03 ? Line(Math.Min(0.9, edge)) : null, face);

            foreach (var d in s.Decals)
            {
                var db = s.Lid || s.Deck ? b : d.B;
                if (d.Kind == ShapeKind.Decal) { DrawDecal(dc, d, db, o, glow); continue; }
                if (d.Kind == ShapeKind.Dots) { DrawDots(dc, d, db, o, glow); continue; }
                _mesh.Flush(dc);
                if (d.Kind == ShapeKind.Screen) DrawScreen(dc, d, b);
                else if (d.Kind == ShapeKind.Text) DrawText(dc, d, db, o);
                else if (d.Kind == ShapeKind.Keys) DrawKeys(dc, d, b, glow);
            }
            _mesh.Flush(dc);
        }

        /// <summary>Kolejny płaski element: sąsiednie o tym samym kolorze rysują się razem.</summary>
        private void Lay(DrawingContext dc, Brush brush, Pen? pen)
        {
            if (!_mesh.Holds(brush, pen)) _mesh.Flush(dc);
            Figure(_mesh[brush, pen]);
        }

        private void DrawDecal(DrawingContext dc, RigShape d, Basis b, V3 o, double glow)
        {
            var poly = d.Poly;
            var color = d.Heat > 0 ? Heated(ToneColor(d.Top), TempOf(d), d.Heat) : ToneColor(d.Top);
            double light = Lit(b.W) * glow;
            if (d.Fill != FillKind.None)
            {
                string key = d.Fill switch { FillKind.Charge => "bat", FillKind.Memory => "ram", _ => d.Key };
                double level = _read.TryGetValue(key, out var r) ? Clamp(r.Level) : 0;
                double part = Clamp(level * d.Cells - d.Cell);
                if (part < 0.015) return;
                poly = Cut(poly, part, d.FillUp);
                light = 1;
                if (d.Accent) color = ThemeManager.AccentColor;
            }
            _buf.Clear();
            foreach (var p in poly) _buf.Add(Project(b.At(p.X, p.Y, d.H0) + o));
            // element na ściance odwróconej tyłem nie jest widoczny
            double area = 0;
            for (int i = 0; i < _buf.Count; i++) area += Cross(_buf[i], _buf[i + 1 == _buf.Count ? 0 : i + 1]);
            if (area * b.Handed >= 0) return;
            Lay(dc, Surface(color, light, d.Sheen), d.Edge > 0 ? Line(d.Edge) : null);
        }

        /// <summary>Cienka linia na ściance (szczelina, ścieżka) albo rząd okrągłych otworów.</summary>
        private void DrawDots(DrawingContext dc, RigShape d, Basis b, V3 o, double glow)
        {
            if (!Faces(b, o)) return;
            double dx = d.Poly[1].X - d.Poly[0].X, dy = d.Poly[1].Y - d.Poly[0].Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (d.MaxWidth > 0)
            {
                if (d.R * _k < 1) return;
                int n = Math.Max(1, (int)Math.Round(len / d.MaxWidth));
                var hole = Paint(ToneColor(d.Top));
                for (int i = 0; i <= n; i++)
                {
                    _buf.Clear();
                    for (int a = 0; a < 7; a++) _buf.Add(Project(b.At(d.Poly[0].X + dx * i / n + Dot[a].X * d.R / 2, d.Poly[0].Y + dy * i / n + Dot[a].Y * d.R / 2, d.H0) + o));
                    Lay(dc, hole, null);
                }
                return;
            }
            // bardzo cienka linia nie znika, tylko blednie
            double px = d.R * _k, w = Math.Max(d.R, 0.55 / _k) / 2, alpha = px < 0.55 ? Math.Round(px / 0.55 * 10) / 10 : 1;
            var brush = Paint(ToneColor(d.Top), Lit(b.W) * glow, alpha);
            for (int i = 1; i < d.Poly.Length; i++)
            {
                P2 p = d.Poly[i - 1], q = d.Poly[i];
                double ex = q.X - p.X, ey = q.Y - p.Y, l = Math.Sqrt(ex * ex + ey * ey), nx = -ey / l * w, ny = ex / l * w;
                _buf.Clear();
                _buf.Add(Project(b.At(p.X + nx, p.Y + ny, d.H0) + o));
                _buf.Add(Project(b.At(p.X - nx, p.Y - ny, d.H0) + o));
                _buf.Add(Project(b.At(q.X - nx, q.Y - ny, d.H0) + o));
                _buf.Add(Project(b.At(q.X + nx, q.Y + ny, d.H0) + o));
                Lay(dc, brush, null);
            }
        }

        private static readonly P2[] Dot = RigScene.Ring(0, 0, 1, 7);

        /// <summary>Klawisze: ścięte ostrosłupy z zaokrąglonymi rogami i nieco jaśniejszym środkiem, więc wyglądają na wypukłe.</summary>
        private void DrawKeys(DrawingContext dc, RigShape d, Basis b, double glow)
        {
            double lit = Lit(b.W) * glow, slope = d.Bevel / (d.H1 - d.H0);
            Color side = Mix(ToneColor(d.Side), ToneColor(d.Top), 0.55), top = ToneColor(d.Top);
            foreach (var (foot, head, _) in d.Caps) Walls(foot, Into(ref _lo, foot, b, d.H0, default), Into(ref _hi, head, b, d.H1, default), b, side, glow * 0.95, slope);
            _mesh.Flush(dc);
            void Tops(Brush brush, Func<(P2[] Foot, P2[] Head, P2[]? Dish), P2[]?> which, double h)
            {
                var c = _mesh[brush];
                foreach (var cap in d.Caps)
                {
                    if (which(cap) is not { } poly) continue;
                    _buf.Clear();
                    foreach (var p in poly) _buf.Add(Project(b.At(p.X, p.Y, h)));
                    Figure(c);
                }
                _mesh.Flush(dc);
            }
            Tops(Paint(top, lit * 1.06), x => x.Head, d.H1);
            Tops(Paint(top, lit * 1.2), x => x.Dish, d.H1 + 0.004);

            Brush ink = Paint(ToneColor(Tone.Mark), 1, 0.88), dim = Paint(ToneColor(Tone.Mark), 1, 0.6);
            foreach (var k in d.Keys)
            {
                if (k.Text.Length == 0) continue;
                double x = k.X + k.W / 2, y = k.Y + k.H / 2, h = d.H1 + 0.008;
                int turn = "←↑→↓".IndexOf(k.Text[0]);
                if (turn < 0) { Write(dc, b, default, k.Text, x, y, h, k.Size, k.W * 0.8, k.Dim ? dim : ink, 0.5, false, _mesh[k.Dim ? dim : ink]); continue; }
                // strzałki rysowane jako trójkąty: wyglądają tak samo w każdej czcionce
                double c = Math.Cos(Math.PI - turn * Math.PI / 2), n = Math.Sin(Math.PI - turn * Math.PI / 2);
                _buf.Clear();
                foreach (var (u, v) in new[] { (0.18, 0.0), (-0.12, 0.19), (-0.12, -0.19) }) _buf.Add(Project(b.At(x + u * c - v * n, y + u * n + v * c, h)));
                Figure(_mesh[dim]);
            }
            _mesh.Flush(dc);
        }

        /// <summary>Przycina wypełnienie do części długości.</summary>
        private static P2[] Cut(P2[] poly, double part, bool up)
        {
            if (part >= 0.999) return poly;
            double x0 = poly.Min(p => p.X), x1 = poly.Max(p => p.X), y0 = poly.Min(p => p.Y), y1 = poly.Max(p => p.Y);
            return up ? RigScene.Rect(x0, y0, x1 - x0, (y1 - y0) * part, 0.08, 2) : RigScene.Rect(x0, y0, (x1 - x0) * part, y1 - y0, Math.Min(0.28, Math.Min((x1 - x0) * part / 2, (y1 - y0) * 0.12)), 3);
        }

        // ------------------------------------------------------------------ napisy

        private sealed record GlyphText(Geometry G, Size S) { public Point[][]? Flat; }

        private static readonly Dictionary<string, GlyphText> Glyphs = new();
        private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        /// <summary>Kontur napisu o wysokości 100 jednostek; raz policzony zostaje w pamięci.</summary>
        private static GlyphText Glyph(string text, bool mono)
        {
            string key = (mono ? "m" : "s") + text;
            if (Glyphs.TryGetValue(key, out var hit)) return hit;
            if (Glyphs.Count > 400) Glyphs.Clear();
            var ft = new FormattedText(text, Loc.Culture, FlowDirection.LeftToRight, mono ? Mono : Face, 100, Brushes.White, 1);
            var g = ft.BuildGeometry(new Point(0, 0));
            g.Freeze();
            return Glyphs[key] = new GlyphText(g, new Size(ft.WidthIncludingTrailingWhitespace, ft.Height));
        }

        /// <summary>Kontur małego napisu z samych odcinków - przy tej wielkości nie widać różnicy, a rysuje się dużo szybciej.</summary>
        private static Point[][] Flat(GlyphText g) => g.Flat ??= g.G.GetFlattenedPathGeometry(0.9, ToleranceType.Absolute).Figures
            .Select(f => f.Segments.SelectMany(s => s is PolyLineSegment p ? p.Points : s is LineSegment l ? Enumerable.Repeat(l.Point, 1) : Enumerable.Empty<Point>()).Prepend(f.StartPoint).ToArray())
            .Where(f => f.Length > 2).ToArray();

        /// <summary>
        /// Napis leżący na ściance: (x, y) to punkt zaczepienia, align 0 - lewy brzeg, 0.5 - środek, 1 - prawy.
        /// Wystarcza przekształcenie płaskie liczone w środku napisu - na tak małym kawałku perspektywy nie widać.
        /// </summary>
        private void Write(DrawingContext dc, Basis b, V3 o, string text, double x, double y, double h, double size, double maxWidth, Brush color, double align = 0.5, bool mono = false, StreamGeometryContext? into = null)
        {
            if (text.Length == 0) return;
            var glyph = Glyph(text, mono);
            var s = glyph.S;
            double k = size / 72;   // wysokość wielkich liter to około 0,72 stopnia pisma
            if (s.Width * k > maxWidth) k = maxWidth / s.Width;
            double cx = x + (0.5 - align) * s.Width * k;
            Point c = Project(b.At(cx, y, h) + o), u = Project(b.At(cx + 1, y, h) + o), v = Project(b.At(cx, y - 1, h) + o);
            if (Math.Abs((v.Y - c.Y) * k * 72) + Math.Abs((v.X - c.X) * k * 72) < 5.5) return;   // nieczytelnie małe
            var m = new Matrix((u.X - c.X) * k, (u.Y - c.Y) * k, (v.X - c.X) * k, (v.Y - c.Y) * k, 0, 0);
            var mid = m.Transform(new Point(s.Width / 2, s.Height * 0.535));
            m.OffsetX = c.X - mid.X;
            m.OffsetY = c.Y - mid.Y;
            if (into != null)
            {
                foreach (var f in Flat(glyph))
                {
                    _buf.Clear();
                    foreach (var p in f) _buf.Add(m.Transform(p));
                    Figure(into);
                }
                return;
            }
            dc.PushTransform(Fixed(m));
            dc.DrawGeometry(color, null, glyph.G);
            dc.Pop();
        }

        private void DrawText(DrawingContext dc, RigShape d, Basis b, V3 o)
        {
            string text = d.Caption ? CaptionOf?.Invoke(d.Text) ?? "" : d.Text;
            Write(dc, b, o, text, d.C.X, d.C.Y, d.H0, d.R, d.MaxWidth, Paint(ToneColor(d.Top), 1, d.Top == Tone.Mark ? 0.85 : 1));
        }

        // ------------------------------------------------------------------ ekran laptopa

        /// <summary>Ekran laptopa: podpisany wykres - pobór mocy albo odczyt wskazanej części.</summary>
        private void DrawScreen(DrawingContext dc, RigShape d, Basis b)
        {
            if (Lid < 0.42) return;
            double x0 = d.Poly.Min(p => p.X), x1 = d.Poly.Max(p => p.X), y0 = d.Poly.Min(p => p.Y), y1 = d.Poly.Max(p => p.Y), h = d.H0 + 0.01;
            dc.DrawGeometry(Paint(Color.FromRgb(13, 13, 15)), null, Shape(d.Poly, b, d.H0, default));
            if (BootTime >= 0) { DrawBoot(dc, b, x0, x1, y0, y1, h); return; }
            if (Screen is not { } scr) return;
            Brush white = Paint(Color.FromRgb(236, 236, 240)), gray = Paint(Color.FromRgb(150, 151, 158));
            Color color = ThemeManager.AccentColor;
            Write(dc, b, default, scr.Title, x0 + 1.3, y1 - 1.75, h, 1.02, 18, gray, 0);
            Write(dc, b, default, scr.Value, x0 + 1.3, y1 - 4.5, h, 2.6, 20, white, 0);
            if (scr.Points.Count < 2) return;

            // wykres w dolnej części: linia podstawy i zakres czasu pod spodem
            double cy0 = y0 + 2.5, cy1 = y1 - 7, cx0 = x0 + 1.3, cx1 = x1 - 1.3;
            double low = scr.Low, high = scr.High;
            if (high <= low) high = Math.Max(low + 1, scr.Points.Max() * 1.15);
            Point At(double x, double y) => Project(b.At(x, y, h));
            dc.DrawLine(Stroke(Paint(Color.FromRgb(150, 151, 158), 1, 0.35), 1), At(cx0, cy0), At(cx1, cy0));
            Write(dc, b, default, scr.Span, cx0, y0 + 1.25, h, 0.8, 14, gray, 0);
            Write(dc, b, default, Loc.T("ChartNow"), cx1, y0 + 1.25, h, 0.8, 8, gray, 1);
            _buf.Clear();
            for (int i = 0; i < scr.Points.Count; i++)
                _buf.Add(At(cx0 + (cx1 - cx0) * i / (scr.Points.Count - 1.0), cy0 + (cy1 - cy0) * Clamp((scr.Points[i] - low) / (high - low))));
            var last = _buf[^1];
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(_buf[0], false, false);
                c.PolyLineTo(_buf, true, true);
            }
            g.Freeze();
            _buf.Add(At(cx1, cy0));
            _buf.Add(At(cx0, cy0));
            dc.DrawGeometry(Paint(color, 1, 0.14), null, Shape());
            dc.DrawGeometry(null, Stroke(Paint(color), 2, round: true), g);
            dc.DrawEllipse(Paint(color), null, last, 3.4, 3.4);
        }

        public const double BootLineTime = 0.3;
        /// <summary>Ile trwa cały pokaz: wygaszenie, wiersze i logo.</summary>
        public double BootLength => 0.9 + BootLines.Count * BootLineTime + 1.9;

        /// <summary>Ukryty żart: laptop w modelu wyłącza się i uruchamia od nowa.</summary>
        private void DrawBoot(DrawingContext dc, Basis b, double x0, double x1, double y0, double y1, double h)
        {
            double t = BootTime, mid = (x0 + x1) / 2, cy = (y0 + y1) / 2;
            var white = Color.FromRgb(236, 236, 240);
            void Bar(double x, double y, double w, double hh, Color c, double al) => dc.DrawGeometry(Paint(c, 1, al), null, Shape(RigScene.Rect(x, y, w, hh), b, h, default));
            if (t < 0.34)
            {
                // jak w starym kineskopie: obraz zapada się do linii, a linia do punktu
                double v = Clamp(1 - t / 0.16), u = Clamp(1 - (t - 0.16) / 0.18);
                Bar(mid - (x1 - x0) / 2 * u * 0.96, cy - Math.Max(0.12, (y1 - y0) / 2 * v), Math.Max(0.2, (x1 - x0) * u * 0.96), Math.Max(0.24, (y1 - y0) * v), white, 0.35 + 0.6 * (1 - v));
                return;
            }
            t -= 0.9;
            if (t < 0) return;
            double text = BootLines.Count * BootLineTime + 0.5;
            if (t < text)
            {
                int n = Math.Min(BootLines.Count, (int)(t / BootLineTime) + 1);
                for (int i = 0; i < n; i++)
                    Write(dc, b, default, BootLines[i], x0 + 1.2, y1 - 1.9 - i * 1.95, h, 0.92, x1 - x0 - 2.4, Paint(white), 0, mono: true);
                if ((int)(t * 3) % 2 == 0) Bar(x0 + 1.2, y1 - 2.4 - n * 1.95, 0.75, 1.1, white, 0.9);
                return;
            }
            t = Clamp((t - text) / 1.2);
            Write(dc, b, default, "Watted", mid, cy + 1.4, h, 3, 20, Paint(white));
            Bar(mid - 5, cy - 2.4, 10, 0.4, Color.FromRgb(52, 52, 56), 1);
            Bar(mid - 5, cy - 2.4, Math.Max(0.1, 10 * t * t * (3 - 2 * t)), 0.4, ThemeManager.AccentColor, 1);
        }

        // ------------------------------------------------------------------ wskazywanie

        private bool InBox(Point at, Basis b, double x0, double x1, double y0, double y1, double h0, double h1)
        {
            var pts = new List<Point>(8);
            foreach (double x in new[] { x0, x1 })
                foreach (double y in new[] { y0, y1 })
                    foreach (double z in new[] { h0, h1 }) pts.Add(Project(b.At(x, y, z)));
            return InHull(pts, at);
        }

        /// <summary>Punkt nad dolną częścią laptopa (klawiaturą albo podzespołami).</summary>
        public bool OverBase(Point at) =>
            _scene is { HasLid: true } s && InBox(at, Basis.Up, -15.6, 15.6, -s.Depth / 2, s.Depth / 2, 0, s.Deck + 0.2);

        /// <summary>Klucz części pod punktem (od najbliższej), pusty - nic; "logo" - napis pod ekranem laptopa.</summary>
        public string HitPart(Point at)
        {
            if (_scene == null) return "";
            SetCamera();
            double lift = Inside;
            if (_scene.HasLid && Lid > 0.9 && _scene.Shapes.FirstOrDefault(x => x.Lid) is { } lid && InBox(at, Place(lid, 0), -3.6, 3.6, 0.1, 1.45, 0, 0.02)) return "logo";
            for (int i = _order.Count - 1; i >= 0; i--)
            {
                var s = _order[i];
                if (s.Key.Length == 0 || s.Poly.Length == 0 || (s.Deck && lift > 0.7) || (lift < 0.15 && Under(s))) continue;
                var b = Place(s, lift);
                var o = s.Out * Spread;
                _buf.Clear();
                foreach (var p in s.Poly)
                {
                    _buf.Add(Project(b.At(p.X, p.Y, s.H0) + o));
                    _buf.Add(Project(b.At(p.X, p.Y, s.H1) + o));
                }
                if (InHull(_buf, at)) return s.Key;
            }
            return "";
        }

        /// <summary>Czy punkt leży w obrysie (otoczce wypukłej) zbioru punktów - obrysem graniastosłupa jest właśnie ona.</summary>
        internal static bool InHull(List<Point> pts, Point at)
        {
            if (at.X < pts.Min(p => p.X) || at.X > pts.Max(p => p.X) || at.Y < pts.Min(p => p.Y) || at.Y > pts.Max(p => p.Y)) return false;
            // punkt jest na zewnątrz, gdy wszystkie pozostałe widać z niego w kącie mniejszym niż 180 stopni
            var angles = pts.Select(p => Math.Atan2(p.Y - at.Y, p.X - at.X)).OrderBy(x => x).ToList();
            double gap = angles[0] + 2 * Math.PI - angles[^1];
            for (int i = 1; i < angles.Count; i++) gap = Math.Max(gap, angles[i] - angles[i - 1]);
            return gap < Math.PI;
        }
    }
}
