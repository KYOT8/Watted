using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Watted.Core
{
    /// <summary>
    /// Gotowy zestaw: pasek zadań, menu Start, kolory, tapeta, widżety i pasek głośności dobrane do siebie.
    /// Puste <see cref="Style"/> albo <see cref="Art"/> znaczy, że zestaw tego nie rusza.
    /// </summary>
    /// <param name="Art">Tapeta z <c>UI.SetArt</c>, "windows" - ta sprzed Watted.</param>
    /// <param name="Start">Klucz układu z <see cref="StartDesign.Presets"/>.</param>
    public sealed record LookSet(string Key, string Style, string Art, string Shape, int Margin, int Radius, bool Clock, string Icon, string Tile, string Start, string[] Desk, bool Flyout, string Anim)
    {
        /// <summary>Zestaw zapisany przez użytkownika.</summary>
        public LookProfile? Mine { get; init; }

        /// <summary>Do podglądu zapisanego wyglądu: te same rzeczy odczytane z jego wartości.</summary>
        public static LookSet From(LookProfile p)
        {
            T Get<T>(string key, T normal)
            {
                try { return p.Values.TryGetValue(key, out var e) ? e.Deserialize<T>() ?? normal : normal; }
                catch (JsonException) { return normal; }
            }
            string shape = Get("TbShape", "default");
            return new LookSet("mine", Get("Style", AppStyles.Default), "", shape, shape == "default" ? 0 : Get("TbMargin", 4), shape == "default" ? 0 : Get("TbRadius", 12),
                               TrayDesign.Needed(shape) || TrayDesign.Parse(Get("TrayLook", "")).Own, Get("StartIcon", "default"), Get("StartIconTile", "match"), Get("StartMenuStyle", false) ? "watted" : "windows",
                               Get("DeskEnabled", false) ? Get("DeskItems", new List<string>()).ToArray() : Array.Empty<string>(), Get("FlyoutEnabled", false), Get("FlyoutAnim", "expand")) { Mine = p };
        }
    }

    public static class LookSets
    {
        /// <summary>Części, które można pominąć przy włączaniu, i ustawienia, które do nich należą. Tapeta jest osobno.</summary>
        public static readonly (string Key, string[] Settings)[] Parts =
        {
            ("bar", new[] { "TbShape", "TbMargin", "TbRadius", "TbTray", "TbAllMonitors", "TrayLook", "StartIcon", "StartIconTile", "StartIconLetter", "StartIconPath", "WidgetEnabled", "WidgetItems", "WidgetOrder", "WidgetLayout",
                "WidgetFontSize", "WidgetBold", "WidgetColor", "WidgetLabels", "WidgetSeparator", "WidgetBackground", "WidgetOpacity", "WidgetAnchor", "TrayValue", "TrayStyle" }),
            ("start", new[] { "StartMenuStyle", "StartMenuDesign" }),
            ("colors", new[] { "Style", "StyleAuto", "Accent", "StyleWindows" }),
            ("wall", Array.Empty<string>()),
            ("desk", new[] { "DeskEnabled", "DeskItems", "DeskScale", "DeskOpacity" }),
            ("sound", new[] { "FlyoutEnabled", "FlyoutPosition", "FlyoutMusic", "FlyoutColor", "FlyoutCover", "FlyoutAnim", "FlyoutStay" }),
        };

        /// <summary>Widżety z własną zawartością: zestaw ich nie chowa.</summary>
        private static readonly string[] Personal = { "shelf", "folders", "pins", "note", "countdown", "photo" };

        public static readonly IReadOnlyList<LookSet> All = new[]
        {
            new LookSet("watted", "orange", "ridge", "dock", 6, 14, true, "bolt", "dark", "watted", new[] { "clock", "weather", "hardware" }, true, "expand"),
            new LookSet("graphite", "graphite", "rings", "floating", 6, 14, true, "ring", "match", "compact", new[] { "clock" }, true, "slide"),
            new LookSet("navy", "navy", "waves", "pill", 6, 16, true, "orbit", "match", "wide", new[] { "clock", "calendar" }, true, "expand"),
            new LookSet("forest", "forest", "pines", "dock", 8, 20, true, "hex", "accent", "watted", new[] { "clock", "weather" }, true, "pop"),
            new LookSet("paper", "light", "paper", "floating", 6, 14, true, "grid", "accent", "compact", new[] { "clock", "calendar" }, true, "slide"),
            new LookSet("black", "orange", "line", "dock", 6, 14, true, "spark", "match", "compact", Array.Empty<string>(), true, "fade"),
            new LookSet("calm", "", "", "pill", 6, 14, true, "default", "match", "windows", Array.Empty<string>(), true, "fade"),
            new LookSet("windows", "", "windows", "default", 4, 12, false, "default", "match", "windows", Array.Empty<string>(), false, "expand"),
        };

        /// <summary>
        /// Ustawienia, które zmieni zestaw. To, czego nie da się dobrać za użytkownika, zostaje jego: pozycje zasobnika,
        /// widżety z własną zawartością, a pogoda dochodzi tylko wtedy, gdy ma już wybrane miejsce.
        /// </summary>
        public static LookProfile Build(LookSet set, AppSettings s)
        {
            if (set.Mine is { } mine) return mine;
            var p = new LookProfile { Name = set.Key };
            void Put<T>(string key, T value) => p.Values[key] = JsonSerializer.SerializeToElement(value);

            bool plain = set.Shape == "default";
            Put("TbShape", set.Shape);
            if (!plain) { Put("TbMargin", set.Margin); Put("TbRadius", set.Radius); Put("TbTray", "island"); }
            // na innych paskach zegar i tak jest z Watted, a wybór użytkownika czeka na powrót do paska Windows
            if (plain) Put("TrayLook", (s.TrayChoice with { Own = set.Clock }).ToString());
            Put("StartIcon", set.Icon);
            Put("StartIconTile", set.Tile);
            if (plain) Put("WidgetEnabled", false);

            var start = StartDesign.Presets.First(x => x.Key == set.Start).Design;
            Put("StartMenuStyle", !start.IsWindows);
            if (!start.IsWindows) Put("StartMenuDesign", start.ToString());

            if (set.Style.Length > 0) { Put("Style", set.Style); Put("StyleAuto", false); Put("Accent", "style"); Put("StyleWindows", true); }
            else if (plain) Put("StyleWindows", false);

            var own = s.DeskEnabled && !plain ? s.DeskItems.Where(Personal.Contains).ToList() : new List<string>();
            var desk = set.Desk.Where(k => k != "weather" || s.WeatherLat != null || s.DeskEnabled && s.DeskItems.Contains(k)).Concat(own).Distinct().ToList();
            Put("DeskEnabled", desk.Count > 0);
            if (desk.Count > 0) { Put("DeskItems", desk); Put("DeskOpacity", 90); }

            Put("FlyoutEnabled", set.Flyout);
            if (set.Flyout) { Put("FlyoutAnim", set.Anim); Put("FlyoutColor", "style"); Put("FlyoutPosition", "bottom"); }
            return p;
        }

        /// <summary>Bez ustawień z wyłączonych części. Ustawienia spoza części (okno Watted) są tylko w zapisanych wyglądach i przechodzą zawsze.</summary>
        public static LookProfile Only(LookProfile p, IReadOnlyCollection<string> parts)
        {
            var skip = Parts.Where(x => !parts.Contains(x.Key)).SelectMany(x => x.Settings).ToHashSet();
            return new LookProfile { Name = p.Name, Created = p.Created, Values = p.Values.Where(v => !skip.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value) };
        }

        /// <summary>Wszystko, co ustawia zestaw, już tak jest (tapeta się nie liczy).</summary>
        public static bool IsOn(LookSet set, AppSettings s)
        {
            var changes = LookProfiles.Diff(Build(set, s), s);
            // dwa układy menu Start o innym zapisie mogą znaczyć to samo
            return changes.All(c => c.Key == "StartMenuDesign" && StartDesign.Parse(c.Value as string).Equals(StartDesign.Parse(s.StartMenuLook)) || c.Key == "DeskItems" && c.Value is List<string> l && l.ToHashSet().SetEquals(s.DeskItems));
        }
    }
}
