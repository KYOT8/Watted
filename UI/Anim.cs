using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Lekkie animacje do użycia w XAML (dołączane właściwości):
    ///  - Entrance="load" / "show": łagodne pojawienie się (przezroczystość + 10 px w górę); w listach po kolei,
    ///    "show" dodatkowo przy każdym pokazaniu (np. przełączenie sekcji),
    ///  - Hover="1.02": delikatne powiększenie po najechaniu myszą,
    ///  - Grow="True": pasek rośnie od lewej (wykresy porównań),
    ///  - CountUp="True": liczba w tekście "odlicza" do wyniku, gdy pojawia się pierwszy raz (wymaga NotifyOnTargetUpdated).
    /// Wszystko wyłącza ustawienie "Animacje" (<see cref="Enabled"/>).
    /// </summary>
    public static class Anim
    {
        /// <summary>Globalny wyłącznik - ustawienie "Animacje" w wyglądzie aplikacji.</summary>
        public static bool Enabled { get; set; } = true;

        private static readonly IEasingFunction Ease = new QuinticEase { EasingMode = EasingMode.EaseOut };

        // ------------------------------------------------------------------ wspólne: przekształcenia i indeks w liście

        /// <summary>Grupa przekształceń [skala, przesunięcie] tworzona raz na element.</summary>
        private static (ScaleTransform Scale, TranslateTransform Move) Transforms(UIElement e)
        {
            if (e.RenderTransform is TransformGroup { Children.Count: 2 } g &&
                g.Children[0] is ScaleTransform s && g.Children[1] is TranslateTransform t && !g.IsFrozen)
                return (s, t);
            var scale = new ScaleTransform(1, 1);
            var move = new TranslateTransform();
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(move);
            e.RenderTransform = group;
            return (scale, move);
        }

        /// <summary>Pozycja elementu w liście (ItemsControl) albo 0.</summary>
        private static int ItemIndex(DependencyObject d)
        {
            DependencyObject? cur = d;
            for (int depth = 0; cur != null && depth < 12; depth++)
            {
                var parent = VisualTreeHelper.GetParent(cur);
                if (parent is Panel panel && ItemsControl.GetItemsOwner(panel) is { } owner)
                {
                    int i = owner.ItemContainerGenerator.IndexFromContainer(cur);
                    return Math.Max(0, i);
                }
                cur = parent;
            }
            return 0;
        }

        private static DoubleAnimationUsingKeyFrames Delayed(double from, double to, TimeSpan delay, TimeSpan duration)
        {
            // do końca opóźnienia trzymamy wartość początkową (bez mignięcia), potem płynne przejście
            var a = new DoubleAnimationUsingKeyFrames { Duration = delay + duration, FillBehavior = FillBehavior.Stop };
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            if (delay > TimeSpan.Zero) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(delay)));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(delay + duration), Ease));
            return a;
        }

        // ------------------------------------------------------------------ Entrance

        public static readonly DependencyProperty EntranceProperty = DependencyProperty.RegisterAttached(
            "Entrance", typeof(string), typeof(Anim), new PropertyMetadata("", OnEntranceChanged));

        public static string GetEntrance(DependencyObject d) => (string)d.GetValue(EntranceProperty);
        public static void SetEntrance(DependencyObject d, string v) => d.SetValue(EntranceProperty, v);

        private static readonly DependencyProperty LastPlayProperty = DependencyProperty.RegisterAttached(
            "LastPlay", typeof(long), typeof(Anim), new PropertyMetadata(0L));

        private static void OnEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe) return;
            fe.Loaded -= OnEntranceLoaded;
            fe.IsVisibleChanged -= OnEntranceVisible;
            string mode = e.NewValue as string ?? "";
            if (mode.Length == 0) return;
            fe.Loaded += OnEntranceLoaded;
            if (mode == "show") fe.IsVisibleChanged += OnEntranceVisible;
        }

        private static void OnEntranceLoaded(object sender, RoutedEventArgs e) => PlayEntrance((FrameworkElement)sender);

        private static void OnEntranceVisible(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true) PlayEntrance((FrameworkElement)sender);
        }

        /// <summary>Jednorazowe pojawienie się elementu (np. sekcja po przełączeniu).</summary>
        public static void Play(FrameworkElement? fe)
        {
            if (fe != null) PlayEntrance(fe);
        }

        private static void PlayEntrance(FrameworkElement fe)
        {
            if (!Enabled || !fe.IsVisible) return;
            // Loaded i IsVisibleChanged przychodzą razem przy pierwszym pokazaniu - animujemy raz
            long now = Environment.TickCount64;
            if (now - (long)fe.GetValue(LastPlayProperty) < 150) return;
            fe.SetValue(LastPlayProperty, now);

            var delay = TimeSpan.FromMilliseconds(Math.Min(ItemIndex(fe), 10) * 35);
            var duration = TimeSpan.FromMilliseconds(400);
            var (_, move) = Transforms(fe);
            fe.BeginAnimation(UIElement.OpacityProperty, Delayed(0, 1, delay, duration));
            move.BeginAnimation(TranslateTransform.YProperty, Delayed(14, 0, delay, duration));
        }

        // ------------------------------------------------------------------ Hover

        public static readonly DependencyProperty HoverProperty = DependencyProperty.RegisterAttached(
            "Hover", typeof(double), typeof(Anim), new PropertyMetadata(0.0, OnHoverChanged));

        public static double GetHover(DependencyObject d) => (double)d.GetValue(HoverProperty);
        public static void SetHover(DependencyObject d, double v) => d.SetValue(HoverProperty, v);

        private static void OnHoverChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement el) return;
            el.MouseEnter -= OnHoverEnter;
            el.MouseLeave -= OnHoverLeave;
            el.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, PressDown);
            el.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, PressUp);
            if (e.NewValue is double v && v > 0)
            {
                el.RenderTransformOrigin = new Point(0.5, 0.5);
                el.MouseEnter += OnHoverEnter;
                el.MouseLeave += OnHoverLeave;
                // wciśnięcie: element lekko "ugina się" pod kursorem (jak w instalatorze)
                el.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, PressDown, true);
                el.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, PressUp, true);
            }
        }

        private static readonly System.Windows.Input.MouseButtonEventHandler PressDown = (s, _) =>
        {
            if (s is UIElement el && Enabled && el.IsEnabled) ScaleTo(el, 0.975, 90);
        };

        private static readonly System.Windows.Input.MouseButtonEventHandler PressUp = (s, _) =>
        {
            if (s is UIElement el) ScaleTo(el, el.IsMouseOver && el.IsEnabled ? GetHover(el) : 1, 180);
        };

        private static void OnHoverEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            var el = (UIElement)sender;
            if (!Enabled || !el.IsEnabled) return;
            ScaleTo(el, GetHover(el), 140);
        }

        private static void OnHoverLeave(object sender, System.Windows.Input.MouseEventArgs e) => ScaleTo((UIElement)sender, 1, 180);

        private static void ScaleTo(UIElement el, double to, int ms)
        {
            var (scale, _) = Transforms(el);
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(Enabled ? ms : 1)) { EasingFunction = Ease };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        // ------------------------------------------------------------------ Grow (paski)

        public static readonly DependencyProperty GrowProperty = DependencyProperty.RegisterAttached(
            "Grow", typeof(bool), typeof(Anim), new PropertyMetadata(false, OnGrowChanged));

        public static bool GetGrow(DependencyObject d) => (bool)d.GetValue(GrowProperty);
        public static void SetGrow(DependencyObject d, bool v) => d.SetValue(GrowProperty, v);

        private static void OnGrowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe) return;
            fe.Loaded -= OnGrowLoaded;
            if (e.NewValue is true) fe.Loaded += OnGrowLoaded;
        }

        private static void OnGrowLoaded(object sender, RoutedEventArgs e)
        {
            var fe = (FrameworkElement)sender;
            if (!Enabled) return;
            fe.RenderTransformOrigin = new Point(0, 0.5);
            var (scale, _) = Transforms(fe);
            var delay = TimeSpan.FromMilliseconds(Math.Min(ItemIndex(fe), 10) * 55);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, Delayed(0, 1, delay, TimeSpan.FromMilliseconds(650)));
        }

        // ------------------------------------------------------------------ CountUp (liczby)

        public static readonly DependencyProperty CountUpProperty = DependencyProperty.RegisterAttached(
            "CountUp", typeof(bool), typeof(Anim), new PropertyMetadata(false, OnCountUpChanged));

        public static bool GetCountUp(DependencyObject d) => (bool)d.GetValue(CountUpProperty);
        public static void SetCountUp(DependencyObject d, bool v) => d.SetValue(CountUpProperty, v);

        private static readonly DependencyProperty LastTextProperty = DependencyProperty.RegisterAttached(
            "LastText", typeof(string), typeof(Anim), new PropertyMetadata(""));

        private static readonly DependencyProperty RunProperty = DependencyProperty.RegisterAttached(
            "Run", typeof(CountRun), typeof(Anim), new PropertyMetadata(null));

        private static void OnCountUpChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb) return;
            tb.RemoveHandler(Binding.TargetUpdatedEvent, new EventHandler<DataTransferEventArgs>(OnTextUpdated));
            if (e.NewValue is true)
            {
                tb.AddHandler(Binding.TargetUpdatedEvent, new EventHandler<DataTransferEventArgs>(OnTextUpdated));
                tb.SetValue(LastTextProperty, tb.Text ?? "");
            }
        }

        private static readonly Regex NumberRx = new(@"^(?<pre>[^\d]*?)(?<num>\d[\d\u00A0\u202F ]*(?:[.,]\d+)?)(?<post>.*)$", RegexOptions.Compiled | RegexOptions.Singleline);

        private static void OnTextUpdated(object? sender, DataTransferEventArgs e)
        {
            if (sender is not TextBlock tb || e.Property != TextBlock.TextProperty) return;
            string text = tb.Text ?? "";
            string prev = (string)tb.GetValue(LastTextProperty);
            tb.SetValue(LastTextProperty, text);
            (tb.GetValue(RunProperty) as CountRun)?.Stop();
            tb.SetValue(RunProperty, null);

            // tylko pierwsze pojawienie się wyniku ("—" / "…" → liczba); bieżące odczyty zmieniają się bez animacji
            if (!Enabled || !tb.IsVisible || HasDigit(prev) || !HasDigit(text)) return;
            var m = NumberRx.Match(text);
            if (!m.Success) return;
            string num = m.Groups["num"].Value;
            string post = m.Groups["post"].Value;
            // spacja przed jednostką ("520 MB/s") należy do końcówki, nie do liczby
            string trimmedNum = num.TrimEnd(' ', '\u00A0', '\u202F');
            if (trimmedNum.Length < num.Length)
            {
                post = num[trimmedNum.Length..] + post;
                num = trimmedNum;
            }
            string digits = num.Replace("\u00A0", "").Replace("\u202F", "").Replace(" ", "");
            int dec = 0;
            int sep = digits.LastIndexOfAny(new[] { ',', '.' });
            if (sep >= 0) dec = digits.Length - sep - 1;
            if (!double.TryParse(digits.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double target) || target <= 0) return;
            bool grouped = num.Length != digits.Length;
            char decSep = sep >= 0 ? digits[sep] : '.';
            var run = new CountRun(tb, m.Groups["pre"].Value, post, target, dec, grouped, decSep, text);
            tb.SetValue(RunProperty, run);
            run.Start();
        }

        private static bool HasDigit(string s)
        {
            foreach (char c in s) if (c is >= '0' and <= '9') return true;
            return false;
        }

        /// <summary>Odliczanie liczby w tekście przez ~0,6 s (ze zwolnieniem na końcu), potem dokładny tekst z wiązania.</summary>
        private sealed class CountRun
        {
            private readonly TextBlock _tb;
            private readonly string _pre, _post, _final;
            private readonly double _target;
            private readonly int _dec;
            private readonly bool _grouped;
            private readonly char _decSep;
            private DateTime _start;
            private bool _running;
            private const double Ms = 650;

            public CountRun(TextBlock tb, string pre, string post, double target, int dec, bool grouped, char decSep, string final)
            {
                _tb = tb; _pre = pre; _post = post; _target = target; _dec = dec; _grouped = grouped; _decSep = decSep; _final = final;
            }

            public void Start()
            {
                _start = DateTime.UtcNow;
                _running = true;
                CompositionTarget.Rendering += OnFrame;
            }

            public void Stop()
            {
                if (!_running) return;
                _running = false;
                CompositionTarget.Rendering -= OnFrame;
            }

            private void OnFrame(object? sender, EventArgs e)
            {
                double t = (DateTime.UtcNow - _start).TotalMilliseconds / Ms;
                if (t >= 1 || !_tb.IsVisible)
                {
                    Stop();
                    _tb.SetCurrentValue(TextBlock.TextProperty, _final);
                    return;
                }
                double k = 1 - Math.Pow(1 - t, 3);
                double v = _target * k;
                var nfi = (NumberFormatInfo)Loc.Culture.NumberFormat.Clone();
                nfi.NumberDecimalSeparator = _decSep.ToString();
                string s = v.ToString((_grouped ? "N" : "F") + _dec.ToString(CultureInfo.InvariantCulture), nfi);
                // SetCurrentValue nie zrywa wiązania - następna wartość z modelu i tak nadpisze tekst
                _tb.SetCurrentValue(TextBlock.TextProperty, _pre + s + _post);
            }
        }
    }
}
