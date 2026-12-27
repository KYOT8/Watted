using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Widżet na pasku zadań - ten sam kod rysuje go na pasku i w podglądzie. Liczby mają stałą szerokość, więc nic nie skacze
    /// przy zmianie wartości.
    /// </summary>
    public sealed class WidgetRenderer
    {
        private readonly AppSettings _s;
        private readonly Func<double> _ppd;

        public WidgetRenderer(AppSettings settings, Func<double> pixelsPerDip) => (_s, _ppd) = (settings, pixelsPerDip);

        /// <summary>Widżet z tłem i odstępami. Zanim przyjdą odczyty (albo gdy nic nie wybrano) - sama nazwa programu.</summary>
        public Border Build(Snapshot? snap)
        {
            var items = BuildItems(snap ?? Snapshot.Empty, snap == null ? Array.Empty<string>() : _s.WidgetOrder.Where(_s.WidgetItems.Contains));
            if (items.Count == 0) items.Add(new("", "Watted", BaseColor()));
            FrameworkElement content;
            if (_s.WidgetLayout == "stack" && items.Count > 1)
            {
                int half = (items.Count + 1) / 2;
                var second = MakeLine(items.Skip(half).ToList());
                second.Margin = new Thickness(0, 1, 0, 0);
                content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { MakeLine(items.Take(half).ToList()), second } };
            }
            else content = MakeLine(items);

            if (_s.WidgetBackground != "tile") return new Border { Child = content, Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Center };
            byte a = (byte)Math.Clamp(_s.WidgetOpacity * 255 / 100, 10, 255);
            bool lightText = BaseColor().R > 128;
            return new Border
            {
                Child = content, Padding = new Thickness(11, 3, 11, 3), CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(lightText ? Color.FromArgb(a, 0x14, 0x14, 0x16) : Color.FromArgb(a, 0xF5, 0xF6, 0xF8)),
                BorderBrush = new SolidColorBrush(lightText ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0)), BorderThickness = new Thickness(1),
            };
        }

        /// <summary>Kind: "w" (waty), "temp", "pct", "bat" - decyduje o stałej szerokości miejsca na liczbę.</summary>
        private sealed record Item(string Label, string Value, Color Color, string Kind = "", bool Icon = false, bool Charging = false);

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

        private List<Item> BuildItems(Snapshot snap, IEnumerable<string> keys)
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
            foreach (var key in keys)
            {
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
                                         bp is { } a ? a.ToString("0", cu) + "%" : Missing,
                                         ColorFor(bp, BatteryLevel), "bat", Charging: snap.Battery.IsCharging));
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
            "bat" => "100%",
            "bolt" => "⚡",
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
            try { ppd = _ppd(); } catch { }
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
            var valueWeight = _s.WidgetBold ? FontWeights.SemiBold : FontWeights.Normal;

            var sepBrush = new SolidColorBrush(BaseColor()) { Opacity = 0.45 };
            sepBrush.Freeze();
            var labelBrush = new SolidColorBrush(BaseColor()) { Opacity = 0.75 };
            labelBrush.Freeze();

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (var it in items)
            {
                if (row.Children.Count > 0) row.Children.Add(MakeSeparator(sepBrush));
                var cell = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (it.Icon)
                {
                    var icon = Txt(it.Label, labelBrush, FontWeights.Normal);
                    icon.FontFamily = IconFont;
                    icon.FontSize = _s.WidgetFontSize + 1;
                    icon.Margin = new Thickness(0, 1, 5, 0);
                    cell.Children.Add(icon);
                }
                else if (it.Label.Length > 0)
                {
                    // etykieta: odrobinę mniejsza i przygaszona, stały odstęp od wartości (zamiast spacji w tekście)
                    var lab = Txt(it.Label, labelBrush, FontWeights.Normal);
                    lab.FontSize = Math.Max(8, _s.WidgetFontSize - 1);
                    lab.Margin = new Thickness(0, 0, 5, 0);
                    cell.Children.Add(lab);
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
                cell.Children.Add(value);

                if (it.Kind == "bat")
                {
                    // znaczek ładowania ma własne, stałe miejsce za liczbą - nie rozpycha odstępu przy etykiecie
                    var bolt = Txt("⚡", brush, FontWeights.Normal);
                    bolt.Width = SlotWidth("bolt");
                    bolt.Margin = new Thickness(2, 0, 0, 0);
                    bolt.Visibility = it.Charging ? Visibility.Visible : Visibility.Hidden;
                    cell.Children.Add(bolt);
                }
                row.Children.Add(cell);
            }
            return row;
        }

        /// <summary>Separator rysowany jako kształt (nie tekst), więc ma równe odstępy niezależnie od czcionki.</summary>
        private FrameworkElement MakeSeparator(Brush brush)
        {
            double fs = _s.WidgetFontSize;
            switch (_s.WidgetSeparator)
            {
                case "bar":
                    return new Rectangle
                    {
                        Width = 1, Height = Math.Round(fs * 1.15), Fill = brush, Opacity = 0.55,
                        Margin = new Thickness(9, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true,
                    };
                case "space":
                    return new Border { Width = Math.Round(fs * 1.7) };
                default:
                    return new Ellipse
                    {
                        Width = 3, Height = 3, Fill = brush,
                        Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                    };
            }
        }

        // ================================================================== kolory

        public Color BaseColor() => _s.WidgetColor switch
        {
            "white" => Colors.White,
            "black" => Color.FromRgb(17, 24, 39),
            _ => ThemeManager.TaskbarIsLight() ? Color.FromRgb(17, 24, 39) : Colors.White,
        };

        public delegate int Level(double v);
        private static int LoadLevel(double v) => v < 40 ? 0 : v < 75 ? 1 : 2;
        private static int TempLevel(double v) => v < 70 ? 0 : v < 85 ? 1 : 2;
        private static int BatteryLevel(double v) => v > 50 ? 0 : v > 20 ? 1 : 2;

        private Color ColorFor(double? value, Level level)
        {
            switch (_s.WidgetColor)
            {
                case "accent":
                    return ThemeManager.AccentSample(_s.Accent);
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
