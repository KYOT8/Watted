using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Ekran powitalny w osobnym wątku okien - animacje płyną także wtedy, gdy główny wątek buduje okno
    /// i uruchamia czujniki. Sterowanie: <see cref="Show"/>, <see cref="Status"/>, <see cref="Close"/>.
    /// Używa tylko elementów bez stylów z App.xaml (żeby nie sięgać do zasobów głównego wątku).
    /// </summary>
    public sealed class Splash
    {
        private Dispatcher? _disp;
        private SplashWindow? _win;
        private readonly DateTime _shownAt = DateTime.UtcNow;

        /// <summary>Najkrócej tyle widać ekran (szybki start nie miga).</summary>
        private static readonly TimeSpan MinVisible = TimeSpan.FromMilliseconds(1100);

        public static Splash? Show(AppStyle style, Color accent, string version)
        {
            var s = new Splash();
            using var ready = new ManualResetEventSlim(false);
            var t = new Thread(() =>
            {
                // dyspozytor od razu (główny wątek nie czeka na budowę okna), okno zaraz potem
                s._disp = Dispatcher.CurrentDispatcher;
                try { ready.Set(); } catch { }
                try
                {
                    s._win = new SplashWindow(style, accent, version);
                    s._win.Show();
                }
                catch (Exception ex)
                {
                    Log.Write("Splash", ex);
                    return; // bez okna - polecenia w kolejce nic nie zrobią
                }
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "Watted splash",
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return ready.Wait(2000) ? s : null;
        }

        public void Status(string text)
        {
            try { _disp?.BeginInvoke(new Action(() => _win?.SetStatus(text))); } catch { }
        }

        /// <summary>Znika płynnie (nie wcześniej niż po minimalnym czasie).</summary>
        public void Close()
        {
            var d = _disp;
            if (d == null) return;
            var wait = MinVisible - (DateTime.UtcNow - _shownAt);
            try
            {
                d.BeginInvoke(new Action(() =>
                {
                    void Go() => _win?.FadeOut(() => d.BeginInvokeShutdown(DispatcherPriority.Background));
                    if (wait <= TimeSpan.Zero) { Go(); return; }
                    var t = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = wait };
                    t.Tick += (_, _) => { t.Stop(); Go(); };
                    t.Start();
                }));
            }
            catch { }
        }
    }

    internal sealed class SplashWindow : Window
    {
        private readonly TextBlock _status;
        private readonly Grid _card;
        private bool _closing;

        public SplashWindow(AppStyle style, Color accent, string version)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 460;
            Height = 330;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Title = "Watted";
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

            static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
            bool dark = !style.Light;
            Color bg = C(style.Card), text = C(style.Text), muted = C(style.Muted), border = C(style.Border);
            var ui = new FontFamily("Segoe UI Variable Display, Segoe UI");

            _card = new Grid { ClipToBounds = true };
            var frame = new Border
            {
                Margin = new Thickness(26),
                CornerRadius = new CornerRadius(22),
                BorderThickness = new Thickness(1),
                BorderBrush = Frozen(new SolidColorBrush(border)),
                Background = Frozen(new SolidColorBrush(bg)),
                Child = _card,
                Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 6, Direction = 270, Opacity = dark ? 0.55 : 0.22, Color = Colors.Black },
            };
            // zaokrąglone przycięcie treści
            frame.SizeChanged += (_, _) =>
                _card.Clip = new RectangleGeometry(new Rect(0, 0, Math.Max(0, frame.ActualWidth - 2), Math.Max(0, frame.ActualHeight - 2)), 21, 21);

            // --- logo, nazwa, opis
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -6, 0, 0) };
            var logo = new Image { Width = 76, Height = 76, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.8, 0.8), Opacity = 0 };
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri("pack://application:,,,/Assets/icon.png");
                bmp.DecodePixelWidth = 152;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                logo.Source = bmp;
            }
            catch (Exception ex) { Log.Write("Splash logo", ex); }
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            stack.Children.Add(logo);

            var name = new TextBlock
            {
                Text = "Watted", FontFamily = ui, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Frozen(new SolidColorBrush(text)),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0), Opacity = 0,
            };
            stack.Children.Add(name);
            var tag = new TextBlock
            {
                Text = Loc.T("SplashTagline"), FontFamily = ui, FontSize = 13, Foreground = Frozen(new SolidColorBrush(muted)),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0), Opacity = 0,
            };
            stack.Children.Add(tag);
            _card.Children.Add(stack);

            // --- pasek postępu (płynący odcinek) i stan
            var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(40, 0, 40, 26) };
            var track = new Grid { Height = 3, ClipToBounds = true };
            track.Children.Add(new Border { CornerRadius = new CornerRadius(1.5), Background = Frozen(new SolidColorBrush(dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0, 0, 0))) });
            var run = new Border
            {
                Width = 110, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1.5),
                Background = Frozen(new SolidColorBrush(accent)),
                RenderTransform = new TranslateTransform(-110, 0),
            };
            track.Children.Add(run);
            bottom.Children.Add(track);
            track.SizeChanged += (_, _) =>
            {
                var slide = new DoubleAnimation(-110, track.ActualWidth, TimeSpan.FromMilliseconds(1300))
                {
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                };
                ((TranslateTransform)run.RenderTransform).BeginAnimation(TranslateTransform.XProperty, slide);
            };
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var ver = new TextBlock { Text = version, FontFamily = ui, FontSize = 11.5, Foreground = Frozen(new SolidColorBrush(muted)), Opacity = 0.7 };
            DockPanel.SetDock(ver, Dock.Right);
            row.Children.Add(ver);
            _status = new TextBlock { Text = Loc.T("SplashStarting"), FontFamily = ui, FontSize = 12, Foreground = Frozen(new SolidColorBrush(muted)), TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(_status);
            bottom.Children.Add(row);
            _card.Children.Add(bottom);

            Content = frame;

            // --- wejście: karta, potem logo i napisy po kolei
            Opacity = 0;
            frame.RenderTransformOrigin = new Point(0.5, 0.5);
            frame.RenderTransform = new ScaleTransform(0.96, 0.96);
            Loaded += (_, _) =>
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                var s = (ScaleTransform)frame.RenderTransform;
                var pop = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease };
                s.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                s.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

                var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
                var ls = (ScaleTransform)logo.RenderTransform;
                var logoPop = new DoubleAnimation(0.8, 1, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = back };
                ls.BeginAnimation(ScaleTransform.ScaleXProperty, logoPop);
                ls.BeginAnimation(ScaleTransform.ScaleYProperty, logoPop);
                logo.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(80) });
                Rise(name, 180);
                Rise(tag, 260);
            };
        }

        private static void Rise(FrameworkElement el, int delayMs)
        {
            var tt = new TranslateTransform(0, 8);
            el.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(360)) { BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = ease });
        }

        public void SetStatus(string text)
        {
            if (_closing || _status.Text == text) return;
            // krótkie przenikanie przy zmianie napisu
            var out_ = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(90));
            out_.Completed += (_, _) =>
            {
                _status.Text = text;
                _status.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            };
            _status.BeginAnimation(OpacityProperty, out_);
        }

        public void FadeOut(Action done)
        {
            if (_closing) return;
            _closing = true;
            var a = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            a.Completed += (_, _) =>
            {
                try { Close(); } catch { }
                done();
            };
            BeginAnimation(OpacityProperty, a);
            if (Content is FrameworkElement f && f.RenderTransform is ScaleTransform s)
            {
                var shrink = new DoubleAnimation(1, 0.97, TimeSpan.FromMilliseconds(260));
                s.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
                s.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
            }
        }

        private static T Frozen<T>(T f) where T : Freezable
        {
            f.Freeze();
            return f;
        }
    }
}
