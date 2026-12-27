using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Kolory programu z wybranego stylu (<see cref="AppStyles"/>) i ewentualnie własnego koloru akcentu.
    /// Są w zasobach aplikacji i używane przez DynamicResource, więc zmiana działa od razu, bez restartu.
    /// </summary>
    public static class ThemeManager
    {
        public static bool IsLight { get; private set; }

        /// <summary>Styl widoczny teraz.</summary>
        public static AppStyle Style { get; private set; } = AppStyles.Get(AppStyles.Default);

        public static event Action? Changed;

        /// <summary>Zmiana ustawień kolorów Windows (np. motyw paska zadań).</summary>
        public static event Action? SystemColorsChanged;

        private static string _style = AppStyles.Default, _accent = "style";
        private static bool _auto;
        private static (bool, bool, Color?) _lastSystem;
        private static bool _hooked;

        /// <summary>Kolory z definicji stylu.</summary>
        private static Dictionary<string, string> Palette(AppStyle s) => new()
        {
            ["BgBrush"] = s.Bg,
            ["CardBrush"] = s.Card,
            ["CardBorderBrush"] = s.Border,
            ["CardEdgeBrush"] = s.Edge,
            ["TextBrush"] = s.Text,
            ["MutedBrush"] = s.Muted,
            ["DividerBrush"] = s.Edge,
            ["TileBrush"] = s.Tile,
            ["ButtonBrush"] = s.Button,
            ["ButtonHoverBrush"] = s.Hover,
            ["ButtonPressedBrush"] = s.Pressed,
            ["TrackOffBrush"] = s.Track,
            ["KnobOffBrush"] = s.Light ? "#FFFFFF" : "#D0D0D6",
            ["ScrollThumbBrush"] = s.Thumb,
            ["SidebarBrush"] = s.Sidebar,
            ["PopupBrush"] = s.Popup,
            ["OverlayBrush"] = s.Light ? "#66000000" : "#B3000000",
            // ostrzeżenia żółte, błędy czerwone - nie mylą się z akcentem
            ["WarnBgBrush"] = s.Light ? "#FFF8E1" : "#25210F",
            ["WarnBorderBrush"] = s.Light ? "#EBD594" : "#4E4419",
            ["WarnTextBrush"] = s.Light ? "#7A5B00" : "#F2CF5B",
            ["ErrBgBrush"] = s.Light ? "#FDECEC" : "#2A1517",
            ["ErrBorderBrush"] = s.Light ? "#F3C2C2" : "#592A2E",
            ["ErrTextBrush"] = s.Light ? "#9B1C1C" : "#FF9C9C",
            ["HealthBrush"] = s.Light ? "#15803D" : "#4CC97F",
            ["BadgeBgBrush"] = s.Button,
            ["BadgeTextBrush"] = s.Muted,
            ["ChartGridBrush"] = s.Light ? "#1A000000" : "#22FFFFFF",
            ["ChartLabelBrush"] = s.Muted,
            ["ChartTotalBrush"] = s.Text,
            ["GpuBrush"] = s.Gpu,
            ["RestBrush"] = s.Rest,
            ["NavHoverBrush"] = s.Light ? "#0E000000" : "#12FFFFFF",
            ["NavSelectedBrush"] = s.Light ? "#17000000" : "#1CFFFFFF",
            ["ChipBrush"] = s.Light ? "#0F000000" : "#14FFFFFF",
            ["IconTileBrush"] = s.Light ? "#12000000" : "#1AFFFFFF",
        };

        /// <summary>
        /// Kolory przy tle Mica/Akryl: okno i menu boczne przezroczyste (widać tło systemu),
        /// karty lekko półprzezroczyste, ale wciąż z mocnym kontrastem tekstu.
        /// </summary>
        private static Dictionary<string, string> BackdropPalette(AppStyle s) => new()
        {
            ["WindowBgBrush"] = "#00000000",
            ["SidebarBrush"] = "#00000000",
            ["ContentBrush"] = Alpha(s.Bg, s.Light ? 0x80 : 0x70),
            ["CardBrush"] = Alpha(s.Card, 0xE0),
            ["TileBrush"] = Alpha(s.Tile, 0xD0),
            ["CardBorderBrush"] = s.Light ? "#14000000" : "#1FFFFFFF",
            ["CardEdgeBrush"] = s.Light ? "#12000000" : "#1AFFFFFF",
        };

        private static string Alpha(string hex, int a) => "#" + a.ToString("X2") + hex[1..];

        /// <summary>Własne kolory akcentu (ciemny styl, jasny styl); "style" = kolor ze stylu.</summary>
        private static readonly Dictionary<string, (string Dark, string Light)> Accents = new()
        {
            ["orange"] = ("#EC7016", "#C2560C"),
            ["amber"]  = ("#FFB547", "#B87503"),
            ["blue"]   = ("#60A5FA", "#2563EB"),
            ["green"]  = ("#4ADE80", "#15803D"),
            ["purple"] = ("#A78BFA", "#7C3AED"),
            ["pink"]   = ("#F472B6", "#DB2777"),
            ["red"]    = ("#F87171", "#DC2626"),
            ["teal"]   = ("#2DD4BF", "#0F766E"),
        };

        private static Color AccentFor(AppStyle s, string key)
        {
            if (key == "system" && SystemAccent() is { } sys) return sys;
            return Accents.TryGetValue(key, out var a) ? Parse(s.Light ? a.Light : a.Dark) : Parse(s.Accent);
        }

        /// <summary>Kolor akcentu dla ustawień programu (próbki, widżety, ekran startowy).</summary>
        public static Color AccentSample(string key, AppStyle? style = null) => AccentFor(style ?? Style, key);

        /// <summary>Tekst na danym tle: ciemny na jasnym, biały na ciemnym - ten, który czyta się lepiej.</summary>
        public static Color TextOn(Color c)
        {
            static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            double l = 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
            return (l + 0.05) / 0.053 >= 1.05 / (l + 0.05) ? Color.FromRgb(0x0B, 0x0B, 0x0C) : Colors.White;
        }

        /// <summary>Zmienia kolor akcentu bez zmiany stylu.</summary>
        public static void SetAccent(string key)
        {
            _accent = key;
            if (Application.Current == null) return;
            var res = new Dictionary<string, object>();
            ApplyAccent(res);
            Commit(res);
            Changed?.Invoke();
        }

        private static void ApplyAccent(Dictionary<string, object> res)
        {
            var accent = AccentFor(Style, _accent);
            // styl ma dobrany tekst na swoim akcencie; dla własnego koloru wybór według kontrastu
            var on = accent == Parse(Style.Accent) ? Parse(Style.OnAccent) : TextOn(accent);
            var b = Frozen(accent);
            var o = Frozen(on);
            res["AccentBrush"] = b;
            res["OnAccentBrush"] = o;
            res["KnobOnBrush"] = o;
            // delikatne tło zaznaczonych kafelków (akcent przezroczysty)
            res["AccentSoftBrush"] = Frozen(Color.FromArgb(Style.Light ? (byte)0x1C : (byte)0x26, accent.R, accent.G, accent.B));
            AccentColor = accent;
        }

        private static ResourceDictionary? _live;

        /// <summary>
        /// Wszystkie kolory naraz, przez podmianę jednego słownika. Zapis pojedynczego zasobu każe WPF przejść po wszystkich
        /// oknach, więc kilkadziesiąt zapisów po kolei zatrzymywało okno na ponad 0,1 s.
        /// </summary>
        private static void Commit(Dictionary<string, object> values)
        {
            var res = Application.Current.Resources;
            var next = new ResourceDictionary();
            if (_live != null) foreach (var key in _live.Keys) next[key] = _live[key];
            foreach (var (key, value) in values) next[key] = value;
            int at = _live == null ? -1 : res.MergedDictionaries.IndexOf(_live);
            if (at < 0) res.MergedDictionaries.Add(next);
            else res.MergedDictionaries[at] = next;
            _live = next;
            // wartości startowe z App.xaml mają pierwszeństwo przed dołączonym słownikiem
            foreach (var key in values.Keys.Where(k => res.Keys.Cast<object>().Contains(k)).ToList()) res.Remove(key);
        }

        private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// <summary>Bieżący kolor akcentu (dla elementów rysowanych w kodzie).</summary>
        public static Color AccentColor { get; private set; } = Parse(AppStyles.Get(AppStyles.Default).Accent);

        // kolory podzespołów na wykresach i w pierścieniu: procesor = akcent, reszta neutralna
        public static Color CpuColor => AccentColor;
        public static Color GpuColor => Parse(Style.Gpu);
        public static Color RestColor => Parse(Style.Rest);
        /// <summary>Kolejne procesory i karty graficzne (gdy jest ich więcej niż jedna) dostają odcienie tych samych kolorów.</summary>
        public static Color CpuShade(int index) => index % 2 == 0 ? CpuColor : Mix(CpuColor, Style.Light ? Colors.Black : Colors.White, 0.35);
        public static Color GpuShade(int index) => (index % 4) switch
        {
            0 => GpuColor,
            1 => Mix(AccentColor, Parse(Style.Bg), 0.45),
            2 => Mix(GpuColor, AccentColor, 0.5),
            _ => Mix(GpuColor, Parse(Style.Bg), 0.35),
        };

        private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

        public static Color TotalColor => Parse(Style.Text);

        /// <summary>Kolor akcentu Windows (Ustawienia → Personalizacja → Kolory).</summary>
        private static Color? SystemAccent()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (key?.GetValue("AccentColor") is int abgr)
                {
                    uint v = unchecked((uint)abgr);
                    return Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
                }
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ wygląd (3.0)

        private static bool _backdrop;
        private static string _corners = "round", _density = "comfort";

        /// <summary>Zaokrąglenia, gęstość i tryb tła - zasoby używane przez DynamicResource.</summary>
        public static void SetLook(string corners, string density, bool backdrop)
        {
            _corners = corners;
            _density = density;
            _backdrop = backdrop;
            if (Application.Current == null) return;
            var res = new Dictionary<string, object>();
            ApplyLook(res);
            Commit(res);
            Changed?.Invoke();
        }

        private static void ApplyLook(Dictionary<string, object> res)
        {
            var (card, tile, ctl) = _corners switch
            {
                "square" => (6.0, 4.0, 4.0),
                "extra" => (22.0, 14.0, 12.0),
                _ => (14.0, 10.0, 8.0),
            };
            res["CardRadius"] = new CornerRadius(card);
            res["TileRadius"] = new CornerRadius(tile);
            res["ControlRadius"] = new CornerRadius(ctl);

            // odstęp między kartami (g), margines strony z lewej/u góry
            var (pad, g, left, top) = _density switch
            {
                "compact" => (new Thickness(16, 13, 16, 13), 10.0, 24.0, 2.0),
                "spacious" => (new Thickness(28, 24, 28, 24), 22.0, 40.0, 10.0),
                _ => (new Thickness(22, 20, 22, 20), 16.0, 32.0, 6.0),
            };
            res["CardPadding"] = pad;
            res["CardGap"] = new Thickness(0, 0, g, g);
            res["CardGapV"] = new Thickness(0, 0, 0, g);
            res["PageMargin"] = new Thickness(left, top, left, left);
            res["PageMarginGrid"] = new Thickness(left, top, left - g, left);
            res["SideNavMargin"] = new Thickness(left - 12, top - 4, 20, left);
            res["SideBodyMargin"] = new Thickness(8, top - 4, left, left);
            res["HeaderMargin"] = new Thickness(left, left - 8, left, 12);
            res["BannerMargin"] = new Thickness(left, 0, left, 4);

            // tło: przy Mica/Akrylu przezroczyste warstwy, inaczej pełne kolory
            if (_backdrop)
            {
                foreach (var (key, hex) in BackdropPalette(Style)) res[key] = Frozen(Parse(hex));
            }
            else
            {
                res["WindowBgBrush"] = res["ContentBrush"] = Frozen(Parse(Style.Bg));
                var full = Palette(Style);
                foreach (var key in new[] { "SidebarBrush", "CardBrush", "TileBrush", "CardBorderBrush", "CardEdgeBrush" }) res[key] = Frozen(Parse(full[key]));
            }
        }

        /// <summary>Ustawia styl: klucz z <see cref="AppStyles"/>, czy jasność ma iść za Windows, kolor akcentu.</summary>
        public static void Apply(string style, bool auto, string? accent = null)
        {
            _style = style;
            _auto = auto;
            if (accent != null) _accent = accent;
            if (!_hooked)
            {
                _hooked = true;
                SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (e.Category != UserPreferenceCategory.General) return;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        // Windows rozsyła to powiadomienie przy wielu zmianach (np. ustawieniach paska) -
                        // przebudowa kolorów tylko wtedy, gdy motyw lub akcent naprawdę się zmienił
                        var sig = (SystemAppsUseLightTheme(), TaskbarIsLight(), SystemAccent());
                        if (sig == _lastSystem) return;
                        _lastSystem = sig;
                        if (_auto) Apply(_style, true);
                        else if (_accent == "system") SetAccent("system");
                        SystemColorsChanged?.Invoke();
                    }));
                };
                _lastSystem = (SystemAppsUseLightTheme(), TaskbarIsLight(), SystemAccent());
            }

            Style = AppStyles.Resolve(style, auto, auto && SystemAppsUseLightTheme());
            IsLight = Style.Light;

            var res = new Dictionary<string, object>();
            foreach (var (key, hex) in Palette(Style)) res[key] = Frozen(Parse(hex));
            ApplyAccent(res);
            ApplyLook(res);
            Commit(res);
            Changed?.Invoke();
        }

        /// <summary>Motyw aplikacji w Windows (Ustawienia → Personalizacja → Kolory).</summary>
        public static bool SystemAppsUseLightTheme() => ReadPersonalize("AppsUseLightTheme", 0) == 1;

        /// <summary>Motyw paska zadań - od niego zależy kolor cyfr na ikonie przy zegarze.</summary>
        public static bool TaskbarIsLight() => ReadPersonalize("SystemUsesLightTheme", 0) == 1;

        private static int ReadPersonalize(string name, int fallback)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue(name) is int v ? v : fallback;
            }
            catch { return fallback; }
        }

        private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    }
}
