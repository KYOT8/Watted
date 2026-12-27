using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Watted.Core
{
    public enum BarKind { Plain, Floating, Pill, Dock }

    /// <summary>Zasobnik na pasku: schowany, cały albo bez ikon aplikacji.</summary>
    public enum BarTray { Hidden, Full, System }

    public enum BarPlace { Tray, Left, Icons }

    /// <summary>Obrazy Watted wstawiane w pasek. Extra: pozycje zasobnika na lewo od ikon aplikacji.</summary>
    public enum BarPicture { Start, Tray, Extra, Widget }

    /// <summary>Wygląd paska zadań dla biblioteki (native/start/bar.h).</summary>
    public sealed record BarLook(BarKind Kind = BarKind.Plain, int Margin = 0, int Radius = 0, BarTray Tray = BarTray.Full, bool EveryMonitor = true,
                                 BarPlace Widget = BarPlace.Tray, bool StartPicture = false, bool TrayPicture = false, bool ExtraPicture = false, bool WidgetPicture = false, string Edge = "", bool Drift = false)
    {
        /// <summary>Nic do zmiany na pasku.</summary>
        public bool IsWindows => Kind == BarKind.Plain && Tray == BarTray.Full && !StartPicture && !TrayPicture && !ExtraPicture && !WidgetPicture && !Drift;

        /// <summary>Miejsca dla widżetu, które na tym pasku czymś się różnią.</summary>
        public static BarPlace[] Places(AppSettings s) =>
            s.TbShape == "dock" ? new[] { BarPlace.Tray }                                                   // w doku wszystko stoi razem
            : s.TbShape == "pill" && s.TbTray == "hidden" ? new[] { BarPlace.Icons, BarPlace.Left }         // nie ma zegara, przy którym mógłby stać
            : new[] { BarPlace.Tray, BarPlace.Icons, BarPlace.Left };

        /// <summary>Wybrane miejsce, a gdy ten pasek go nie ma - pierwsze, które ma.</summary>
        public static BarPlace PlaceOf(AppSettings s)
        {
            var places = Places(s);
            var chosen = s.WidgetAnchor switch { "left" => BarPlace.Left, "beside" => BarPlace.Icons, _ => BarPlace.Tray };
            return Array.IndexOf(places, chosen) >= 0 ? chosen : places[0];
        }

        /// <summary>Połowa wysokości paska bez odstępów: większe zaokrąglenie wygląda już tak samo.</summary>
        public static int RoundLimit(int margin) => Math.Max(1, (48 - 2 * margin) / 2);

        /// <summary>Zaokrąglenia, które przy tym odstępie czymś się różnią (<see cref="NumberChoices"/>).</summary>
        public static string Roundings(int margin) => string.Join(",", new[] { 0, 4, 8, 12, 16 }.Where(r => r < RoundLimit(margin))) + ",40=PzRadiusFull";

        public static BarLook From(AppSettings s, bool light)
        {
            var kind = s.TbShape switch { "floating" => BarKind.Floating, "pill" => BarKind.Pill, "dock" => BarKind.Dock, _ => BarKind.Plain };
            bool hidden = kind == BarKind.Pill && s.TbTray == "hidden", own = s.Tray.Own && !hidden;
            var (left, _) = s.Tray.Split();
            return new BarLook(kind, kind == BarKind.Plain ? 0 : s.TbMargin, kind == BarKind.Plain ? 0 : s.TbRadius,
                               hidden ? BarTray.Hidden : own && !s.Tray.Has(TrayItem.Apps) ? BarTray.System : BarTray.Full, s.TbAllMonitors, PlaceOf(s),
                               s.StartIcon != "default", own, own && left.Count > 0, s.WidgetEnabled,
                               kind == BarKind.Plain ? "" : light ? "#1F000000" : "#29FFFFFF", s.OledCare);
        }
    }

    /// <summary>Plik z zasadami dla paska zadań: jeden wiersz na rzecz, pola rozdzielone tabulatorem.</summary>
    public static class BarRules
    {
        public static readonly string Off = Text("", "off", "");

        /// <param name="owner">Nazwa znaku życia Watted.</param>
        /// <param name="share">Nazwa pamięci z obrazami.</param>
        /// <param name="window">Okno, do którego przychodzą ruchy kursora nad obrazami.</param>
        public static string Build(BarLook look, string owner, string share, IntPtr window)
        {
            int pictures = (look.StartPicture ? 1 : 0) | (look.TrayPicture ? 2 : 0) | (look.ExtraPicture ? 4 : 0) | (look.WidgetPicture ? 8 : 0);
            string bar = string.Join("\t", "#bar", look.Kind.ToString().ToLowerInvariant(), N(look.Margin), N(look.Radius), N((int)look.Tray), look.EveryMonitor ? "1" : "0",
                                     N((int)look.Widget), N(pictures), look.Edge, look.Drift ? "1" : "0", ".");
            return Text($"#owner\t{owner}\t{share}\t{N(window.ToInt64())}\n", null, bar + "\n");
        }

        private static string N(long v) => v.ToString(CultureInfo.InvariantCulture);

        private static string Text(string owner, string? id, string bar)
        {
            string body = "#library\t" + StartMenuHost.LibraryHere + "\n" + owner + bar;
            id ??= Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..12];
            return "#host\texplorer.exe\n#id\t" + id + "\n" + body;
        }
    }
}
