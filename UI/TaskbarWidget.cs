using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Widżet z wartościami na pasku zadań, obok zegara. Jest to małe okno bez ramki, zawsze na
    /// wierzchu, ustawiane nad paskiem zadań (Windows 11 nie ma oficjalnego API do wstawiania
    /// własnych elementów w pasek). Pozycja jest pilnowana co sekundę.
    /// </summary>
    public sealed class TaskbarWidget : Window
    {
        private readonly AppSettings _s;
        private readonly Border _root;
        private readonly StackPanel _rows;
        private readonly DispatcherTimer _timer;
        private IntPtr _hwnd;
        private Snapshot? _last;

        private bool _dragging;
        private (int X, int Y) _dragStart;
        private int _dragStartOffset;
        private bool _hiddenBySystem;
        private IntPtr _hook;
        private IntPtr _owner;
        private TaskbarNative.WinEventDelegate? _hookProc; // referencja, żeby GC nie zebrał delegata
        private readonly DispatcherTimer _raiseSoon;

        public event Action? OpenRequested;
        public event Action? SettingsRequested;
        public event Action? HideRequested;
        public event Action? ExitRequested;
        public event Action<int>? OffsetChanged;

        /// <summary>Tryb przesuwania myszą (z ustawień).</summary>
        public bool Unlocked { get; set; }

        public TaskbarWidget(AppSettings settings)
        {
            _s = settings;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Focusable = false;
            Title = "Watted widget";

            _rows = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            _root = new Border
            {
                Child = _rows,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 2, 8, 2),
                // prawie przezroczyste tło - inaczej puste miejsca nie łapałyby kliknięć
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            };
            Content = _root;

            // drugie przywrócenie chwilę po zmianie okna - pasek zadań potrafi wyjść na wierzch z opóźnieniem
            _raiseSoon = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
            _raiseSoon.Tick += (_, _) => { _raiseSoon.Stop(); Reposition(); };

            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                TaskbarNative.MakeToolWindow(_hwnd);
                _owner = TaskbarNative.AttachToTaskbar(_hwnd);

                // Po kliknięciu paska / klawisza Windows pasek zadań wychodzi na wierzch i przykrywa widżet.
                // Reagujemy od razu na zmianę aktywnego okna, zamiast czekać na zegar.
                _hookProc = (_, _, _, _, _, _, _) =>
                {
                    Reposition();
                    _raiseSoon.Stop();
                    _raiseSoon.Start();
                };
                _hook = TaskbarNative.HookForeground(_hookProc);
            };
            SizeChanged += (_, _) => Reposition();

            MouseLeftButtonDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseLeftButtonUp += OnMouseUp;
            MouseRightButtonUp += (_, _) => ShowMenu();

            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, _) => Reposition();
            _timer.Start();


            ThemeManager.SystemColorsChanged += Rebuild;
            Loc.Changed += Rebuild;
            Closed += (_, _) =>
            {
                _timer.Stop();
                _raiseSoon.Stop();
                TaskbarNative.Unhook(_hook);
                _hook = IntPtr.Zero;
                ThemeManager.SystemColorsChanged -= Rebuild;
                Loc.Changed -= Rebuild;
            };
        }

        // ================================================================== treść

        public void Update(Snapshot snap)
        {
            _last = snap;
            Rebuild();
        }

        /// <summary>Przebudowuje treść według bieżących ustawień (wywoływać też po zmianie opcji).</summary>
        public void Rebuild()
        {
            try
            {
                ApplyBackground();
                _rows.Children.Clear();
                if (_last == null) return;

                var items = BuildItems(_last);
                if (items.Count == 0)
                {
                    _rows.Children.Add(MakeLine(new List<Item> { new("", "Watted", BaseColor()) }));
                    return;
                }

                if (_s.WidgetLayout == "stack" && items.Count > 1)
                {
                    int half = (items.Count + 1) / 2;
                    _rows.Children.Add(MakeLine(items.Take(half).ToList()));
                    _rows.Children.Add(MakeLine(items.Skip(half).ToList()));
                }
                else
                {
                    _rows.Children.Add(MakeLine(items));
                }
            }
            catch (Exception ex) { Log.Write("Widget rebuild", ex); }
        }

        /// <summary>Kind: "w" (waty), "temp", "pct", "bat" - decyduje o stałej szerokości miejsca na liczbę.</summary>
        private sealed record Item(string Label, string Value, Color Color, string Kind = "", bool Icon = false);

        private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

        /// <summary>Ikona urządzenia (Segoe MDL2 / Fluent Icons).</summary>
        public static string DeviceGlyph(string kind) => kind switch
        {
            "mouse" => "\uE962",
            "keyboard" => "\uE765",
            "headset" => "\uE7F6",
            "gamepad" => "\uE7FC",
            _ => "\uE702",
        };

        private const string Missing = "–";

        private List<Item> BuildItems(Snapshot snap)
        {
            var list = new List<Item>();
            var comps = snap.Components;
            var cpu = comps.Where(c => c.Kind == ComponentKind.Cpu).ToList();
            var dgpu = comps.Where(c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu).ToList();
            var gpus = dgpu.Count > 0 ? dgpu : comps.Where(c => c.Kind == ComponentKind.Gpu).ToList();
            var cu = Loc.Culture;

            double? cpuLoad = MaxOf(cpu, x => x.LoadPercent);
            double? gpuLoad = MaxOf(gpus, x => x.LoadPercent);

            // Pozycja jest w widżecie zawsze, gdy dany podzespół istnieje - brak wartości to "–",
            // dzięki temu szerokość (a więc i położenie) widżetu się nie zmienia.
            foreach (var key in _s.WidgetOrder)
            {
                if (!_s.WidgetItems.Contains(key)) continue;
                switch (key)
                {
                    case "total":
                        list.Add(new(Label("total"), snap.TotalWatts is { } t ? W(t) : Missing,
                                     ColorFor(Max(cpuLoad, gpuLoad), LoadLevel), "w"));
                        break;
                    case "cpu":
                        if (cpu.Count > 0)
                            list.Add(new(Label("cpu"), SumOf(cpu) is { } cw ? W(cw) : Missing, ColorFor(cpuLoad, LoadLevel), "w"));
                        break;
                    case "gpu":
                        if (gpus.Count > 0)
                            list.Add(new(Label("gpu"), SumOf(gpus) is { } gw ? W(gw) : Missing, ColorFor(gpuLoad, LoadLevel), "w"));
                        break;
                    case "cpuTemp":
                        if (cpu.Count > 0)
                        {
                            var ct = MaxOf(cpu, x => x.TemperatureC);
                            list.Add(new(Label("cpu"), ct is { } a ? a.ToString("0", cu) + "°C" : Missing, ColorFor(ct, TempLevel), "temp"));
                        }
                        break;
                    case "gpuTemp":
                        if (gpus.Count > 0)
                        {
                            var gt = MaxOf(gpus, x => x.TemperatureC);
                            list.Add(new(Label("gpu"), gt is { } a ? a.ToString("0", cu) + "°C" : Missing, ColorFor(gt, TempLevel), "temp"));
                        }
                        break;
                    case "cpuLoad":
                        if (cpu.Count > 0)
                            list.Add(new(Label("cpu"), cpuLoad is { } a ? a.ToString("0", cu) + "%" : Missing, ColorFor(cpuLoad, LoadLevel), "pct"));
                        break;
                    case "gpuLoad":
                        if (gpus.Count > 0)
                            list.Add(new(Label("gpu"), gpuLoad is { } a ? a.ToString("0", cu) + "%" : Missing, ColorFor(gpuLoad, LoadLevel), "pct"));
                        break;
                    case "devices":
                        foreach (var d in snap.Peripherals)
                            list.Add(new(DeviceGlyph(d.Kind), d.Percent.ToString("0", cu) + "%", ColorFor(d.Percent, BatteryLevel), "pct", Icon: true));
                        break;
                    case "battery":
                        if (snap.Battery != null)
                        {
                            var bp = snap.Battery.ChargePercent;
                            list.Add(new(Label("battery"),
                                         bp is { } a ? a.ToString("0", cu) + "%" + (snap.Battery.IsCharging ? " ⚡" : "") : Missing,
                                         ColorFor(bp, BatteryLevel), "bat"));
                        }
                        break;
                }
            }
            return list;
        }

        private string Label(string what) => _s.WidgetLabels switch
        {
            "none" => "",
            "short" => what switch { "total" => "⚡", "cpu" => "C", "gpu" => "G", "battery" => "B", _ => "" },
            _ => what switch
            {
                "total" => Loc.T("WLabTotal"),
                "cpu" => "CPU",
                "gpu" => "GPU",
                "battery" => Loc.T("WLabBattery"),
                _ => "",
            },
        };

        private static string W(double v) => Fmt.WattsUnit(v);

        /// <summary>
        /// Najszersze możliwe teksty dla każdego rodzaju wartości. Miejsce na liczbę ma stałą szerokość,
        /// a liczba jest wyrównana do prawej - jednostka stoi w miejscu, a widżet się nie przesuwa.
        /// "8888 W" mieści zarówno "99,9 W", jak i "120 W" czy "1200 W".
        /// </summary>
        private static string SlotTemplate(string kind) => kind switch
        {
            "w" => "8888 W",
            "temp" => "188°C",
            "pct" => "100%",
            "bat" => "100% ⚡",
            _ => "",
        };

        private readonly Dictionary<string, double> _widthCache = new();

        private double SlotWidth(string kind)
        {
            string tpl = SlotTemplate(kind);
            if (tpl.Length == 0) return double.NaN;
            string key = $"{kind}|{_s.WidgetFontSize}|{_s.WidgetBold}";
            if (_widthCache.TryGetValue(key, out var w)) return w;

            double ppd = 1.0;
            try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var ft = new FormattedText(tpl, Loc.Culture, FlowDirection.LeftToRight,
                                       new Typeface(WidgetFont, FontStyles.Normal, _s.WidgetBold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                                       _s.WidgetFontSize, Brushes.White, ppd);
            w = Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 1;
            _widthCache[key] = w;
            return w;
        }

        private static readonly FontFamily WidgetFont = new("Segoe UI Variable Text, Segoe UI");

        private TextBlock Txt(string text, Brush brush, FontWeight weight)
        {
            var tb = new TextBlock
            {
                Text = text,
                Foreground = brush,
                FontFamily = WidgetFont,
                FontSize = _s.WidgetFontSize,
                FontWeight = weight,
                VerticalAlignment = VerticalAlignment.Center,
            };
            System.Windows.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Display);
            return tb;
        }

        private FrameworkElement MakeLine(List<Item> items)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var valueWeight = _s.WidgetBold ? FontWeights.SemiBold : FontWeights.Normal;
            string sep = _s.WidgetSeparator switch { "bar" => "  |  ", "space" => "    ", _ => "  ·  " };

            var sepBrush = new SolidColorBrush(BaseColor()) { Opacity = 0.45 };
            sepBrush.Freeze();
            var labelBrush = new SolidColorBrush(BaseColor()) { Opacity = 0.75 };
            labelBrush.Freeze();

            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (i > 0) row.Children.Add(Txt(sep, sepBrush, FontWeights.Normal));
                if (it.Icon)
                {
                    var icon = Txt(it.Label, labelBrush, FontWeights.Normal);
                    icon.FontFamily = IconFont;
                    icon.FontSize = _s.WidgetFontSize + 1;
                    icon.Margin = new Thickness(0, 1, 4, 0);
                    row.Children.Add(icon);
                }
                else if (it.Label.Length > 0)
                {
                    row.Children.Add(Txt(it.Label + " ", labelBrush, FontWeights.Normal));
                }

                var brush = new SolidColorBrush(it.Color);
                brush.Freeze();
                var value = Txt(it.Value, brush, valueWeight);
                double w = SlotWidth(it.Kind);
                if (!double.IsNaN(w))
                {
                    value.Width = w;
                    value.TextAlignment = TextAlignment.Right;
                }
                row.Children.Add(value);
            }
            return row;
        }

        // ================================================================== kolory

        private Color BaseColor() => _s.WidgetColor switch
        {
            "white" => Colors.White,
            "black" => Color.FromRgb(17, 24, 39),
            _ => ThemeManager.TaskbarIsLight() ? Color.FromRgb(17, 24, 39) : Colors.White,
        };

        private delegate int Level(double v);
        private static int LoadLevel(double v) => v < 40 ? 0 : v < 75 ? 1 : 2;
        private static int TempLevel(double v) => v < 70 ? 0 : v < 85 ? 1 : 2;
        private static int BatteryLevel(double v) => v > 50 ? 0 : v > 20 ? 1 : 2;

        private Color ColorFor(double? value, Level level)
        {
            switch (_s.WidgetColor)
            {
                case "accent":
                    return Color.FromRgb(0xFF, 0xB5, 0x47);
                case "level":
                    if (value == null) return BaseColor();
                    bool light = ThemeManager.TaskbarIsLight() && _s.WidgetBackground != "tile";
                    return level(value.Value) switch
                    {
                        0 => light ? Color.FromRgb(0x15, 0x80, 0x3D) : Color.FromRgb(0x4A, 0xDE, 0x80),
                        1 => light ? Color.FromRgb(0xB4, 0x53, 0x09) : Color.FromRgb(0xFB, 0xBF, 0x24),
                        _ => light ? Color.FromRgb(0xB9, 0x1C, 0x1C) : Color.FromRgb(0xF8, 0x71, 0x71),
                    };
                default:
                    return BaseColor();
            }
        }

        private void ApplyBackground()
        {
            if (_s.WidgetBackground == "tile")
            {
                bool lightText = BaseColor().R > 128;
                byte a = (byte)Math.Clamp(_s.WidgetOpacity * 255 / 100, 10, 255);
                _root.Background = new SolidColorBrush(lightText ? Color.FromArgb(a, 0x10, 0x12, 0x18) : Color.FromArgb(a, 0xF5, 0xF6, 0xF8));
                _root.Padding = new Thickness(10, 3, 10, 3);
            }
            else
            {
                _root.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                _root.Padding = new Thickness(6, 2, 6, 2);
            }
            _root.BorderBrush = Unlocked ? new SolidColorBrush(Color.FromRgb(0xFF, 0xB5, 0x47)) : null;
            _root.BorderThickness = Unlocked ? new Thickness(1) : new Thickness(0);
            Cursor = Unlocked ? Cursors.SizeAll : Cursors.Hand;
        }

        // ================================================================== położenie

        public void Reposition()
        {
            if (_hwnd == IntPtr.Zero) return;
            try
            {
                // Eksplorator uruchomiony ponownie = nowy pasek zadań; podpinamy się pod niego jeszcze raz
                var tray = TaskbarNative.TaskbarHandle();
                if (tray != IntPtr.Zero && tray != _owner) _owner = TaskbarNative.AttachToTaskbar(_hwnd);

                var tb = TaskbarNative.Get();
                bool hide = tb == null || !tb.Visible || (_s.WidgetHideFullscreen && TaskbarNative.IsFullscreenAppActive());
                if (hide)
                {
                    if (!_hiddenBySystem) { _hiddenBySystem = true; Visibility = Visibility.Hidden; }
                    return;
                }
                if (_hiddenBySystem) { _hiddenBySystem = false; Visibility = Visibility.Visible; }

                var me = TaskbarNative.WindowRect(_hwnd);
                int w = me.Width, h = me.Height;
                if (w <= 0 || h <= 0) return;

                double scale = TaskbarNative.DpiScale(_hwnd);
                int gap = (int)(8 * scale);
                int offset = (int)(_s.WidgetOffset * scale);
                var b = tb!.Bounds;
                int x, y;

                if (tb.Horizontal)
                {
                    y = b.Top + (b.Height - h) / 2;
                    if (_s.WidgetAnchor == "left")
                    {
                        x = b.Left + gap + offset;
                    }
                    else
                    {
                        int trayLeft = tb.Tray?.Left ?? (b.Right - (int)(300 * scale));
                        x = trayLeft - w - gap - offset;
                    }
                    x = Math.Clamp(x, b.Left, Math.Max(b.Left, b.Right - w));
                }
                else
                {
                    x = b.Left + (b.Width - w) / 2;
                    if (_s.WidgetAnchor == "left")
                    {
                        y = b.Top + gap + offset;
                    }
                    else
                    {
                        int trayTop = tb.Tray?.Top ?? (b.Bottom - (int)(300 * scale));
                        y = trayTop - h - gap - offset;
                    }
                    y = Math.Clamp(y, b.Top, Math.Max(b.Top, b.Bottom - h));
                }

                // co sekundę ponownie "na wierzch" - pasek zadań po kliknięciu przykrywa inne okna
                TaskbarNative.PlaceTopmost(_hwnd, x, y);
            }
            catch (Exception ex) { Log.Write("Widget position", ex); }
        }

        // ================================================================== mysz

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!Unlocked)
            {
                OpenRequested?.Invoke();
                return;
            }
            _dragging = true;
            _dragStart = TaskbarNative.CursorPos();
            _dragStartOffset = _s.WidgetOffset;
            CaptureMouse();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var p = TaskbarNative.CursorPos();
            double scale = TaskbarNative.DpiScale(_hwnd);
            var tb = TaskbarNative.Get();
            bool horizontal = tb?.Horizontal ?? true;
            int delta = (int)((horizontal ? p.X - _dragStart.X : p.Y - _dragStart.Y) / scale);
            // przy zegarze przesunięcie rośnie w lewo/w górę, przy lewej krawędzi - w prawo/w dół
            _s.WidgetOffset = _s.WidgetAnchor == "left" ? _dragStartOffset + delta : _dragStartOffset - delta;
            Reposition();
        }

        private void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            OffsetChanged?.Invoke(_s.WidgetOffset);
        }

        private void ShowMenu()
        {
            var menu = new ContextMenu();
            var open = new MenuItem { Header = Loc.T("WMenuOpen") };
            open.Click += (_, _) => OpenRequested?.Invoke();
            var settings = new MenuItem { Header = Loc.T("WMenuSettings") };
            settings.Click += (_, _) => SettingsRequested?.Invoke();
            var hide = new MenuItem { Header = Loc.T("WMenuHide") };
            hide.Click += (_, _) => HideRequested?.Invoke();
            menu.Items.Add(open);
            menu.Items.Add(settings);
            var exit = new MenuItem { Header = Loc.T("TrayExit") };
            exit.Click += (_, _) => ExitRequested?.Invoke();
            menu.Items.Add(new Separator());
            menu.Items.Add(hide);
            menu.Items.Add(exit);
            menu.PlacementTarget = this;
            menu.IsOpen = true;
        }

        // ================================================================== pomocnicze

        private static double? SumOf(List<ComponentReading> list)
        {
            double sum = 0; bool any = false;
            foreach (var x in list) if (x.Watts is { } w) { sum += w; any = true; }
            return any ? sum : null;
        }

        private static double? MaxOf(List<ComponentReading> list, Func<ComponentReading, double?> f)
        {
            double? max = null;
            foreach (var x in list) if (f(x) is { } v && (max == null || v > max)) max = v;
            return max;
        }

        private static double? Max(double? a, double? b) => a == null ? b : b == null ? a : Math.Max(a.Value, b.Value);
    }
}
