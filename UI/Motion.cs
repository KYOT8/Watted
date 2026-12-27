using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.UI
{
    /// <summary>
    /// Płynne pokazywanie i chowanie: <c>ui:Motion.Show="{Binding X}"</c> zamiast Visibility z konwerterem.
    /// Element rozwija się od zera do swojej wysokości (razem z marginesem), a reszta strony zjeżdża za nim,
    /// zamiast nagle przeskoczyć. Animacja trwa tylko w chwili zmiany; wyłącza ją ustawienie "Animacje".
    /// </summary>
    public static class Motion
    {
        internal static readonly IEasingFunction Out = Frozen(new QuinticEase { EasingMode = EasingMode.EaseOut });
        internal static readonly IEasingFunction InOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseInOut });
        internal static readonly IEasingFunction In = Frozen(new CubicEase { EasingMode = EasingMode.EaseIn });
        /// <summary>Lekkie przejechanie za cel i powrót.</summary>
        internal static readonly IEasingFunction Spring = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.32 });
        /// <summary>To samo, ledwo wyczuwalnie - dla długich dróg.</summary>
        internal static readonly IEasingFunction Soft = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.18 });

        private static IEasingFunction Frozen(EasingFunctionBase e) { e.Freeze(); return e; }

        internal static void Set(DependencyObject o, DependencyProperty p, double v)
        {
            ((IAnimatable)o).BeginAnimation(p, null);
            o.SetValue(p, v);
        }

        /// <summary>Animacja od bieżącej wartości; przed upływem opóźnienia wartość stoi w miejscu.</summary>
        internal static void To(DependencyObject o, DependencyProperty p, double v, int ms, IEasingFunction? ease = null, int delay = 0, Action? done = null)
        {
            if (!Anim.Enabled) { Set(o, p, v); done?.Invoke(); return; }
            var a = new DoubleAnimationUsingKeyFrames();
            double now = (double)o.GetValue(p);
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame(now, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            if (delay > 0) a.KeyFrames.Add(new LinearDoubleKeyFrame(now, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(v, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + ms)), ease));
            if (done != null) a.Completed += (_, _) => done();
            ((IAnimatable)o).BeginAnimation(p, a);
        }

        // bool?: pierwsza wartość z wiązania (także false) zawsze jest zmianą względem "nieustawione"
        public static readonly DependencyProperty ShowProperty = DependencyProperty.RegisterAttached(
            "Show", typeof(bool?), typeof(Motion), new PropertyMetadata(null, OnShow));

        public static bool? GetShow(DependencyObject d) => (bool?)d.GetValue(ShowProperty);
        public static void SetShow(DependencyObject d, bool? v) => d.SetValue(ShowProperty, v);

        private static readonly DependencyProperty RunProperty = DependencyProperty.RegisterAttached(
            "MotionRun", typeof(int), typeof(Motion), new PropertyMetadata(0));

        private static void OnShow(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement el) return;
            bool on = e.NewValue is true;
            int run = (int)el.GetValue(RunProperty) + 1;   // nowsza zmiana unieważnia koniec poprzedniej animacji
            el.SetValue(RunProperty, run);

            bool instant = e.OldValue == null || !Anim.Enabled || !el.IsLoaded || VisualTreeHelper.GetParent(el) is not UIElement { IsVisible: true };
            double from = el.IsVisible ? el.ActualHeight : 0;
            double fromOpacity = el.IsVisible ? el.Opacity : 0;
            if (instant)
            {
                Release(el);
                el.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            if (on)
            {
                Release(el);
                el.Visibility = Visibility.Visible;
                el.UpdateLayout();   // docelowa wysokość; przed narysowaniem klatki, więc nic nie mignie
                double to = el.ActualHeight;
                if (to <= 0) return;
                Run(el, from, to, fromOpacity, 1, 340, Out, () => { if ((int)el.GetValue(RunProperty) == run) Release(el); });
            }
            else
            {
                if (from <= 0) { Release(el); el.Visibility = Visibility.Collapsed; return; }
                Run(el, from, 0, fromOpacity, 0, 240, InOut, () =>
                {
                    if ((int)el.GetValue(RunProperty) != run) return;
                    el.Visibility = Visibility.Collapsed;
                    Release(el);
                });
            }
        }

        private static void Release(FrameworkElement el)
        {
            el.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
            el.BeginAnimation(FrameworkElement.MarginProperty, null);
            el.BeginAnimation(UIElement.OpacityProperty, null);
        }

        private static void Run(FrameworkElement el, double from, double to, double op0, double op1, int ms, IEasingFunction ease, Action done)
        {
            var dur = new Duration(TimeSpan.FromMilliseconds(ms));
            var full = el.Margin;
            var flat = new Thickness(full.Left, 0, full.Right, 0);
            bool opening = to > from;
            var h = new DoubleAnimation(from, to, dur) { EasingFunction = ease };
            h.Completed += (_, _) => done();
            el.BeginAnimation(FrameworkElement.MarginProperty, new ThicknessAnimation(opening ? flat : full, opening ? full : flat, dur) { EasingFunction = ease });
            el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(op0, op1, dur) { EasingFunction = ease });
            el.BeginAnimation(FrameworkElement.MaxHeightProperty, h);
        }
    }

    /// <summary>
    /// Pasek zakładek z jednym znacznikiem, który przesuwa się do wybranej zakładki (zamiast znikać i pojawiać się obok).
    /// </summary>
    public sealed class TabStrip : WrapPanel
    {
        private static readonly DependencyProperty PillProperty = DependencyProperty.Register(
            "Pill", typeof(Rect), typeof(TabStrip), new FrameworkPropertyMetadata(new Rect(), FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty PillBrushProperty = DependencyProperty.Register(
            nameof(PillBrush), typeof(Brush), typeof(TabStrip), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush? PillBrush { get => (Brush?)GetValue(PillBrushProperty); set => SetValue(PillBrushProperty, value); }

        private ToggleButton? _last;
        private Rect _target;

        public TabStrip()
        {
            SetResourceReference(PillBrushProperty, "AccentSoftBrush");
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => InvalidateArrange()));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = base.ArrangeOverride(finalSize);
            ToggleButton? sel = null;
            foreach (UIElement c in InternalChildren)
                if (c is ToggleButton { IsChecked: true, Visibility: Visibility.Visible } t) { sel = t; break; }
            if (sel == null)
            {
                _last = null;
                Place(new Rect(), animate: false);
                return size;
            }
            var slot = LayoutInformation.GetLayoutSlot(sel);
            var m = sel.Margin;
            var r = new Rect(slot.X + m.Left, slot.Y + m.Top, Math.Max(0, slot.Width - m.Left - m.Right), Math.Max(0, slot.Height - m.Top - m.Bottom));
            bool moved = !ReferenceEquals(sel, _last);
            if (moved || r != _target)
            {
                // zmiana zakładki - przesunięcie; sama zmiana szerokości (język, czcionka) - od razu, chyba że znacznik jest w drodze
                bool animate = _last != null && _target.Width > 0 && (moved || HasAnimatedProperties);
                _last = sel;
                Place(r, animate);
            }
            return size;
        }

        private void Place(Rect r, bool animate)
        {
            if (r == _target && !HasAnimatedProperties) return;
            _target = r;
            if (!animate || !Anim.Enabled || !IsVisible)
            {
                BeginAnimation(PillProperty, null);
                SetValue(PillProperty, r);
                return;
            }
            var a = new RectAnimation(r, TimeSpan.FromMilliseconds(300)) { EasingFunction = Motion.Out };
            a.Completed += (_, _) =>
            {
                if (_target != r) return;
                BeginAnimation(PillProperty, null);
                SetValue(PillProperty, r);
            };
            BeginAnimation(PillProperty, a);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var r = (Rect)GetValue(PillProperty);
            if (PillBrush != null && r.Width > 0 && r.Height > 0) dc.DrawRoundedRectangle(PillBrush, null, r, 10, 10);
        }
    }
}
