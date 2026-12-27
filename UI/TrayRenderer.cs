using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Wszystko, co w tej chwili stoi w zasobniku - gotowe teksty i ikony. Równe dane to ten sam obraz, więc nic do rysowania.</summary>
    public sealed record TrayData(string Time, string? Date, string Network, bool Online, string Volume, double? Battery, bool Charging,
                                  int? Ping, bool Lost, string? Down, string? Up, string? EventTitle, string? EventWhen)
    {
        /// <param name="sample">Podgląd w ustawieniach: przykładowe wartości tam, gdzie prawdziwych nie ma.</param>
        public static TrayData Read(TrayDesign d, DateTime now, bool seconds, bool sample = false)
        {
            var c = Loc.Dates;
            var f = c.DateTimeFormat;
            var (net, online) = SystemControls.Network();
            var (pct, charging) = d.Has(TrayItem.Battery) || sample ? PowerStatus.Level() : (null, false);
            if (sample && pct == null) pct = 80;
            var speed = d.Has(TrayItem.Speed) || sample ? NetMeter.Speed ?? (sample ? (1_240_000, 86_000) : null) : null;
            int? ping = d.Has(TrayItem.Ping) || sample ? NetMeter.Ping ?? (sample ? 24 : null) : null;
            var next = d.Has(TrayItem.Event) || sample ? Agenda.Next(now) : null;
            if (sample) next ??= new CalEvent(Loc.T("TrSampleEvent"), now.AddMinutes(25), now.AddMinutes(85), false, "", 0);
            return new TrayData(
                now.ToString(seconds ? f.LongTimePattern : f.ShortTimePattern, c),
                d.Date switch
                {
                    TrayDate.None => null,
                    TrayDate.Weekday => CapFirst(now.ToString("ddd d MMM", c).Replace(".", ""), c),
                    _ => now.ToString(f.ShortDatePattern, c),
                },
                net, online || sample, SystemControls.VolumeGlyph(SystemControls.Volume()), pct is { } p ? Math.Round(p) : null, charging,
                ping, NetMeter.Lost && !sample, speed is { } s ? Rate(s.Down) : null, speed is { } u ? Rate(u.Up) : null,
                next?.Title, next == null ? null : When(next, now));
        }

        private static string CapFirst(string s, CultureInfo c) => s.Length == 0 ? s : char.ToUpper(s[0], c) + s[1..];

        /// <summary>Krótko: "teraz", "za 25 min" albo sama godzina.</summary>
        internal static string When(CalEvent e, DateTime now)
        {
            double min = Math.Ceiling((e.Start - now).TotalMinutes);
            return min <= 0 ? Loc.T("TrNow") : min < 60 ? Loc.F("TrInMin", min.ToString("0", Loc.Culture))
                : e.Start.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern, CultureInfo.CurrentCulture);
        }

        internal static string Rate(double bytes)
        {
            double kb = bytes / 1000;
            if (kb < 999.5) return kb.ToString("0", Loc.Culture) + " KB/s";
            double mb = kb / 1000;
            return mb.ToString(mb < 9.95 ? "0.0" : "0", Loc.Culture) + " MB/s";
        }
    }

    /// <summary>
    /// Dane dla wszystkich części zasobnika, z jednego zegara: co dwie sekundy, a przy zmianie minuty (albo sekundy, gdy zegar
    /// je pokazuje) dokładnie w tej chwili. Stoi, gdy żadna część nie jest na pasku i gdy ekran jest zgaszony.
    /// </summary>
    public static class TrayFeed
    {
        private static readonly List<object> Users = new();
        private static readonly SeenTimer Timer = new(TimeSpan.FromSeconds(2), Tick);
        private static readonly Dispatcher Ui = Dispatcher.CurrentDispatcher;
        private static bool _hooked;
        private static int _queued;

        public static TrayDesign Design { get; private set; } = TrayDesign.Default;
        public static TrayData? Data { get; private set; }

        /// <summary>Inne dane niż przed chwilą.</summary>
        public static event Action? Changed;

        public static void Join(object user)
        {
            if (!Users.Contains(user)) Users.Add(user);
            Apply();
        }

        /// <summary>Dane do policzenia układu, zanim powstanie pierwsze okno.</summary>
        public static TrayData Ready() => Data ??= TrayData.Read(Design, DateTime.Now, WinTweaks.ClockSeconds);

        public static void Leave(object user)
        {
            if (Users.Remove(user)) Apply();
        }

        private static string _host = NetMeter.DefaultHost;

        /// <summary>
        /// Na ekranie jest gra albo film: pasek jest schowany, więc wystarczy zegar co minutę, bez pytania o ping. Zegar idzie dalej,
        /// żeby po powrocie paska nie było na nim starej godziny.
        /// </summary>
        public static bool Quiet { get => _quiet; set { if (_quiet != value) { _quiet = value; Apply(); } } }
        private static bool _quiet;

        public static void Use(TrayDesign design, string pingHost)
        {
            Design = design;
            _host = pingHost;
            Apply();
        }

        private static void Apply()
        {
            bool on = Users.Count > 0;
            NetMeter.Want(on && !_quiet && Design.Has(TrayItem.Ping), on && !_quiet && Design.Has(TrayItem.Speed), _host);
            Agenda.Keep(Users, on && Design.Has(TrayItem.Event));
            if (!on) { Timer.Stop(); return; }
            if (!_hooked)
            {
                _hooked = true;
                NetMeter.Changed += Soon;
                SystemControls.VolumeSet += Soon;
                Agenda.Changed += Soon;
            }
            Timer.Start();
            Tick();
        }

        /// <summary>Wynik z innego wątku: jedno odświeżenie, choćby przyszło ich kilka naraz.</summary>
        private static void Soon()
        {
            if (System.Threading.Interlocked.Exchange(ref _queued, 1) == 1) return;
            Ui.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _queued = 0;
                if (Timer.IsEnabled && ScreenState.On) Tick();
            }));
        }

        public static void Tick()
        {
            if (Users.Count == 0) return;
            bool seconds = WinTweaks.ClockSeconds;
            try
            {
                var now = DateTime.Now;
                var data = TrayData.Read(Design, now, seconds);
                double toMinute = 60_000 - now.Second * 1000 - now.Millisecond, toSecond = 1000 - now.Millisecond;
                Timer.Interval = TimeSpan.FromMilliseconds(Math.Min(_quiet ? toMinute : seconds ? toSecond : 2000, toMinute) + 15);
                if (data == Data) return;
                Data = data;
            }
            catch (Exception ex) { Log.Write("Tray data", ex); return; }
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Zasobnik Watted: ikony systemu, zegar, ping i reszta - ten sam kod rysuje go na pasku i w podglądzie.
    /// Tag przycisku mówi, co otwiera ("quick", "clock", "bell"), a Uid - który to; podświetlenie ustawia ten, kto rysuje.
    /// </summary>
    public sealed class TrayRenderer
    {
        public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
        private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");

        private readonly Func<double> _ppd;
        private readonly Dictionary<string, double> _widths = new();

        /// <summary>Przycisk pod kursorem i wciśnięty (<see cref="UIElement.Uid"/>).</summary>
        public string? Hovered { get; set; }
        public string? Pressed { get; set; }

        public TrayRenderer(Func<double> pixelsPerDip) => _ppd = pixelsPerDip;

        /// <summary>Podgląd bywa powiększony, a na pasku tekst stoi równo z pikselami.</summary>
        public bool Zoomed { get; init; }

        /// <summary>Kolor tekstu na pasku.</summary>
        public Color Ink { get; set; } = Colors.White;
        private bool LightText => Ink.R > 128;

        private static SolidColorBrush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>
        /// Gotowy rząd albo null, gdy nie ma czego pokazać. Sieć, głośność i bateria stojące obok siebie to jeden przycisk, jak w Windows.
        /// Ikony aplikacji rysuje Windows; w podglądzie zastępuje je strzałka.
        /// </summary>
        public Panel? Row(IReadOnlyList<TrayItem> items, TrayDesign d, TrayData data)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < items.Count; i++)
            {
                if (TrayDesign.IsSystem(items[i]))
                {
                    int end = i;
                    while (end + 1 < items.Count && TrayDesign.IsSystem(items[end + 1])) end++;
                    var group = new StackPanel { Orientation = Orientation.Horizontal };
                    foreach (var face in items.Skip(i).Take(end - i + 1).Select(x => Face(x, d, data)))
                    {
                        if (face == null) continue;
                        if (group.Children.Count > 0) face.Margin = new Thickness(10, 0, 0, 0);
                        group.Children.Add(face);
                    }
                    i = end;
                    if (group.Children.Count > 0) row.Children.Add(Button(group, "quick", "quick", 8));
                }
                else if (Face(items[i], d, data) is { } face)
                    row.Children.Add(Button(face, items[i] switch { TrayItem.Clock or TrayItem.Event => "clock", TrayItem.Bell => "bell", TrayItem.Apps => "", _ => "quick" },
                                            items[i].ToString(), items[i] == TrayItem.Apps ? 7 : 8));
            }
            return row.Children.Count > 0 ? row : null;
        }

        private Border Button(FrameworkElement face, string tag, string key, double pad)
        {
            face.HorizontalAlignment = HorizontalAlignment.Center;
            face.VerticalAlignment = VerticalAlignment.Center;
            byte ink = (byte)(LightText ? 0xFF : 0), over = (byte)(LightText ? 0x1F : 0x14), down = (byte)(LightText ? 0x12 : 0x0C);
            return new Border
            {
                Child = face, Tag = tag, Uid = key, CornerRadius = new CornerRadius(5), Padding = new Thickness(pad, 0, pad, 0), Margin = new Thickness(1, 0, 1, 0),
                Background = Pressed == key ? Solid(Color.FromArgb(down, ink, ink, ink)) : Hovered == key ? Solid(Color.FromArgb(over, ink, ink, ink)) : null,
            };
        }

        /// <summary>Sama pozycja, bez przycisku; null, gdy nie ma jej teraz z czego narysować.</summary>
        public FrameworkElement? Face(TrayItem item, TrayDesign d, TrayData data)
        {
            switch (item)
            {
                case TrayItem.Apps: return Glyph("\uE70E", 12);
                case TrayItem.Network: return Glyph(data.Network, 15, data.Online ? 1 : 0.4);
                case TrayItem.Volume: return Glyph(data.Volume, 15);
                case TrayItem.Bell: return Glyph("\uEA8F", 15);
                case TrayItem.Battery:
                {
                    if (data.Battery is not { } pct) return null;
                    var icon = Glyph(SystemControls.BatteryGlyph(pct, data.Charging), 15);
                    if (!d.Percent) return icon;
                    var t = Line(pct.ToString("0", Loc.Culture) + "%", 12);
                    t.MinWidth = Width("88%", 12);   // miejsce na dwie cyfry, żeby nic nie skakało
                    t.Margin = new Thickness(5, 0, 0, 0);
                    return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { icon, t } };
                }
                case TrayItem.Ping:
                {
                    var t = Line(data.Ping is { } ms ? ms.ToString("0", Loc.Culture) + " ms" : "– ms", 12);
                    t.MinWidth = Width("88 ms", 12);
                    t.TextAlignment = TextAlignment.Right;
                    if (data.Lost) t.Foreground = Solid(LightText ? Color.FromRgb(0xF8, 0x71, 0x71) : Color.FromRgb(0xB9, 0x1C, 0x1C));
                    else if (data.Ping >= 150) t.Foreground = Solid(LightText ? Color.FromRgb(0xFB, 0xBF, 0x24) : Color.FromRgb(0xB4, 0x53, 0x09));
                    return t;
                }
                case TrayItem.Speed:
                    return Two(Flow("\u2193", data.Down), Flow("\u2191", data.Up));
                case TrayItem.Event:
                {
                    if (data.EventTitle is not { } title) return null;
                    var a = Line(title.Replace('\n', ' '), 12);
                    a.MaxWidth = 150;
                    a.TextTrimming = TextTrimming.CharacterEllipsis;
                    var b = Line(data.EventWhen ?? "", 11);
                    b.Opacity = 0.8;
                    a.HorizontalAlignment = b.HorizontalAlignment = HorizontalAlignment.Left;
                    return Two(a, b);
                }
                default: return Clock(d, data);
            }
        }

        /// <summary>Zegar: godzina i data w jednej linii albo data pod godziną, jak w Windows.</summary>
        private FrameworkElement Clock(TrayDesign d, TrayData data)
        {
            if (data.Date == null) return Line(data.Time, 13);
            if (!d.OneLine) return Two(Line(data.Time, 12), Line(data.Date, 12));
            var date = Line(data.Date, 13);
            date.Margin = new Thickness(8, 0, 0, 0);
            date.Opacity = 0.8;
            return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { Line(data.Time, 13), date } };
        }

        private static StackPanel Two(FrameworkElement a, FrameworkElement b) => new() { VerticalAlignment = VerticalAlignment.Center, Children = { a, b } };

        private FrameworkElement Flow(string arrow, string? rate)
        {
            var a = Line(arrow, 11);
            a.Opacity = 0.7;
            a.Margin = new Thickness(0, 0, 4, 0);
            var t = Line(rate ?? "–", 11);
            t.Width = Width("888 MB/s", 11);
            t.TextAlignment = TextAlignment.Right;
            return new StackPanel { Orientation = Orientation.Horizontal, Children = { a, t } };
        }

        private TextBlock Glyph(string g, double size, double opacity = 1) => new()
        {
            Text = g, FontFamily = IconFont, FontSize = size, Foreground = Solid(Ink), Opacity = opacity, VerticalAlignment = VerticalAlignment.Center,
        };

        private TextBlock Line(string text, double size)
        {
            var t = new TextBlock
            {
                Text = text, Foreground = Solid(Ink), FontFamily = TextFont, FontSize = size,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            TextOptions.SetTextFormattingMode(t, Zoomed ? TextFormattingMode.Ideal : TextFormattingMode.Display);
            return t;
        }

        private double Width(string text, double size)
        {
            string key = size.ToString(CultureInfo.InvariantCulture) + text;
            if (_widths.TryGetValue(key, out double w)) return w;
            var ft = new FormattedText(text, Loc.Culture, FlowDirection.LeftToRight, new Typeface(TextFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                                       size, Brushes.White, _ppd());
            return _widths[key] = Math.Ceiling(ft.WidthIncludingTrailingWhitespace) + 1;
        }
    }
}
