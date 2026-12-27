using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Watted.Setup.UI
{
    /// <summary>
    /// Te same style co w Watted (Core/AppStyles.cs). Nowa instalacja jest w domyślnym (pomarańcz i czerń),
    /// a przy aktualizacji instalator bierze styl wybrany w programie.
    /// </summary>
    public static class Theme
    {
        // tło, karta, karta po najechaniu, krawędź, tekst, tekst drugi, akcent, tekst na akcencie, przycisk, najechany, wciśnięty, tor
        private static readonly Dictionary<string, string[]> Styles = new Dictionary<string, string[]>
        {
            ["orange"] = new[] { "#0B0B0C", "#161618", "#1C1C1F", "#242428", "#F4F4F5", "#A6A6AE", "#EC7016", "#0B0B0C", "#27272B", "#313136", "#3C3C42", "#303036" },
            ["graphite"] = new[] { "#111113", "#1B1B1E", "#212125", "#2A2A2E", "#F4F4F5", "#A9A9B1", "#E4E4E7", "#111113", "#2D2D31", "#37373C", "#434349", "#36363B" },
            ["navy"] = new[] { "#0A0D14", "#131824", "#182030", "#1F2738", "#F2F5FA", "#A0ABC0", "#5B97F7", "#070A10", "#232C3E", "#2D384D", "#38455E", "#2B3549" },
            ["forest"] = new[] { "#0A0D0B", "#141916", "#19201C", "#202823", "#F2F5F3", "#A2AEA7", "#4DB67A", "#070908", "#242D28", "#2E3933", "#39463F", "#2C3731" },
            ["light"] = new[] { "#F4F4F2", "#FFFFFF", "#FAFAF8", "#E2E2DD", "#18181B", "#55555C", "#C2560C", "#FFFFFF", "#EBEBE7", "#E0E0DB", "#D3D3CD", "#D9D9D3" },
        };

        private static readonly string[] Keys =
        {
            "BgBrush", "CardBrush", "CardHoverBrush", "CardBorderBrush", "TextBrush", "MutedBrush", "AccentBrush", "OnAccentBrush",
            "ButtonBrush", "ButtonHoverBrush", "ButtonPressedBrush", "TrackBrush",
        };

        private static readonly Dictionary<string, (string Dark, string Light)> Common = new Dictionary<string, (string, string)>
        {
            ["KnobOffBrush"] = ("#D0D0D6", "#FFFFFF"),
            ["OverlayBrush"] = ("#B3000000", "#66000000"),
            ["WarnBgBrush"] = ("#25210F", "#FFF8E1"),
            ["WarnBorderBrush"] = ("#4E4419", "#EBD594"),
            ["WarnTextBrush"] = ("#F2CF5B", "#7A5B00"),
            ["ErrBgBrush"] = ("#2A1517", "#FDECEC"),
            ["ErrTextBrush"] = ("#FF9C9C", "#9B1C1C"),
            ["ErrBrush"] = ("#F87171", "#DC2626"),
            ["OkBrush"] = ("#4CC97F", "#15803D"),
            ["ChipBrush"] = ("#14FFFFFF", "#0F000000"),
            ["TitleHoverBrush"] = ("#1AFFFFFF", "#12000000"),
            ["CloseHoverBrush"] = ("#C42B1C", "#C42B1C"),
        };

        public static bool IsLight { get; private set; }
        public static Color Accent { get; private set; } = Parse("#EC7016");

        public static void Apply(ResourceDictionary res)
        {
            string key = Chosen();
            var s = Styles[key];
            IsLight = key == "light";
            for (int i = 0; i < Keys.Length; i++) Set(res, Keys[i], Parse(s[i]));
            foreach (var kv in Common) Set(res, kv.Key, Parse(IsLight ? kv.Value.Light : kv.Value.Dark));
            Accent = Parse(s[6]);
            Set(res, "AccentSoftBrush", Color.FromArgb(IsLight ? (byte)0x1C : (byte)0x26, Accent.R, Accent.G, Accent.B));
            Set(res, "KnobOnBrush", Parse(s[7]));
        }

        private static void Set(ResourceDictionary res, string key, Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            res[key] = b;
        }

        /// <summary>Styl z ustawień programu (aktualizacja); bez nich - domyślny.</summary>
        private static string Chosen()
        {
            try
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Watted", "settings.json");
                if (!File.Exists(file)) return "orange";
                string json = File.ReadAllText(file);
                bool auto = Regex.IsMatch(json, "\"StyleAuto\"\\s*:\\s*true");
                if (auto && SystemLight()) return "light";
                var m = Regex.Match(json, "\"Style\"\\s*:\\s*\"([a-z]+)\"");
                return m.Success && Styles.ContainsKey(m.Groups[1].Value) && !(auto && m.Groups[1].Value == "light") ? m.Groups[1].Value : "orange";
            }
            catch { return "orange"; }
        }

        private static bool SystemLight()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int v && v != 0;
            }
            catch { return false; }
        }

        public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    }
}
