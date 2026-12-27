using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.Setup.UI
{
    /// <summary>
    /// Animacje: tylko przezroczystość i przesunięcia (liczone przez kartę graficzną, bez przeliczania układu).
    /// Gdy w Windows wyłączono animacje, wszystko dzieje się od razu.
    /// </summary>
    public static class Anim
    {
        public static bool Enabled => SystemParameters.ClientAreaAnimation && RenderCapability.Tier > 0;

        private static readonly IEasingFunction EaseOutCubic = new CubicEase { EasingMode = EasingMode.EaseOut };
        private static readonly IEasingFunction OutQuint = new QuinticEase { EasingMode = EasingMode.EaseOut };

        public static TranslateTransform Translate(UIElement e)
        {
            if (e.RenderTransform is TranslateTransform t && !t.IsFrozen) return t;
            if (e.RenderTransform is TransformGroup g)
                foreach (var c in g.Children)
                    if (c is TranslateTransform tt && !tt.IsFrozen) return tt;
            var n = new TranslateTransform();
            e.RenderTransform = n;
            return n;
        }

        private static DoubleAnimation A(double? from, double to, int ms, int delay, IEasingFunction? ease = null) =>
            new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = TimeSpan.FromMilliseconds(ms),
                BeginTime = TimeSpan.FromMilliseconds(delay),
                EasingFunction = ease ?? EaseOutCubic,
            };

        /// <summary>Wejście: pojawia się, przesuwając się o (dx, dy) do swojego miejsca.</summary>
        public static void In(UIElement e, double dx = 0, double dy = 14, int ms = 420, int delay = 0)
        {
            e.Visibility = Visibility.Visible;
            var t = Translate(e);
            if (!Enabled)
            {
                e.BeginAnimation(UIElement.OpacityProperty, null);
                t.BeginAnimation(TranslateTransform.XProperty, null);
                t.BeginAnimation(TranslateTransform.YProperty, null);
                e.Opacity = 1; t.X = 0; t.Y = 0;
                return;
            }
            e.Opacity = 0;
            e.BeginAnimation(UIElement.OpacityProperty, A(0, 1, (int)(ms * 0.8), delay));
            t.BeginAnimation(TranslateTransform.XProperty, A(dx, 0, ms, delay, OutQuint));
            t.BeginAnimation(TranslateTransform.YProperty, A(dy, 0, ms, delay, OutQuint));
        }

        /// <summary>Wyjście: znika, przesuwając się o (dx, dy); potem Collapsed.</summary>
        public static void Out(UIElement e, double dx = 0, double dy = -8, int ms = 200, Action? done = null)
        {
            var t = Translate(e);
            if (!Enabled)
            {
                e.Visibility = Visibility.Collapsed;
                done?.Invoke();
                return;
            }
            var fade = A(null, 0, ms, 0);
            fade.Completed += (_, __) =>
            {
                e.Visibility = Visibility.Collapsed;
                e.BeginAnimation(UIElement.OpacityProperty, null);
                t.BeginAnimation(TranslateTransform.XProperty, null);
                t.BeginAnimation(TranslateTransform.YProperty, null);
                e.Opacity = 1; t.X = 0; t.Y = 0;
                done?.Invoke();
            };
            e.BeginAnimation(UIElement.OpacityProperty, fade);
            t.BeginAnimation(TranslateTransform.XProperty, A(null, dx, ms, 0));
            t.BeginAnimation(TranslateTransform.YProperty, A(null, dy, ms, 0));
        }

        /// <summary>Przejście między stronami: stara odjeżdża w bok, nowa wjeżdża z drugiej strony, potem jej elementy po kolei.</summary>
        public static void Page(FrameworkElement? from, FrameworkElement to, bool forward, params UIElement[] stagger)
        {
            double d = forward ? 1 : -1;
            if (from != null && from != to) Out(from, -36 * d, 0, 180);
            In(to, 48 * d, 0, 420, from != null ? 90 : 0);
            int delay = from != null ? 150 : 60;
            foreach (var s in stagger)
            {
                // ukryty element (np. ostrzeżenie, którego teraz nie ma) zostaje ukryty - In() by go pokazał
                if (s.Visibility == Visibility.Collapsed) continue;
                In(s, 0, 14, 420, delay);
                delay += 55;
            }
        }

        /// <summary>Płynna zmiana wartości (np. pasek postępu).</summary>
        public static void To(DependencyObject o, DependencyProperty p, double to, int ms = 350)
        {
            if (!(o is IAnimatable a)) return;
            if (!Enabled) { a.BeginAnimation(p, null); o.SetValue(p, to); return; }
            a.BeginAnimation(p, A(null, to, ms, 0), HandoffBehavior.SnapshotAndReplace);
        }

        /// <summary>"Wyskoczenie": skala od małej do 1 z lekkim odbiciem.</summary>
        public static void Pop(UIElement e, int delay = 0)
        {
            e.Visibility = Visibility.Visible;
            var s = new ScaleTransform(1, 1);
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            e.RenderTransform = s;
            if (!Enabled) { e.Opacity = 1; return; }
            var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
            e.Opacity = 0;
            e.BeginAnimation(UIElement.OpacityProperty, A(0, 1, 220, delay));
            s.BeginAnimation(ScaleTransform.ScaleXProperty, A(0.5, 1, 480, delay, back));
            s.BeginAnimation(ScaleTransform.ScaleYProperty, A(0.5, 1, 480, delay, back));
        }
    }
}
