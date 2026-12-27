using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tests.Hardware
{
    /// <summary>
    /// Test monitora: pełnoekranowe wzory na wybranym ekranie - jednolite kolory (martwe i zablokowane
    /// piksele, równomierność podświetlenia), gradienty (pasy), czerń i biel w małych krokach, ostrość
    /// i ruch (smużenie) z pomiarem płynności animacji.
    /// </summary>
    public sealed class MonitorTestVM : ObservableObject
    {
        private readonly TestsVM _owner;

        public MonitorTestVM(TestsVM owner)
        {
            _owner = owner;
            StartCommand = new RelayCommand(Start, () => Screens.Count > 0);
            Fps = new TileVM("mon.fps", "IcoTrend");
            Seen = new TileVM("mon.seen", "IcoCheck");
            Res = new TileVM("mon.res", "IcoLayers");
            Tiles = new[] { Res, Fps, Seen };
            Relocalize();
        }

        public RelayCommand StartCommand { get; }
        public ObservableCollection<ChoiceVM> Screens { get; } = new();
        public bool ManyScreens => Screens.Count > 1;
        public TileVM Res { get; }
        public TileVM Fps { get; }
        public TileVM Seen { get; }
        public IReadOnlyList<TileVM> Tiles { get; }

        private bool _hasResult;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }

        public void RefreshScreens()
        {
            var specs = _owner.Specs()?.Displays;
            string? selected = Screens.FirstOrDefault(s => s.IsSelected)?.Id;
            Screens.Clear();
            int i = 1;
            foreach (var sc in System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary))
            {
                var b = sc.Bounds;
                // nazwa monitora ze specyfikacji (EDID), dopasowana po rozdzielczości i "główny"
                var spec = specs?.FirstOrDefault(d => d.Width == b.Width && d.Height == b.Height && d.Primary == sc.Primary)
                           ?? specs?.FirstOrDefault(d => d.Width == b.Width && d.Height == b.Height);
                string title = spec is { Name.Length: > 0 } ? spec.Name : Loc.F("MtScreen", i);
                var sub = new List<string> { $"{b.Width} × {b.Height}" };
                if (spec is { Hz: > 0 }) sub.Add(spec.Hz + " Hz");
                if (sc.Primary) sub.Add(Loc.T("MtPrimary"));
                Screens.Add(new ChoiceVM(sc.DeviceName, title, string.Join(" · ", sub), OnPick)
                {
                    Index = i,
                    Tag = (sc, spec?.Hz ?? 0),
                    Icon = "IcoMonitor",
                });
                i++;
            }
            var pick = Screens.FirstOrDefault(s => s.Id == selected) ?? Screens.FirstOrDefault();
            pick?.Select(true);
            Raise(nameof(ManyScreens));
            StartCommand.Refresh();
        }

        private void OnPick(ChoiceVM c)
        {
            foreach (var s in Screens) if (!ReferenceEquals(s, c)) s.Select(false);
        }

        private void Start()
        {
            var pick = Screens.FirstOrDefault(s => s.IsSelected) ?? Screens.FirstOrDefault();
            if (pick?.Tag is not (System.Windows.Forms.Screen screen, int hz)) return;
            var win = new MonitorTestWindow(screen);
            win.Closed += (_, _) =>
            {
                HasResult = true;
                Res.Value = $"{screen.Bounds.Width} × {screen.Bounds.Height}";
                Res.Sub = hz > 0 ? Loc.F("MtResSub", hz) : "";
                if (win.MeasuredFps > 0)
                {
                    Fps.Value = win.MeasuredFps.ToString("0", Loc.Culture) + " " + Loc.T("MtFpsUnit");
                    // WPF rysuje w rytmie odświeżania; mniej niż ekran = gubione klatki albo ograniczenie systemu
                    Fps.State = hz > 0 && win.MeasuredFps < hz * 0.9 ? "warn" : "ok";
                    Fps.Sub = hz > 0 ? Loc.F("MtFpsSub", hz) : Loc.T("MtFpsSubNoHz");
                }
                else
                {
                    Fps.Value = "—";
                    Fps.Sub = Loc.T("MtFpsNotRun");
                    Fps.State = "";
                }
                Seen.Value = $"{win.SeenCount} / {MonitorTestWindow.PatternCount}";
                Seen.Sub = win.SeenCount >= MonitorTestWindow.PatternCount ? Loc.T("MtSeenAll") : Loc.T("MtSeenSome");
                _owner.AddEvent(Loc.T("EvMonitorTest"));
            };
            win.Show();
        }

        public void Relocalize()
        {
            Res.Title = Loc.T("MtTileRes");
            Fps.Title = Loc.T("MtTileFps");
            Seen.Title = Loc.T("MtTileSeen");
        }
    }

    /// <summary>Okno testu: pełny ekran na wybranym monitorze, ← → / klik zmienia wzór, Esc kończy.</summary>
    internal sealed class MonitorTestWindow : Window
    {
        public const int PatternCount = 10;
        private readonly Grid _host = new();
        private readonly Border _info;
        private readonly TextBlock _infoTitle = new() { FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        private readonly TextBlock _infoText = new() { FontSize = 14, Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD4)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        private readonly System.Windows.Threading.DispatcherTimer _hide;
        private readonly HashSet<int> _seen = new();
        private int _index;

        // ruch: pomiar klatek
        private Canvas? _motion;
        private readonly List<Rectangle> _movers = new();
        private TextBlock? _fpsText;
        private TimeSpan _lastRender;
        private readonly Stopwatch _fpsWatch = new();
        private int _frames;
        private readonly List<double> _fpsSamples = new();
        private int _fpsTicks;

        public double MeasuredFps => _fpsSamples.Count == 0 ? 0 : _fpsSamples.OrderBy(x => x).ElementAt(_fpsSamples.Count / 2);
        public int SeenCount => _seen.Count;

        public MonitorTestWindow(System.Windows.Forms.Screen screen)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
            Background = Brushes.Black;
            Title = "Watted";
            WindowStartupLocation = WindowStartupLocation.Manual;
            // najpierw małe okno na wybranym ekranie (w pikselach ekranu głównego), potem maksymalizacja na tym ekranie
            var dpi = VisualTreeHelper.GetDpi(Application.Current.MainWindow ?? new Window());
            Left = (screen.Bounds.Left + 50) / dpi.DpiScaleX;
            Top = (screen.Bounds.Top + 50) / dpi.DpiScaleY;
            Width = 400;
            Height = 300;
            Cursor = Cursors.None;

            var stack = new StackPanel();
            stack.Children.Add(_infoTitle);
            stack.Children.Add(_infoText);
            stack.Children.Add(new TextBlock
            {
                Text = Loc.T("MtKeys"),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0xA0, 0xAC)),
                Margin = new Thickness(0, 10, 0, 0),
            });
            _info = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x14, 0x16, 0x1C)),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(22, 16, 22, 16),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 48),
                MaxWidth = 620,
                Child = stack,
                IsHitTestVisible = false,
            };
            var root = new Grid();
            root.Children.Add(_host);
            root.Children.Add(_info);
            Content = root;

            _hide = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _hide.Tick += (_, _) => { _hide.Stop(); FadeInfo(false); };

            Loaded += (_, _) =>
            {
                WindowState = WindowState.Maximized;
                Activate();
                Focus();
                ShowPattern(0);
            };
            PreviewKeyDown += OnKey;
            MouseLeftButtonUp += (_, _) => ShowPattern(_index + 1);
            MouseRightButtonUp += (_, _) => ShowPattern(_index - 1);
            MouseMove += (_, _) => { if (_info.Opacity < 0.5) ShowInfo(); };
            Closed += (_, _) => StopMotion();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: Close(); break;
                case Key.Right or Key.Space or Key.Enter or Key.PageDown or Key.Down: ShowPattern(_index + 1); break;
                case Key.Left or Key.Back or Key.PageUp or Key.Up: ShowPattern(_index - 1); break;
                case Key.H or Key.I: ShowInfo(); break;
                default: return;
            }
            e.Handled = true;
        }

        private void ShowInfo()
        {
            FadeInfo(true);
            _hide.Stop();
            _hide.Start();
        }

        private void FadeInfo(bool show) =>
            _info.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 120 : 400)));

        private void ShowPattern(int i)
        {
            if (i >= PatternCount) { Close(); return; }
            _index = Math.Clamp(i, 0, PatternCount - 1);
            _seen.Add(_index);
            StopMotion();
            _host.Children.Clear();
            var (titleKey, hintKey, element) = Build(_index);
            _host.Children.Add(element);
            _infoTitle.Text = $"{_index + 1}/{PatternCount} · {Loc.T(titleKey)}";
            _infoText.Text = Loc.T(hintKey);
            ShowInfo();
        }

        private static Brush Solid(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        private (string, string, UIElement) Build(int i) => i switch
        {
            0 => ("MtBlack", "MtBlackHint", new Border { Background = Brushes.Black }),
            1 => ("MtWhite", "MtWhiteHint", new Border { Background = Brushes.White }),
            2 => ("MtRed", "MtColorHint", new Border { Background = Solid(255, 0, 0) }),
            3 => ("MtGreen", "MtColorHint", new Border { Background = Solid(0, 255, 0) }),
            4 => ("MtBlue", "MtColorHint", new Border { Background = Solid(0, 0, 255) }),
            5 => ("MtGray", "MtGrayHint", new Border { Background = Solid(128, 128, 128) }),
            6 => ("MtGradient", "MtGradientHint", Gradients()),
            7 => ("MtSteps", "MtStepsHint", Steps()),
            8 => ("MtSharp", "MtSharpHint", Sharpness()),
            _ => ("MtMotion", "MtMotionHint", Motion()),
        };

        private static UIElement Gradients()
        {
            var g = new UniformGrid { Rows = 4 };
            foreach (var c in new[] { Colors.White, Color.FromRgb(255, 0, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 0, 255) })
                g.Children.Add(new Border { Background = new LinearGradientBrush(Colors.Black, c, 0) });
            return g;
        }

        /// <summary>Czerń 0-20 i biel 235-255 w krokach co 1 - dobrze ustawiony ekran pokazuje prawie wszystkie pola.</summary>
        private static UIElement Steps()
        {
            var root = new Grid { Background = Brushes.Black };
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition());
            var dark = new UniformGrid { Columns = 21, Margin = new Thickness(40, 60, 40, 30) };
            for (int v = 0; v <= 20; v++) dark.Children.Add(Step((byte)v, Brushes.Gray));
            var light = new UniformGrid { Columns = 21, Margin = new Thickness(40, 30, 40, 60) };
            for (int v = 235; v <= 255; v++) light.Children.Add(Step((byte)v, Brushes.DimGray));
            var lightBg = new Border { Background = Brushes.White, Child = light };
            Grid.SetRow(lightBg, 1);
            root.Children.Add(dark);
            root.Children.Add(lightBg);
            return root;
        }

        private static UIElement Step(byte v, Brush label)
        {
            var sp = new DockPanel { Margin = new Thickness(2) };
            var t = new TextBlock { Text = v.ToString(), Foreground = label, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(t, Dock.Bottom);
            sp.Children.Add(t);
            sp.Children.Add(new Border { Background = Solid(v, v, v) });
            return sp;
        }

        private static UIElement Sharpness()
        {
            // szachownica 1 px (bez wygładzania) i tekst w kilku rozmiarach
            var checker = new DrawingBrush
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 2, 2),
                ViewportUnits = BrushMappingMode.Absolute,
                Drawing = new GeometryDrawing(Brushes.Black, null,
                    new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 0, 1, 1)), new RectangleGeometry(new Rect(1, 1, 1, 1)) } }),
            };
            var root = new Grid { Background = Brushes.White };
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new Border { Background = checker, Margin = new Thickness(40) };
            RenderOptions.SetEdgeMode(left, EdgeMode.Aliased);
            left.SnapsToDevicePixels = true;
            root.Children.Add(left);
            var text = new StackPanel { Margin = new Thickness(40), VerticalAlignment = VerticalAlignment.Center };
            foreach (var size in new[] { 8.0, 9, 10, 11, 12, 14, 16, 20, 28, 40 })
                text.Children.Add(new TextBlock
                {
                    Text = $"{size:0} px · Zażółć gęślą jaźń · The quick brown fox 0123456789",
                    FontSize = size,
                    Foreground = Brushes.Black,
                    Margin = new Thickness(0, 2, 0, 2),
                    TextWrapping = TextWrapping.NoWrap,
                });
            Grid.SetColumn(text, 1);
            root.Children.Add(text);
            return root;
        }

        private UIElement Motion()
        {
            _motion = new Canvas { Background = Solid(0x60, 0x60, 0x60), ClipToBounds = true };
            _movers.Clear();
            var colors = new[] { Colors.White, Color.FromRgb(0x10, 0x10, 0x10), Color.FromRgb(0x3B, 0x82, 0xF6) };
            for (int k = 0; k < 3; k++)
            {
                var r = new Rectangle { Width = 120, Height = 120, Fill = new SolidColorBrush(colors[k]) };
                _movers.Add(r);
                _motion.Children.Add(r);
            }
            _fpsText = new TextBlock { FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(40, 30, 0, 0) };
            _motion.Children.Add(_fpsText);
            _lastRender = TimeSpan.Zero;
            _frames = 0;
            _fpsTicks = 0;
            _fpsWatch.Restart();
            CompositionTarget.Rendering += OnRender;
            return _motion;
        }

        private double _x;

        private void OnRender(object? sender, EventArgs e)
        {
            if (_motion == null || e is not RenderingEventArgs re) return;
            if (re.RenderingTime == _lastRender) return;   // ta sama klatka zgłoszona drugi raz
            _lastRender = re.RenderingTime;
            _frames++;
            double w = _motion.ActualWidth, h = _motion.ActualHeight;
            if (w <= 0) return;
            // stała prędkość w pikselach na klatkę (jak w testach smużenia): 8, 16 i 24 px
            _x += 8;
            for (int k = 0; k < _movers.Count; k++)
            {
                double speed = (k + 1);
                double x = (_x * speed) % (w + 120) - 120;
                Canvas.SetLeft(_movers[k], x);
                Canvas.SetTop(_movers[k], h * (0.25 + k * 0.22) - 60);
            }
            if (_fpsWatch.ElapsedMilliseconds >= 1000)
            {
                double fps = _frames * 1000.0 / _fpsWatch.ElapsedMilliseconds;
                _frames = 0;
                _fpsWatch.Restart();
                if (++_fpsTicks > 1) _fpsSamples.Add(fps);   // pierwsza sekunda bywa zaniżona (budowanie wzoru)
                if (_fpsText != null) _fpsText.Text = Loc.F("MtFpsLive", fps.ToString("0", Loc.Culture));
            }
        }

        private void StopMotion()
        {
            CompositionTarget.Rendering -= OnRender;
            _motion = null;
        }
    }
}
