using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Watted.UI
{
    /// <summary>
    /// Karta panelu nad paskiem, która zmienia kształt zamiast przeskakiwać: wyrasta z miejsca kliknięcia w pasek, zwija się
    /// do niego z powrotem, a przy zmianie treści płynnie przechodzi do nowej wysokości. Treść ma od razu docelowy układ -
    /// animuje się tylko widoczny kształt, więc tekst się nie przelicza.
    /// </summary>
    public sealed class MorphCard : Decorator
    {
        private const double Corner = 20, SeedW = 120, SeedH = 14;

        private static DependencyProperty Inset(string name) => DependencyProperty.Register(name, typeof(double), typeof(MorphCard),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((MorphCard)d).Follow()));
        // o ile widoczny kształt jest z każdej strony mniejszy od karty; ujemnie - większy
        private static readonly DependencyProperty L = Inset("InsetL"), T = Inset("InsetT"), R = Inset("InsetR"), B = Inset("InsetB");

        private readonly Border _body;
        private readonly RectangleGeometry _clip = new();
        private readonly TranslateTransform _ride = new();
        private readonly Brush _fill;
        private readonly Pen _edge;
        private Size _size;
        private bool _open;

        public MorphCard(Brush fill, Brush edge, Thickness padding)
        {
            (_fill, _edge) = (fill, new Pen(edge, 1));
            Child = _body = new Border { Padding = padding, Clip = _clip, RenderTransform = _ride };
            UseLayoutRounding = true;
        }

        public UIElement? Body { get => _body.Child; set => _body.Child = value; }

        /// <summary>Pasek jest nad kartą, a nie pod nią.</summary>
        public bool FromTop { get; set; }

        /// <summary>Odstęp od paska - na początku kształt go dotyka.</summary>
        public double Gap { get; set; }

        /// <summary>To, co widać (w układzie karty).</summary>
        public Rect Shape
        {
            get
            {
                double l = (double)GetValue(L), t = (double)GetValue(T);
                return new Rect(l, t, Math.Max(0, _size.Width - l - (double)GetValue(R)), Math.Max(0, _size.Height - t - (double)GetValue(B)));
            }
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            var was = _size;
            _size = base.ArrangeOverride(arrangeSize);
            // treść urosła albo zmalała: krawędź przy pasku stoi, a druga dojeżdża na nowe miejsce
            if (_open && Anim.Enabled && Math.Abs(was.Height - _size.Height) > 0.5)
            {
                var side = FromTop ? B : T;
                Motion.Set(this, side, (double)GetValue(side) + _size.Height - was.Height);
                Motion.To(this, side, 0, 360, Motion.Soft);
            }
            Follow();
            return _size;
        }

        /// <summary>Treść jedzie z krawędzią dalszą od paska, więc nagłówek jest widoczny przez całą zmianę.</summary>
        private void Follow()
        {
            var s = Shape;
            _ride.Y = FromTop ? 0 : s.Top;
            _clip.Rect = FromTop ? s : new Rect(s.X, 0, s.Width, s.Height);
            _clip.RadiusX = _clip.RadiusY = Round(s);
        }

        private static double Round(Rect s) => Math.Min(Corner, Math.Min(s.Width, s.Height) / 2);

        protected override void OnRender(DrawingContext dc)
        {
            var s = Shape;
            if (s.Width <= 1 || s.Height <= 1) return;
            s.Inflate(-0.5, -0.5);
            dc.DrawRoundedRectangle(_fill, _edge, s, Round(s), Round(s));
        }

        // ------------------------------------------------------------------ otwieranie i zamykanie

        private (double L, double R) Seed(double x)
        {
            double w = Math.Min(SeedW, _size.Width), l = Math.Clamp(x - w / 2, 0, _size.Width - w);
            return (l, _size.Width - l - w);
        }

        /// <param name="x">Środek klikniętego miejsca paska (w układzie karty).</param>
        public void Open(double x)
        {
            _open = true;
            if (!Anim.Enabled) return;
            var (l, r) = Seed(x);
            var (near, far) = FromTop ? (T, B) : (B, T);
            Motion.Set(this, L, l);
            Motion.Set(this, R, r);
            Motion.Set(this, near, -Gap);
            Motion.Set(this, far, _size.Height + Gap - SeedH);
            Motion.Set(this, OpacityProperty, 0);
            Motion.To(this, OpacityProperty, 1, 60);
            Motion.To(this, L, 0, 380, Motion.Soft, 50);
            Motion.To(this, R, 0, 380, Motion.Soft, 50);
            Motion.To(this, near, 0, 300, Motion.Out, 60);
            Motion.To(this, far, 0, 420, Motion.Soft);
        }

        /// <summary>Ta sama droga z powrotem, krócej. <paramref name="done"/> przychodzi zawsze, także gdy animacji nie ma.</summary>
        public void Close(double x, Action done)
        {
            _open = false;
            IsHitTestVisible = false;
            if (!Anim.Enabled || !IsVisible) { done(); return; }
            var (l, r) = Seed(x);
            var (near, far) = FromTop ? (T, B) : (B, T);
            Motion.To(_body, OpacityProperty, 0, 90);
            Motion.To(this, L, l, 200, Motion.InOut, 30);
            Motion.To(this, R, r, 200, Motion.InOut, 30);
            Motion.To(this, far, _size.Height + Gap - SeedH, 220, Motion.InOut);
            Motion.To(this, near, -Gap, 120, Motion.In, 110);
            Motion.To(this, OpacityProperty, 0, 60, null, 180);
            var end = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            end.Tick += (_, _) => { end.Stop(); done(); };
            end.Start();
        }

        // ------------------------------------------------------------------ treść

        /// <summary>Kolejne wiersze wchodzą jeden po drugim.</summary>
        /// <param name="dx">Skąd nadjeżdżają w poziomie (zmiana strony).</param>
        public static void Reveal(Panel rows, double dx = 0, double dy = 14, int delay = 0, int step = 26)
        {
            if (!Anim.Enabled) return;
            int i = 0;
            foreach (UIElement row in rows.Children)
                if (row.Visibility == Visibility.Visible) Enter(row, dx, dy, delay + Math.Min(i++, 12) * step);
        }

        /// <summary>Element wjeżdża z podanego kierunku.</summary>
        public static void Enter(UIElement e, double dx, double dy, int delay = 0)
        {
            if (!Anim.Enabled) return;
            var move = new TranslateTransform(dx, dy);
            e.RenderTransform = move;
            Motion.Set(e, OpacityProperty, 0);
            Motion.To(e, OpacityProperty, 1, 180, null, delay);
            Motion.To(move, TranslateTransform.XProperty, 0, 340, Motion.Out, delay);
            Motion.To(move, TranslateTransform.YProperty, 0, 340, Motion.Out, delay);
        }

        /// <summary>Jeden element wyskakuje na swoje miejsce.</summary>
        public static void Pop(FrameworkElement e, int delay, double from = 0.4)
        {
            if (!Anim.Enabled) return;
            var zoom = new ScaleTransform(from, from);
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            e.RenderTransform = zoom;
            Motion.Set(e, OpacityProperty, 0);
            Motion.To(e, OpacityProperty, 1, 140, null, delay);
            Motion.To(zoom, ScaleTransform.ScaleXProperty, 1, 300, Motion.Spring, delay);
            Motion.To(zoom, ScaleTransform.ScaleYProperty, 1, 300, Motion.Spring, delay);
        }
    }
}
