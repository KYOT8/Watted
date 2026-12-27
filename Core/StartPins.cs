using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Watted.Core
{
    /// <summary>Lista przypiętych aplikacji w zapisie Windows (Export-StartLayout).</summary>
    public static class StartPins
    {
        /// <summary>Pozycja z Export-StartLayout: ścieżki powłoki (kilka w folderze) i nazwa folderu.</summary>
        public sealed record Entry(string Name, IReadOnlyList<string> Paths);

        public static List<Entry> Parse(string json)
        {
            var list = new List<Entry>();
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("pinnedList", out var pins) && pins.ValueKind == JsonValueKind.Array)
                foreach (var item in pins.EnumerateArray())
                {
                    string name = "";
                    var paths = new List<string>();
                    Read(item, paths, ref name, 0);
                    if (paths.Count > 0) list.Add(new Entry(paths.Count > 1 ? name : "", paths));
                }
            return list;
        }

        private static void Read(JsonElement e, List<string> paths, ref string name, int depth)
        {
            if (depth > 4 || paths.Count >= 4) return;
            if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Read(x, paths, ref name, depth + 1); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            foreach (var p in e.EnumerateObject())
            {
                string text = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : "";
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Read(p.Value, paths, ref name, depth + 1);
                else if (text.Length == 0 || paths.Count >= 4) continue;
                else if (p.NameEquals("packagedAppId") || p.NameEquals("desktopAppId")) paths.Add(@"shell:AppsFolder\" + text);
                else if (p.NameEquals("desktopAppLink")) paths.Add(Environment.ExpandEnvironmentVariables(text));
                else if (p.NameEquals("name") || p.NameEquals("displayName")) name = text;
            }
        }
    }
}
