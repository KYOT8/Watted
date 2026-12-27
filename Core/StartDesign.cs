using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Watted.Core
{
    /// <summary>Części menu Start, które można przestawiać i ukrywać.</summary>
    public enum StartBlock { Search, Pinned, Recommended, All, Bar }

    /// <summary>Miejsce menu na ekranie. Windows: tam, gdzie ikony paska zadań.</summary>
    public enum StartPlace { Windows, Left, Center, Right, Middle }

    /// <summary>
    /// Układ menu Start z edytora: kolejność i widoczność części, rozmiar, miejsce, tło i kafelki.
    /// W ustawieniach to jeden krótki tekst. Układ równy <see cref="Windows"/> znaczy, że Watted menu nie dotyka.
    ///
    /// Zasady kolejności: przypięte, polecane i wszystkie aplikacje przewijają się razem, więc stoją obok siebie,
    /// a wszystkie aplikacje zawsze na końcu. Wyszukiwarka i dolny pasek stoją nad nimi albo pod nimi.
    /// </summary>
    public sealed record StartDesign
    {
        public const int MinColumns = 5, MaxColumns = 14, MinHeight = 380, WindowsHeight = 866, MaxRadius = 32;
        /// <summary>Odstęp okienka od krawędzi ekranu i paska zadań.</summary>
        public const int Gap = 12;
        public const string WindowsBack = "windows", StyleBack = "";
        public static readonly int[] Icons = { 24, 32, 40, 48 };

        private static readonly StartBlock[] Natural = { StartBlock.Search, StartBlock.Pinned, StartBlock.Recommended, StartBlock.All, StartBlock.Bar };

        /// <summary>Menu Start prosto z Windows.</summary>
        public static readonly StartDesign Windows = new();

        private readonly StartBlock[] _order = Natural;
        public IReadOnlyList<StartBlock> Order { get => _order; init => _order = Arrange(value); }
        /// <summary>Ukryte części (bity według <see cref="StartBlock"/>).</summary>
        public int HiddenMask { get; init; }
        public int Columns { get; init; } = 8;
        /// <summary>Wysokość okienka; 0 - taka jak w Windows.</summary>
        public int Height { get; init; }
        public StartPlace Place { get; init; }
        public int Radius { get; init; } = 8;
        /// <summary>"windows", pusty tekst (styl Watted) albo kolor #RRGGBB.</summary>
        public string Back { get; init; } = WindowsBack;
        /// <summary>Krycie tła w procentach; poniżej 100 widać rozmyty pulpit.</summary>
        public int Opacity { get; init; } = 100;
        public int Icon { get; init; } = 32;
        public bool Names { get; init; } = true;
        public bool Plates { get; init; }
        /// <summary>Okno wyszukiwania zostaje z wyglądem Windows.</summary>
        public bool PlainSearch { get; init; }

        /// <summary>Tło albo rogi inne niż w Windows - to, co menu Start ma wspólnego z oknem wyszukiwania.</summary>
        public bool HasLook => Back != WindowsBack || Radius != Windows.Radius;
        public bool StylesSearch => HasLook && !PlainSearch;

        public bool IsWindows => Equals(Windows);
        public bool Hidden(StartBlock b) => (HiddenMask & 1 << (int)b) != 0;
        public bool Shown(StartBlock b) => !Hidden(b);
        public static bool Scrolls(StartBlock b) => b is StartBlock.Pinned or StartBlock.Recommended or StartBlock.All;

        /// <summary>Szerokość okienka: menu układa przypięte aplikacje co 96.</summary>
        public int Width => WidthOf(Columns);
        public static int WidthOf(int columns) => columns * 96 + 66;

        /// <summary>Kategorie w rzędzie na liście wszystkich aplikacji.</summary>
        public int Categories => Math.Max(1, (Width - 2 - 2 * 32 + 27) / 183);

        // ------------------------------------------------------------------ zmiany

        /// <summary>Ostatniej części z aplikacjami nie da się ukryć - zostałoby puste okienko.</summary>
        public bool CanHide(StartBlock b) => Shown(b) && (!Scrolls(b) || Natural.Count(x => Scrolls(x) && Shown(x)) > 1);

        public StartDesign Hide(StartBlock b) => CanHide(b) ? this with { HiddenMask = HiddenMask | 1 << (int)b } : this;
        public StartDesign Show(StartBlock b) => this with { HiddenMask = HiddenMask & ~(1 << (int)b) };

        /// <summary>
        /// Układy, w których część <paramref name="b"/> stoi w innym dozwolonym miejscu, od góry do dołu - razem z obecnym.
        /// Liczą się tylko widoczne sąsiedztwa: dwa układy różniące się miejscem ukrytej części to ten sam wybór.
        /// </summary>
        public List<StartDesign> Moves(StartBlock b)
        {
            var list = new List<StartDesign>();
            var seen = new HashSet<string>();
            var rest = _order.Where(x => x != b).ToList();
            for (int i = 0; i <= rest.Count; i++)
            {
                var order = rest.ToList();
                order.Insert(i, b);
                if (!Valid(order)) continue;
                var d = this with { Order = order };
                if (seen.Add(string.Join(",", order.Where(Shown)))) list.Add(d);
            }
            // obecny układ zamiast jego odpowiednika z przestawioną ukrytą częścią
            string now = string.Join(",", _order.Where(Shown));
            int at = list.FindIndex(d => string.Join(",", d.Order.Where(Shown)) == now);
            if (at >= 0) list[at] = this;
            return list;
        }

        /// <summary>O jedno miejsce wyżej albo niżej (strzałki na klawiaturze).</summary>
        public StartDesign Step(StartBlock b, int by)
        {
            var moves = Moves(b);
            int at = moves.IndexOf(this);
            return at < 0 ? this : moves[Math.Clamp(at + by, 0, moves.Count - 1)];
        }

        private static bool Valid(IReadOnlyList<StartBlock> order)
        {
            int first = -1, last = -1;
            for (int i = 0; i < order.Count; i++)
                if (Scrolls(order[i])) { if (first < 0) first = i; last = i; }
            return last - first == 2 && order[last] == StartBlock.All;
        }

        /// <summary>Dowolna lista doprowadzona do dozwolonej kolejności.</summary>
        private static StartBlock[] Arrange(IEnumerable<StartBlock> value)
        {
            var all = value.Where(b => Enum.IsDefined(b)).Distinct().ToList();
            all.AddRange(Natural.Where(b => !all.Contains(b)));
            if (Valid(all)) return all.ToArray();
            int cut = all.FindIndex(Scrolls);
            var scroll = all.Where(b => Scrolls(b) && b != StartBlock.All).Append(StartBlock.All);
            return all.Take(cut).Concat(scroll).Concat(all.Skip(cut).Where(b => !Scrolls(b))).ToArray();
        }

        // ------------------------------------------------------------------ zapis

        public override string ToString()
        {
            var w = Windows;
            var p = new List<string>();
            if (!_order.SequenceEqual(w._order)) p.Add("order=" + string.Join(",", _order.Select(Name)));
            if (HiddenMask != 0) p.Add("hide=" + string.Join(",", Natural.Where(Hidden).Select(Name)));
            void Int(string key, int value, int normal) { if (value != normal) p.Add(key + "=" + value.ToString(CultureInfo.InvariantCulture)); }
            Int("columns", Columns, w.Columns);
            Int("height", Height, w.Height);
            if (Place != w.Place) p.Add("place=" + Place.ToString().ToLowerInvariant());
            Int("radius", Radius, w.Radius);
            if (Back != w.Back) p.Add("back=" + (Back.Length == 0 ? "style" : Back));
            Int("opacity", Opacity, w.Opacity);
            Int("icon", Icon, w.Icon);
            if (!Names) p.Add("names=0");
            if (Plates) p.Add("plates=1");
            if (HasLook && PlainSearch) p.Add("search=0");
            return string.Join(";", p);
        }

        /// <summary>Tekst z ustawień; nieznane i błędne części są pomijane.</summary>
        public static StartDesign Parse(string? text)
        {
            var d = Windows;
            foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                string key = part[..eq], v = part[(eq + 1)..];
                bool number = int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n);
                d = key switch
                {
                    "order" => d with { Order = Blocks(v).ToArray() },
                    "hide" => Blocks(v).Aggregate(d, (x, b) => x.Hide(b)),
                    "columns" when number => d with { Columns = Math.Clamp(n, MinColumns, MaxColumns) },
                    "height" when number => d with { Height = n <= 0 ? 0 : Math.Clamp(n, MinHeight, 4000) },
                    "place" when Enum.TryParse<StartPlace>(v, true, out var place) && Enum.IsDefined(place) => d with { Place = place },
                    "radius" when number => d with { Radius = Math.Clamp(n, 0, MaxRadius) },
                    "back" => d with { Back = v == "style" ? StyleBack : IsColor(v) ? v.ToUpperInvariant() : WindowsBack },
                    "opacity" when number => d with { Opacity = Math.Clamp(n, 20, 100) },
                    "icon" when number => d with { Icon = Icons.MinBy(i => Math.Abs(i - n)) },
                    "names" => d with { Names = v != "0" },
                    "plates" => d with { Plates = v == "1" },
                    "search" => d with { PlainSearch = v == "0" },
                    _ => d,
                };
            }
            return d;
        }

        private static IEnumerable<StartBlock> Blocks(string v)
        {
            foreach (var name in v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (Enum.TryParse<StartBlock>(name, true, out var b) && Enum.IsDefined(b)) yield return b;
        }

        private static string Name(StartBlock b) => b.ToString().ToLowerInvariant();

        public static bool IsColor(string v) => v.Length == 7 && v[0] == '#' && v.Skip(1).All(Uri.IsHexDigit);

        public bool Equals(StartDesign? o) => o != null && _order.SequenceEqual(o._order) && HiddenMask == o.HiddenMask && Columns == o.Columns && Height == o.Height
            && Place == o.Place && Radius == o.Radius && Back == o.Back && Opacity == o.Opacity && Icon == o.Icon && Names == o.Names && Plates == o.Plates
            && StylesSearch == o.StylesSearch;

        public override int GetHashCode() => ToString().GetHashCode();

        // ------------------------------------------------------------------ gotowe układy

        /// <summary>Punkt wyjścia do własnych zmian; nazwa to klucz tekstu "Start_" + Key.</summary>
        public static readonly IReadOnlyList<(string Key, StartDesign Design)> Presets = new[]
        {
            ("windows", Windows),
            ("watted", Parse("columns=7;height=780;radius=20;back=style;icon=40;plates=1")),
            ("compact", Parse("order=pinned,recommended,all,search,bar;hide=recommended,all;columns=6;height=460;radius=20;back=style;icon=40")),
            ("wide", Parse("hide=recommended;columns=12;height=720;place=middle;radius=24;back=style;opacity=70;icon=48")),
            ("classic", Parse("order=pinned,recommended,all,bar,search;hide=recommended;columns=5;height=820;place=left;radius=12;back=style")),
        };
    }
}
