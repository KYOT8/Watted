using System.Collections.Generic;
using System.Linq;

namespace Watted.Core
{
    /// <summary>
    /// Styl całego programu: okno, widżety na pulpicie, pasek głośności, nakładka, ekran startowy i odinstalowanie.
    /// Neutralne odcienie tła w kilku stopniach i jeden kolor na to, co wybrane i klikalne.
    /// </summary>
    public sealed class AppStyle
    {
        public string Key { get; init; } = "";
        public bool Light { get; init; }
        public string Bg { get; init; } = "";
        public string Sidebar { get; init; } = "";
        public string Card { get; init; } = "";
        public string Tile { get; init; } = "";
        public string Button { get; init; } = "";
        public string Hover { get; init; } = "";
        public string Pressed { get; init; } = "";
        public string Border { get; init; } = "";
        public string Edge { get; init; } = "";
        public string Track { get; init; } = "";
        public string Thumb { get; init; } = "";
        public string Popup { get; init; } = "";
        public string Text { get; init; } = "";
        public string Muted { get; init; } = "";
        public string Accent { get; init; } = "";
        public string OnAccent { get; init; } = "";
        /// <summary>Karta graficzna i reszta sprzętu na wykresach (procesor ma kolor akcentu).</summary>
        public string Gpu { get; init; } = "";
        public string Rest { get; init; } = "";
    }

    public static class AppStyles
    {
        public const string Default = "orange";

        /// <summary>Style w kolejności na ekranie wyboru.</summary>
        public static readonly IReadOnlyList<AppStyle> All = new[]
        {
            new AppStyle
            {
                Key = "orange",
                Bg = "#0B0B0C", Sidebar = "#080809", Card = "#161618", Tile = "#1F1F22", Button = "#27272B", Hover = "#313136", Pressed = "#3C3C42",
                Border = "#303036", Edge = "#242428", Track = "#3A3A40", Thumb = "#4B4B52", Popup = "#1B1B1E",
                Text = "#F4F4F5", Muted = "#A6A6AE", Accent = "#EC7016", OnAccent = "#0B0B0C", Gpu = "#D6D6DB", Rest = "#77777F",
            },
            new AppStyle
            {
                Key = "graphite",
                Bg = "#111113", Sidebar = "#0D0D0F", Card = "#1B1B1E", Tile = "#242428", Button = "#2D2D31", Hover = "#37373C", Pressed = "#434349",
                Border = "#36363B", Edge = "#2A2A2E", Track = "#414147", Thumb = "#525259", Popup = "#212124",
                Text = "#F4F4F5", Muted = "#A9A9B1", Accent = "#E4E4E7", OnAccent = "#111113", Gpu = "#8F8F98", Rest = "#5E5E66",
            },
            new AppStyle
            {
                Key = "navy",
                Bg = "#0A0D14", Sidebar = "#070A10", Card = "#131824", Tile = "#1B2231", Button = "#232C3E", Hover = "#2D384D", Pressed = "#38455E",
                Border = "#2B3549", Edge = "#1F2738", Track = "#35415A", Thumb = "#475571", Popup = "#171E2C",
                Text = "#F2F5FA", Muted = "#A0ABC0", Accent = "#5B97F7", OnAccent = "#070A10", Gpu = "#D3DBEA", Rest = "#6D7A94",
            },
            new AppStyle
            {
                Key = "forest",
                Bg = "#0A0D0B", Sidebar = "#070908", Card = "#141916", Tile = "#1C2320", Button = "#242D28", Hover = "#2E3933", Pressed = "#39463F",
                Border = "#2C3731", Edge = "#202823", Track = "#36433C", Thumb = "#495950", Popup = "#18201B",
                Text = "#F2F5F3", Muted = "#A2AEA7", Accent = "#4DB67A", OnAccent = "#070908", Gpu = "#D5DDD8", Rest = "#717E77",
            },
            new AppStyle
            {
                Key = "light", Light = true,
                Bg = "#F4F4F2", Sidebar = "#EAEAE7", Card = "#FFFFFF", Tile = "#EAEAE6", Button = "#E3E3DE", Hover = "#D8D8D2", Pressed = "#CBCBC4",
                Border = "#D0D0C9", Edge = "#DDDDD7", Track = "#BDBDB5", Thumb = "#ABABA2", Popup = "#FFFFFF",
                Text = "#18181B", Muted = "#55555C", Accent = "#C2560C", OnAccent = "#FFFFFF", Gpu = "#3F3F46", Rest = "#8E8E96",
            },
        };

        public static AppStyle Get(string? key) => All.FirstOrDefault(s => s.Key == key) ?? All[0];

        public static bool IsKnown(string? key) => All.Any(s => s.Key == key);

        /// <summary>
        /// Styl do pokazania teraz. Przy <paramref name="auto"/> jasność idzie za Windows: jasny Windows to styl jasny,
        /// ciemny Windows to wybrany styl (a gdy wybrany jest jasny - domyślny ciemny).
        /// </summary>
        public static AppStyle Resolve(string? key, bool auto, bool windowsLight)
        {
            var s = Get(key);
            if (!auto) return s;
            if (windowsLight) return Get("light");
            return s.Light ? Get(Default) : s;
        }
    }
}
