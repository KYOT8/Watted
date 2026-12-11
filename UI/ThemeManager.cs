using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Watted.UI
{
    /// <summary>
    /// Motyw jasny / ciemny / zgodny z systemem. Kolory są w zasobach aplikacji
    /// i używane przez DynamicResource, więc zmiana działa od razu, bez restartu.
    /// </summary>
    public static class ThemeManager
    {
        public static bool IsLight { get; private set; }

        public static event Action? Changed;

        /// <summary>Zmiana ustawień kolorów Windows (np. motyw paska zadań).</summary>
        public static event Action? SystemColorsChanged;

        private static string _mode = "system";
        private static bool _hooked;

        private static readonly Dictionary<string, (string Dark, string Light)> Palette = new()
        {
            ["BgBrush"]            = ("#0E1014", "#F3F4F7"),
            ["CardBrush"]          = ("#161920", "#FFFFFF"),
            ["CardBorderBrush"]    = ("#232733", "#E3E6EC"),
            ["TextBrush"]          = ("#F2F4F8", "#111827"),
            ["MutedBrush"]         = ("#8A93A6", "#6B7280"),
            ["AccentBrush"]        = ("#FFB547", "#F59E0B"),
            ["OnAccentBrush"]      = ("#14161C", "#111827"),
            ["DividerBrush"]       = ("#232733", "#E5E7EB"),
            ["TileBrush"]          = ("#1B1F27", "#F4F5F8"),
            ["ButtonBrush"]        = ("#1D212A", "#F1F2F5"),
            ["ButtonHoverBrush"]   = ("#262B36", "#E6E8ED"),
            ["ButtonPressedBrush"] = ("#303643", "#DADDE3"),
            ["TrackOffBrush"]      = ("#2A2F3A", "#D7DAE0"),
            ["KnobOffBrush"]       = ("#C9CED8", "#FFFFFF"),
            ["KnobOnBrush"]        = ("#14161C", "#FFFFFF"),
            ["ScrollThumbBrush"]   = ("#3A404D", "#C5C9D1"),
            ["OverlayBrush"]       = ("#B3000000", "#66000000"),
            ["WarnBgBrush"]        = ("#2B2416", "#FFF7E6"),
            ["WarnBorderBrush"]    = ("#5C4520", "#F5D9A3"),
            ["WarnTextBrush"]      = ("#FFD9A0", "#8A5300"),
            ["ErrBgBrush"]         = ("#2B1A1A", "#FDECEC"),
            ["ErrBorderBrush"]     = ("#5C2A2A", "#F3C2C2"),
            ["ErrTextBrush"]       = ("#FFB4B4", "#9B1C1C"),
            ["BadgeBgBrush"]       = ("#26394F7A", "#E6ECFF"),
            ["BadgeTextBrush"]     = ("#9FB3FF", "#3448A8"),
            ["HealthBrush"]        = ("#4ADE80", "#16A34A"),
            ["ChartGridBrush"]     = ("#26FFFFFF", "#1A000000"),
            ["ChartLabelBrush"]    = ("#7D8699", "#6B7280"),
            ["ChartTotalBrush"]    = ("#E6E8EE", "#1F2937"),
        };

        public static Color TotalColor => Parse(IsLight ? Palette["ChartTotalBrush"].Light : Palette["ChartTotalBrush"].Dark);

        /// <summary>Ustawia motyw: "system", "dark" lub "light".</summary>
        public static void Apply(string mode)
        {
            _mode = mode;
            if (!_hooked)
            {
                _hooked = true;
                SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (e.Category != UserPreferenceCategory.General) return;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_mode == "system") Apply("system");
                        SystemColorsChanged?.Invoke();
                    }));
                };
            }

            bool light = mode switch
            {
                "light" => true,
                "dark" => false,
                _ => SystemAppsUseLightTheme(),
            };
            IsLight = light;

            var res = Application.Current.Resources;
            foreach (var (key, (dark, lightHex)) in Palette)
            {
                var b = new SolidColorBrush(Parse(light ? lightHex : dark));
                b.Freeze();
                res[key] = b;
            }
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
