using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.UI
{
    /// <summary>
    /// Płynne stany kontrolek (najechanie, zaznaczenie) dla szablonów z App.xaml - tak jak w instalatorze.
    /// Szablon nazywa swoje części, a Fx je animuje (<c>ui:Fx.On="True"</c> w stylu):
    ///  - "Hov"   warstwa podświetlenia, pojawia się po najechaniu myszą,
    ///  - "Sel"   warstwa zaznaczenia (IsChecked), pojawia się po zaznaczeniu,
    ///  - "Glow"  poświata pod przyciskiem po najechaniu (schowana, gdy jej nie widać - efekt nic wtedy nie kosztuje),
    ///  - "Knob"  gałka przełącznika: przesuwa się na drugą stronę elementu "Track"; "KnobOn" zmienia jej kolor,
    ///  - "Badge" znaczek zaznaczenia: wyskakuje z lekkim odbiciem,
    ///  - "Mark"  ptaszek w znaczku (IconView): rysuje się po zaznaczeniu,
    ///  - "Body"  cała kontrolka: lekko ustępuje pod kliknięciem.
    /// Animacje trwają ułamek sekundy i tylko w chwili zmiany - bez stałej pracy w tle.
    /// Wyłącza je ustawienie "Animacje" (<see cref="Anim.Enabled"/>): wtedy stan zmienia się od razu.
    /// </summary>
    public static class Fx
    {
        public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached(
            "On", typeof(bool), typeof(Fx), new PropertyMetadata(false, OnChanged));

        public static bool GetOn(DependencyObject d) => (bool)d.GetValue(OnProperty);
        public static void SetOn(DependencyObject d, bool v) => d.SetValue(OnProperty, v);

        private static readonly IEasingFunction Ease;
        private static readonly IEasingFunction Pop;

        private sealed class Parts
        {
            public FrameworkElement? Hov, Sel, Glow, Knob, KnobOn, Track, Badge, Body;
            public IconView? Mark;
            public TranslateTransform? KnobMove;
            public ScaleTransform? BadgeScale, BodyScale;
        }

        private static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
            "FxParts", typeof(Parts), typeof(Fx), new PropertyMetadata(null));

        static Fx()
        {
            Ease = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
            Pop = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 });
        }

        private static IEasingFunction Frozen(EasingFunctionBase e)
        {
            e.Freeze();
            return e;
        }

        private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Control c) return;
            c.Loaded -= OnLoaded;
            c.MouseEnter -= OnHover;
            c.MouseLeave -= OnHover;
            c.IsEnabledChanged -= OnEnabled;
            if (c is ToggleButton t0)
            {
                t0.Checked -= OnCheck;
                t0.Unchecked -= OnCheck;
                t0.Indeterminate -= OnCheck;
            }
            if (e.NewValue is not true) return;
            c.Loaded += OnLoaded;
            c.MouseEnter += OnHover;
            c.MouseLeave += OnHover;
            c.IsEnabledChanged += OnEnabled;
            if (c is ToggleButton t)
            {
                t.Checked += OnCheck;
                t.Unchecked += OnCheck;
                t.Indeterminate += OnCheck;
            }
        }

        // ------------------------------------------------------------------ zdarzenia

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            var c = (Control)sender;
            c.ApplyTemplate();
            var p = new Parts
            {
                Hov = Part(c, "Hov"),
                Sel = Part(c, "Sel"),
                Glow = Part(c, "Glow"),
                Knob = Part(c, "Knob"),
                KnobOn = Part(c, "KnobOn"),
                Track = Part(c, "Track"),
                Badge = Part(c, "Badge"),
                Body = Part(c, "Body"),
                Mark = Part(c, "Mark") as IconView,
            };
            if (p.Body != null && c is ButtonBase press)
            {
                p.Body.RenderTransformOrigin = new Point(0.5, 0.5);
                p.BodyScale = p.Body.RenderTransform as ScaleTransform;
                if (p.BodyScale == null || p.BodyScale.IsFrozen) p.Body.RenderTransform = p.BodyScale = new ScaleTransform();
                press.RemoveHandler(UIElement.MouseLeftButtonDownEvent, OnDown);
                press.AddHandler(UIElement.MouseLeftButtonDownEvent, OnDown, handledEventsToo: true);
                press.LostMouseCapture -= OnUp;
                press.LostMouseCapture += OnUp;
            }
            if (p.Knob != null)
            {
                p.KnobMove = p.Knob.RenderTransform as TranslateTransform;
                if (p.KnobMove == null || p.KnobMove.IsFrozen) p.Knob.RenderTransform = p.KnobMove = new TranslateTransform();
            }
            if (p.Badge != null)
            {
                p.Badge.RenderTransformOrigin = new Point(0.5, 0.5);
                p.BadgeScale = p.Badge.RenderTransform as ScaleTransform;
                if (p.BadgeScale == null || p.BadgeScale.IsFrozen) p.Badge.RenderTransform = p.BadgeScale = new ScaleTransform();
            }
            c.SetValue(PartsProperty, p);
            // stan początkowy bez animacji
            Hover(c, p, instant: true);
            Check(c, p, instant: true);
        }

        private static void OnHover(object sender, System.Windows.Input.MouseEventArgs e)
        {
            var c = (Control)sender;
            if (c.GetValue(PartsProperty) is Parts p) Hover(c, p, instant: false);
        }

        private static void OnEnabled(object sender, DependencyPropertyChangedEventArgs e)
        {
            var c = (Control)sender;
            if (c.GetValue(PartsProperty) is Parts p) Hover(c, p, instant: !c.IsVisible);
        }

        private static void OnCheck(object sender, RoutedEventArgs e)
        {
            var c = (Control)sender;
            // przed pierwszym wczytaniem szablonu stan ustawi OnLoaded; ukryta kontrolka zmienia stan od razu
            if (c.GetValue(PartsProperty) is Parts p) Check(c, p, instant: !c.IsVisible);
        }

        private static readonly System.Windows.Input.MouseButtonEventHandler OnDown = (sender, _) =>
        {
            // kliknięcie w coś w środku (np. "Pokaż pliki") nie wciska całego kafelka
            if (sender is ButtonBase { IsPressed: true } b && b.GetValue(PartsProperty) is Parts p) Press(p, true);
        };

        private static void OnUp(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (((Control)sender).GetValue(PartsProperty) is Parts p) Press(p, false);
        }

        private static void Press(Parts p, bool down)
        {
            if (p.BodyScale == null || !Anim.Enabled) return;
            To(p.BodyScale, ScaleTransform.ScaleXProperty, down ? 0.985 : 1, down ? 80 : 260, false, down ? Ease : Pop);
            To(p.BodyScale, ScaleTransform.ScaleYProperty, down ? 0.96 : 1, down ? 80 : 260, false, down ? Ease : Pop);
        }

        // ------------------------------------------------------------------ stany

        private static void Hover(Control c, Parts p, bool instant)
        {
            bool on = c.IsMouseOver && c.IsEnabled;
            Fade(p.Hov, on ? 1 : 0, on ? 120 : 200, instant);
            if (p.Glow != null) Fade(p.Glow, on ? 0.45 : 0, on ? 180 : 240, instant, hideAtZero: true);
        }

        private static void Check(Control c, Parts p, bool instant)
        {
            bool on = c is ToggleButton { IsChecked: true };
            Fade(p.Sel, on ? 1 : 0, 180, instant);
            Fade(p.KnobOn, on ? 1 : 0, 180, instant);
            if (p.Mark != null)
            {
                if (instant || !Anim.Enabled || !on) { p.Mark.BeginAnimation(IconView.DrawnProperty, null); p.Mark.Drawn = 1; }
                else p.Mark.BeginAnimation(IconView.DrawnProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(40), EasingFunction = Ease });
            }

            if (p.KnobMove != null && p.Knob != null)
            {
                double travel = 0;
                if (on && p.Track != null)
                {
                    double track = double.IsNaN(p.Track.Width) ? p.Track.ActualWidth : p.Track.Width;
                    double knob = double.IsNaN(p.Knob.Width) ? p.Knob.ActualWidth : p.Knob.Width;
                    travel = Math.Max(0, track - knob - 2 * p.Knob.Margin.Left);
                }
                To(p.KnobMove, TranslateTransform.XProperty, travel, 200, instant, Ease);
            }

            if (p.BadgeScale != null && p.Badge != null)
            {
                p.Badge.Visibility = Visibility.Visible;
                Fade(p.Badge, on ? 1 : 0, on ? 140 : 160, instant);
                To(p.BadgeScale, ScaleTransform.ScaleXProperty, on ? 1 : 0.4, on ? 320 : 160, instant, on ? Pop : Ease);
                To(p.BadgeScale, ScaleTransform.ScaleYProperty, on ? 1 : 0.4, on ? 320 : 160, instant, on ? Pop : Ease);
            }
        }

        // ------------------------------------------------------------------ pomocnicze

        private static FrameworkElement? Part(Control c, string name) =>
            c.Template?.FindName(name, c) as FrameworkElement;

        private static void Fade(FrameworkElement? el, double to, int ms, bool instant, bool hideAtZero = false)
        {
            if (el == null) return;
            if (instant || !Anim.Enabled)
            {
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Opacity = to;
                if (hideAtZero) el.Visibility = to <= 0 ? Visibility.Hidden : Visibility.Visible;
                return;
            }
            if (Math.Abs(el.Opacity - to) < 0.001 && !el.HasAnimatedProperties) return;
            if (hideAtZero && to > 0) el.Visibility = Visibility.Visible;
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = Ease };
            if (hideAtZero && to <= 0)
                a.Completed += (_, _) => { if (el.Opacity <= 0.001) el.Visibility = Visibility.Hidden; };
            el.BeginAnimation(UIElement.OpacityProperty, a);
        }

        // ------------------------------------------------------------------ Pulse

        /// <summary>
        /// Pulsowanie (kropka "trwa"): animacja działa tylko, gdy element widać - ukryty element z niekończącą się
        /// animacją i tak zmuszałby WPF do rysowania klatek. W kodzie, bo nazwany BeginStoryboard w stylu bazowym
        /// (BasedOn) nie jest widoczny dla StopStoryboard w stylu pochodnym (wyjątek WPF).
        /// </summary>
        public static readonly DependencyProperty PulseProperty = DependencyProperty.RegisterAttached(
            "Pulse", typeof(bool), typeof(Fx), new PropertyMetadata(false, OnPulseChanged));

        public static bool GetPulse(DependencyObject d) => (bool)d.GetValue(PulseProperty);
        public static void SetPulse(DependencyObject d, bool v) => d.SetValue(PulseProperty, v);

        private static void OnPulseChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement el) return;
            el.IsVisibleChanged -= OnPulseVisible;
            if (e.NewValue is true) el.IsVisibleChanged += OnPulseVisible;
            UpdatePulse(el);
        }

        private static void OnPulseVisible(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is UIElement el) UpdatePulse(el);
        }

        private static void UpdatePulse(UIElement el)
        {
            if (GetPulse(el) && el.IsVisible && Anim.Enabled)
            {
                var a = new DoubleAnimation(1, 0.25, TimeSpan.FromMilliseconds(800))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = Ease,
                };
                el.BeginAnimation(UIElement.OpacityProperty, a);
            }
            else el.BeginAnimation(UIElement.OpacityProperty, null);
        }

        private static void To(Animatable target, DependencyProperty dp, double to, int ms, bool instant, IEasingFunction ease)
        {
            if (instant || !Anim.Enabled)
            {
                target.BeginAnimation(dp, null);
                target.SetValue(dp, to);
                return;
            }
            target.BeginAnimation(dp, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        }
    }
}
