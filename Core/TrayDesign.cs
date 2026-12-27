using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Watted.Core
{
    /// <summary>Pozycje zasobnika Watted. Apps: ikony aplikacji Windows, z ich menu i strzałką - zostają prawdziwe.</summary>
    public enum TrayItem { Event, Speed, Ping, Apps, Network, Volume, Battery, Clock, Bell }

    /// <summary>Co obok godziny: data, dzień tygodnia z datą albo nic.</summary>
    public enum TrayDate { Date, Weekday, None }

    /// <summary>
    /// Zasobnik i zegar na pasku zadań: czy rysuje je Watted, co po kolei pokazują i jak wygląda zegar.
    /// W ustawieniach to jeden krótki tekst.
    /// </summary>
    public sealed record TrayDesign
    {
        /// <summary>Kolejność z pudełka, od lewej. Nowo włączona pozycja trafia na swoje miejsce w tej kolejności.</summary>
        public static readonly TrayItem[] Natural = Enum.GetValues<TrayItem>();

        private static readonly TrayItem[] Usual = { TrayItem.Apps, TrayItem.Network, TrayItem.Volume, TrayItem.Battery, TrayItem.Clock };

        public static readonly TrayDesign Default = new();

        private readonly TrayItem[] _items = Usual;

        /// <summary>Zegar i ikony systemu Watted zamiast tych z Windows.</summary>
        public bool Own { get; init; }
        /// <summary>Widoczne pozycje, od lewej do prawej. Zegar jest zawsze.</summary>
        public IReadOnlyList<TrayItem> Items { get => _items; init => _items = Arrange(value); }
        /// <summary>Procent obok ikony baterii.</summary>
        public bool Percent { get; init; }
        public TrayDate Date { get; init; }
        /// <summary>Godzina i data w jednej linii; inaczej data pod godziną, jak w Windows.</summary>
        public bool OneLine { get; init; }
        /// <summary>Kliknięcie otwiera panele Watted, inaczej panele Windows.</summary>
        public bool Panels { get; init; } = true;

        /// <summary>
        /// Paski, na których zegar stoi w innym miejscu niż w Windows. Panele Windows otwierają się zawsze w rogu ekranu, daleko
        /// od niego, więc zegar, ikony systemu i ich panele są tam z Watted.
        /// </summary>
        public static bool Needed(string shape) => shape is "dock" or "pill" or "floating";

        public bool Has(TrayItem i) => _items.Contains(i);

        /// <summary>Bez zegara zostałby pasek, z którego nie da się odczytać godziny.</summary>
        public static bool CanHide(TrayItem i) => i != TrayItem.Clock;

        public TrayDesign Toggle(TrayItem i)
        {
            if (Has(i)) return CanHide(i) ? this with { Items = _items.Where(x => x != i).ToList() } : this;
            // na swoje miejsce: przed pierwszą pozycją, która naturalnie stoi dalej w prawo
            var list = _items.ToList();
            int at = list.FindIndex(x => x > i);
            list.Insert(at < 0 ? list.Count : at, i);
            return this with { Items = list };
        }

        /// <summary>Pozycja przeniesiona na podane miejsce w kolejności.</summary>
        public TrayDesign Move(TrayItem i, int to)
        {
            if (!Has(i)) return this;
            var list = _items.Where(x => x != i).ToList();
            list.Insert(Math.Clamp(to, 0, list.Count), i);
            return this with { Items = list };
        }

        private static TrayItem[] Arrange(IEnumerable<TrayItem> value)
        {
            var list = value.Where(i => Enum.IsDefined(i)).Distinct().ToList();
            if (!list.Contains(TrayItem.Clock)) list.Add(TrayItem.Clock);
            return list.ToArray();
        }

        public static bool IsSystem(TrayItem i) => i is TrayItem.Network or TrayItem.Volume or TrayItem.Battery;

        /// <summary>Co stoi na lewo od ikon aplikacji, a co na miejscu ikon systemu i zegara Windows. Bez ikon aplikacji - wszystko razem.</summary>
        public (IReadOnlyList<TrayItem> Left, IReadOnlyList<TrayItem> Right) Split()
        {
            int at = Array.IndexOf(_items, TrayItem.Apps);
            return at < 0 ? (Array.Empty<TrayItem>(), _items) : (_items[..at], _items[(at + 1)..]);
        }

        // ------------------------------------------------------------------ zapis

        public override string ToString()
        {
            var p = new List<string>();
            if (Own) p.Add("own=1");
            if (!_items.SequenceEqual(Usual)) p.Add("items=" + string.Join(",", _items.Select(i => i.ToString().ToLowerInvariant())));
            if (Percent) p.Add("percent=1");
            if (Date != TrayDate.Date) p.Add("date=" + Date.ToString().ToLowerInvariant());
            if (OneLine) p.Add("line=1");
            if (!Panels) p.Add("panels=0");
            return string.Join(";", p);
        }

        /// <summary>Tekst z ustawień; nieznane i błędne części są pomijane.</summary>
        public static TrayDesign Parse(string? text)
        {
            var d = Default;
            foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                string v = part[(eq + 1)..];
                d = part[..eq] switch
                {
                    "own" => d with { Own = v == "1" },
                    "items" => d with { Items = Read(v).ToList() },
                    "percent" => d with { Percent = v == "1" },
                    "date" when Enum.TryParse<TrayDate>(v, true, out var date) && Enum.IsDefined(date) => d with { Date = date },
                    "line" => d with { OneLine = v == "1" },
                    "panels" => d with { Panels = v != "0" },
                    _ => d,
                };
            }
            return d;
        }

        private static IEnumerable<TrayItem> Read(string v)
        {
            foreach (var name in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Enum.TryParse<TrayItem>(name, true, out var i) && Enum.IsDefined(i) && !char.IsDigit(name[0])) yield return i;
        }

        public bool Equals(TrayDesign? o) => o != null && Own == o.Own && _items.SequenceEqual(o._items) && Percent == o.Percent && Date == o.Date
                                             && OneLine == o.OneLine && Panels == o.Panels;

        public override int GetHashCode() => ToString().GetHashCode();

        // ------------------------------------------------------------------ ustawienia sprzed 4.3.2

        /// <summary>Do 4.3.1 dok miał osobną opcję na każdą pozycję.</summary>
        public static readonly string[] OldKeys =
        {
            "DockShowOverflow", "DockShowNetwork", "DockShowVolume", "DockShowBattery", "DockBatteryPercent", "DockClockDate", "DockClockOneLine", "DockPanels",
        };

        public static TrayDesign FromDock(IReadOnlyDictionary<string, JsonElement> old)
        {
            bool On(string key, bool normal) => old.TryGetValue(key, out var e) ? e.ValueKind == JsonValueKind.True : normal;
            var items = new List<TrayItem>();
            if (On("DockShowOverflow", true)) items.Add(TrayItem.Apps);
            if (On("DockShowNetwork", true)) items.Add(TrayItem.Network);
            if (On("DockShowVolume", true)) items.Add(TrayItem.Volume);
            if (On("DockShowBattery", true)) items.Add(TrayItem.Battery);
            items.Add(TrayItem.Clock);
            string date = old.TryGetValue("DockClockDate", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            return new TrayDesign
            {
                Items = items,
                Percent = On("DockBatteryPercent", false),
                Date = date == "weekday" ? TrayDate.Weekday : date == "none" ? TrayDate.None : TrayDate.Date,
                OneLine = On("DockClockOneLine", true),
                Panels = On("DockPanels", true),
            };
        }
    }
}
