using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watted.Core
{
    /// <summary>Zapisany wygląd: motyw i wygląd Watted, pasek zadań, widżet, dok, nakładka i ikona Start.</summary>
    public sealed class LookProfile
    {
        public string Name { get; set; } = "";
        public DateTime Created { get; set; } = DateTime.Now;
        public Dictionary<string, JsonElement> Values { get; set; } = new();
    }

    /// <summary>
    /// Profile wyglądu: zapis obecnego wyglądu pod nazwą, szybkie przełączanie, eksport do pliku i import.
    /// Do profilu trafiają tylko ustawienia z listy <see cref="Keys"/> - bez powiadomień, reguł, historii,
    /// ustawień Windows i czegokolwiek o komputerze. Import przyjmuje tylko te klucze.
    /// </summary>
    public static class LookProfiles
    {
        public const string FileExtension = ".wattedlook";
        private const string Marker = "watted-look";

        public static readonly string[] Keys =
        {
            // Watted
            "Style", "StyleAuto", "StyleWindows", "Accent", "Backdrop", "Corners", "Density", "SidebarCompact", "UiScale", "UiAnimations", "UiSplash",
            "StartPage", "ChartMinutes", "AutoDark", "AutoDarkFrom", "AutoDarkTo",
            // zasobnik i widżet
            "TrayValue", "TrayStyle",
            "WidgetEnabled", "WidgetItems", "WidgetOrder", "WidgetLayout", "WidgetFontSize", "WidgetBold", "WidgetColor",
            "WidgetLabels", "WidgetSeparator", "WidgetBackground", "WidgetOpacity", "WidgetAnchor",
            // pasek zadań, dok, ikona Start
            "TbShape", "TbRadius", "TbMargin", "TbTray", "TbAllMonitors", "TrayLook",
            "StartIcon", "StartIconTile", "StartIconLetter", "StartIconPath", "StartMenuDesign", "StartMenuStyle",
            // nakładka (bez położenia - na innym ekranie mogłaby wylądować poza nim)
            "OverlayEnabled", "OverlayOpacity", "OverlayFontSize", "OverlayLocked", "OverlayTemps", "OverlayLoads", "OverlayBattery",
            // widżety na pulpicie i pasek głośności (bez położenia i bez miasta)
            "DeskEnabled", "DeskItems", "DeskScale", "DeskOpacity", "FlyoutEnabled", "FlyoutPosition", "FlyoutMusic", "FlyoutColor", "FlyoutCover", "FlyoutAnim", "FlyoutStay",
        };

        private static PropertyInfo? Prop(string key) =>
            Keys.Contains(key) ? typeof(AppSettings).GetProperty(key, BindingFlags.Public | BindingFlags.Instance) : null;

        public static LookProfile Capture(AppSettings s, string name)
        {
            var p = new LookProfile { Name = name.Trim(), Created = DateTime.Now };
            foreach (var key in Keys)
            {
                var prop = Prop(key);
                if (prop == null) continue;
                p.Values[key] = JsonSerializer.SerializeToElement(prop.GetValue(s), prop.PropertyType);
            }
            return p;
        }

        /// <summary>Wartości profilu, które różnią się od obecnych (klucz → nowa wartość w typie ustawienia).</summary>
        public static List<(string Key, object? Value)> Diff(LookProfile p, AppSettings s)
        {
            UpgradeTheme(p.Values);
            UpgradeTray(p.Values);
            var list = new List<(string, object?)>();
            foreach (var (key, el) in p.Values)
            {
                var prop = Prop(key);
                if (prop == null) continue;
                object? value;
                try { value = el.Deserialize(prop.PropertyType); }
                catch { continue; }
                if (value == null && prop.PropertyType.IsValueType && Nullable.GetUnderlyingType(prop.PropertyType) == null) continue;
                string now = JsonSerializer.Serialize(prop.GetValue(s), prop.PropertyType);
                string then = JsonSerializer.Serialize(value, prop.PropertyType);
                if (now != then) list.Add((key, value));
            }
            return list;
        }

        /// <summary>Profil sprzed 3.9 ma motyw zamiast stylu - dostaje odpowiadający mu styl.</summary>
        private static void UpgradeTheme(Dictionary<string, JsonElement> values)
        {
            if (!values.TryGetValue("Theme", out var t)) return;
            if (!values.ContainsKey("Style") && t.ValueKind == JsonValueKind.String)
            {
                var (style, auto) = AppSettings.FromTheme(t.GetString() ?? "");
                values["Style"] = JsonSerializer.SerializeToElement(style);
                values["StyleAuto"] = JsonSerializer.SerializeToElement(auto);
                if (values.TryGetValue("Accent", out var a) && a.ValueKind == JsonValueKind.String && a.GetString() == "amber")
                    values["Accent"] = JsonSerializer.SerializeToElement("style");
            }
            values.Remove("Theme");
        }

        /// <summary>Profil sprzed 4.3.2 ma osobne opcje zasobnika doku.</summary>
        private static void UpgradeTray(Dictionary<string, JsonElement> values)
        {
            if (!TrayDesign.OldKeys.Any(values.ContainsKey)) return;
            // dok miał wtedy zawsze zasobnik Watted
            bool dock = values.TryGetValue("TbShape", out var shape) && shape.ValueKind == JsonValueKind.String && shape.GetString() == "dock";
            if (!values.ContainsKey("TrayLook")) values["TrayLook"] = JsonSerializer.SerializeToElement((TrayDesign.FromDock(values) with { Own = dock }).ToString());
            foreach (var k in TrayDesign.OldKeys) values.Remove(k);
        }

        public static void SetDirect(AppSettings s, string key, object? value) => Prop(key)?.SetValue(s, value);

        public static string Export(LookProfile p)
        {
            var root = new JsonObject
            {
                ["format"] = Marker,
                ["app"] = "Watted " + UpdateChecker.Current.ToString(3),
                ["name"] = p.Name,
                ["created"] = p.Created.ToString("s"),
            };
            var values = new JsonObject();
            foreach (var (k, v) in p.Values.Where(kv => Keys.Contains(kv.Key)))
                values[k] = JsonNode.Parse(v.GetRawText());
            root["values"] = values;
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>Profil z pliku albo null (zły format). Nieznane klucze są pomijane.</summary>
        public static LookProfile? Import(string json, string fallbackName)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("format", out var f) || f.GetString() != Marker) return null;
                if (!root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object) return null;
                var p = new LookProfile
                {
                    Name = root.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } nm ? Trim(nm) : fallbackName,
                    Created = DateTime.Now,
                };
                foreach (var v in values.EnumerateObject())
                {
                    var prop = Prop(v.Name);
                    if (v.Name == "Theme" && v.Value.ValueKind == JsonValueKind.String || TrayDesign.OldKeys.Contains(v.Name)) p.Values[v.Name] = v.Value.Clone();
                    if (prop == null) continue;
                    try
                    {
                        _ = v.Value.Deserialize(prop.PropertyType);   // sprawdzenie typu
                        p.Values[v.Name] = v.Value.Clone();
                    }
                    catch { /* zła wartość - pomijamy */ }
                }
                UpgradeTheme(p.Values);
                UpgradeTray(p.Values);
                return p.Values.Count > 0 ? p : null;
            }
            catch { return null; }
        }

        public static string Trim(string name)
        {
            name = name.Trim();
            return name.Length > 40 ? name[..40] : name;
        }
    }
}
