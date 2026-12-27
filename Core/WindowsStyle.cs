using System;
using System.Globalization;
using Microsoft.Win32;

namespace Watted.Core
{
    /// <summary>
    /// Styl Watted przeniesiony na Windows: ciemny albo jasny tryb i kolor akcentu. Wartości sprzed włączenia są
    /// zapamiętane w ustawieniach i wracają po wyłączeniu przełącznika (albo przy odinstalowaniu).
    /// </summary>
    public static class WindowsStyle
    {
        private const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";

        private static readonly (string Path, string Name)[] Values =
        {
            (WinTweaks.Personalize, "AppsUseLightTheme"),
            (WinTweaks.Personalize, "SystemUsesLightTheme"),
            (WinTweaks.Dwm, "AccentColor"),
            (WinTweaks.Dwm, "ColorizationColor"),
            (WinTweaks.Dwm, "ColorizationAfterglow"),
            (AccentKey, "AccentColorMenu"),
            (AccentKey, "StartColorMenu"),
            (AccentKey, "AccentPalette"),
            (WinTweaks.Desktop, "AutoColorization"),
        };

        /// <summary>
        /// Nakłada styl na Windows. <paramref name="mode"/> = false zostawia tryb jasny/ciemny w spokoju
        /// (gdy rządzi nim harmonogram trybu ciemnego).
        /// </summary>
        public static void Apply(AppSettings s, bool light, string accentHex, bool mode)
        {
            try
            {
                Backup(s);
                if (mode)
                {
                    Set(WinTweaks.Personalize, "AppsUseLightTheme", light ? 1 : 0);
                    Set(WinTweaks.Personalize, "SystemUsesLightTheme", light ? 1 : 0);
                }
                var (r, g, b) = Rgb(accentHex);
                var pal = Palette(r, g, b);
                Set(WinTweaks.Dwm, "AccentColor", Abgr(r, g, b));
                Set(WinTweaks.Dwm, "ColorizationColor", unchecked((int)(0xC4000000u | (uint)(r << 16 | g << 8 | b))));
                Set(WinTweaks.Dwm, "ColorizationAfterglow", unchecked((int)(0xC4000000u | (uint)(r << 16 | g << 8 | b))));
                Set(AccentKey, "AccentColorMenu", Abgr(r, g, b));
                Set(AccentKey, "StartColorMenu", Abgr(pal[16], pal[17], pal[18]));
                using (var k = Registry.CurrentUser.CreateSubKey(AccentKey, true)) k.SetValue("AccentPalette", pal, RegistryValueKind.Binary);
                Set(WinTweaks.Desktop, "AutoColorization", 0);
                WinTweaks.NotifyColors();
            }
            catch (Exception ex) { Log.Write("Windows style", ex); }
        }

        /// <summary>Kolory Windows sprzed włączenia.</summary>
        public static void Restore(AppSettings s)
        {
            if (s.StyleWindowsBackup.Count == 0) return;
            foreach (var (path, name) in Values)
            {
                if (!s.StyleWindowsBackup.TryGetValue(path + "|" + name, out var v)) continue;
                try
                {
                    using var k = Registry.CurrentUser.CreateSubKey(path, true);
                    if (v == "-") k.DeleteValue(name, false);
                    else if (v.StartsWith("d:", StringComparison.Ordinal)) k.SetValue(name, int.Parse(v[2..], CultureInfo.InvariantCulture), RegistryValueKind.DWord);
                    else if (v.StartsWith("b:", StringComparison.Ordinal)) k.SetValue(name, Convert.FromHexString(v[2..]), RegistryValueKind.Binary);
                    else if (v.StartsWith("s:", StringComparison.Ordinal)) k.SetValue(name, v[2..], RegistryValueKind.String);
                }
                catch (Exception ex) { Log.Write("Windows style restore " + name, ex); }
            }
            s.StyleWindowsBackup.Clear();
            s.Save();
            WinTweaks.NotifyColors();
        }

        private static void Backup(AppSettings s)
        {
            if (s.StyleWindowsBackup.Count > 0) return;
            foreach (var (path, name) in Values)
            {
                string v = "-";
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(path);
                    v = k?.GetValue(name) switch
                    {
                        int i => "d:" + i.ToString(CultureInfo.InvariantCulture),
                        byte[] b => "b:" + Convert.ToHexString(b),
                        string t => "s:" + t,
                        _ => "-",
                    };
                }
                catch { }
                s.StyleWindowsBackup[path + "|" + name] = v;
            }
            s.Save();
        }

        private static void Set(string path, string name, int value)
        {
            using var k = Registry.CurrentUser.CreateSubKey(path, true);
            k.SetValue(name, value, RegistryValueKind.DWord);
        }

        public static (int R, int G, int B) Rgb(string hex)
        {
            uint v = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ((int)(v >> 16 & 0xFF), (int)(v >> 8 & 0xFF), (int)(v & 0xFF));
        }

        public static int Abgr(int r, int g, int b) => unchecked((int)(0xFF000000u | (uint)(b << 16 | g << 8 | r)));

        /// <summary>
        /// Osiem kolorów (R, G, B, 0), których Windows używa dla akcentu: trzy jaśniejsze, kolor, trzy ciemniejsze i uzupełniający.
        /// </summary>
        public static byte[] Palette(int r, int g, int b)
        {
            var p = new byte[32];
            double[] mix = { 0.60, 0.40, 0.20, 0, -0.22, -0.42, -0.62 };
            for (int i = 0; i < 7; i++)
            {
                double t = mix[i];
                byte M(int c) => (byte)Math.Clamp(Math.Round(t >= 0 ? c + (255 - c) * t : c * (1 + t)), 0, 255);
                p[i * 4] = M(r); p[i * 4 + 1] = M(g); p[i * 4 + 2] = M(b);
            }
            p[28] = (byte)(255 - r); p[29] = (byte)(255 - g); p[30] = (byte)(255 - b);
            return p;
        }
    }
}
