using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Watted.Core
{
    /// <summary>Wydarzenie w czasie tego komputera. Całodniowe: od początku pierwszego dnia do początku dnia po ostatnim.</summary>
    /// <param name="Source">Który z podłączonych kalendarzy.</param>
    public sealed record CalEvent(string Title, DateTime Start, DateTime End, bool AllDay, string Place, int Source)
    {
        /// <summary>Czy trwa choć chwilę tego dnia.</summary>
        public bool On(DateTime day) => Start < day.Date.AddDays(1) && (End > day.Date || Start == End && Start >= day.Date);
    }

    /// <summary>
    /// Kalendarz w formacie iCalendar (RFC 5545), taki jaki oddają Kalendarz Google, Outlook i iCloud: wydarzenia, powtórzenia
    /// z wyjątkami i strefy czasowe. Bez przypomnień, uczestników i zadań - Watted tylko pokazuje, co i kiedy jest.
    /// </summary>
    public sealed class IcsCalendar
    {
        private const int MaxSteps = 200_000;

        public string Name { get; private set; } = "";
        public int Count => _events.Count;

        private readonly List<Item> _events = new();
        private readonly Dictionary<string, Zone> _zones = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Pojedyncze zmienione wystąpienia: seria i chwila, w której wystąpienie stało pierwotnie.</summary>
        private readonly HashSet<(string Uid, DateTime At)> _moved = new();
        private readonly TimeZoneInfo _local;

        private IcsCalendar(TimeZoneInfo local) => _local = local;

        private enum Kind { Date, Utc, Wall }

        /// <summary>Chwila tak, jak stoi w pliku: godzina na zegarze w podanej strefie.</summary>
        private readonly record struct Moment(DateTime Wall, Kind Kind, string Zone);

        private sealed class Item
        {
            public string Uid = "", Title = "", Place = "";
            public Moment Start;
            public Moment? End, Recurrence;
            public TimeSpan? Length;
            public Rule? Rule;
            public readonly List<Moment> Extra = new(), Except = new();
            public bool Cancelled, OutlookDay;
        }

        // ================================================================== odczyt pliku

        /// <summary>Null, gdy to nie jest kalendarz.</summary>
        public static IcsCalendar? Parse(string text, TimeZoneInfo? local = null)
        {
            var cal = new IcsCalendar(local ?? TimeZoneInfo.Local);
            var stack = new List<string>();
            Item? item = null;
            ZoneBuilder? zone = null;
            bool any = false;
            foreach (string line in Lines(text))
            {
                if (!Split(line, out string name, out var args, out string value)) continue;
                if (name == "BEGIN")
                {
                    string what = value.Trim().ToUpperInvariant();
                    any |= what == "VCALENDAR";
                    if (!any) return null;
                    stack.Add(what);
                    if (what == "VEVENT") item = new Item();
                    else if (what == "VTIMEZONE") zone = new ZoneBuilder();
                    else if (what is "STANDARD" or "DAYLIGHT") zone?.Begin();
                    continue;
                }
                if (name == "END")
                {
                    string what = value.Trim().ToUpperInvariant();
                    int at = stack.LastIndexOf(what);
                    if (at >= 0) stack.RemoveRange(at, stack.Count - at);
                    if (what == "VEVENT" && item != null) { cal.Add(item); item = null; }
                    else if (what == "VTIMEZONE" && zone != null)
                    {
                        if (zone.Build() is { } z) cal._zones.TryAdd(zone.Id, z);
                        zone = null;
                    }
                    continue;
                }
                switch (stack.Count > 0 ? stack[^1] : "")
                {
                    case "VCALENDAR" when name == "X-WR-CALNAME": cal.Name = Plain(value); break;
                    case "VTIMEZONE" when name == "TZID" && zone != null: zone.Id = value.Trim(); break;
                    case "STANDARD" or "DAYLIGHT": zone?.Read(name, value); break;
                    case "VEVENT" when item != null: Read(item, name, args, value); break;
                }
            }
            return any ? cal : null;
        }

        private void Add(Item e)
        {
            if (e.Start.Wall == default) return;
            if (e.Recurrence is { } r) _moved.Add((e.Uid, Utc(r)));
            if (!e.Cancelled) _events.Add(e);
        }

        private static void Read(Item e, string name, Dictionary<string, string>? args, string value)
        {
            switch (name)
            {
                case "UID": e.Uid = value.Trim(); break;
                case "SUMMARY": e.Title = Plain(value); break;
                case "LOCATION": e.Place = Plain(value); break;
                case "DTSTART": if (Time(value, args) is { } s) e.Start = s; break;
                case "DTEND": e.End = Time(value, args); break;
                case "DURATION": e.Length = Duration(value); break;
                case "RRULE": e.Rule ??= Rule.Parse(value); break;
                case "RDATE": Times(e.Extra, value, args); break;
                case "EXDATE": Times(e.Except, value, args); break;
                case "RECURRENCE-ID": e.Recurrence = Time(value, args); break;
                case "STATUS": e.Cancelled = value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "X-MICROSOFT-CDO-ALLDAYEVENT": e.OutlookDay = value.Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
            }
        }

        private static void Times(List<Moment> to, string value, Dictionary<string, string>? args)
        {
            foreach (var part in value.Split(',')) if (Time(part.Split('/')[0], args) is { } t) to.Add(t);
        }

        /// <summary>Długie linie są łamane; dalszy ciąg zaczyna się od spacji albo tabulatora.</summary>
        private static IEnumerable<string> Lines(string text)
        {
            var sb = new StringBuilder();
            int i = 0;
            if (text.Length > 0 && text[0] == '\uFEFF') i = 1;
            while (i < text.Length)
            {
                int end = text.IndexOf('\n', i);
                if (end < 0) end = text.Length;
                int stop = end > i && text[end - 1] == '\r' ? end - 1 : end;
                if (stop > i && text[i] is ' ' or '\t') sb.Append(text, i + 1, stop - i - 1);
                else
                {
                    if (sb.Length > 0) yield return sb.ToString();
                    sb.Clear().Append(text, i, stop - i);
                }
                i = end + 1;
            }
            if (sb.Length > 0) yield return sb.ToString();
        }

        /// <summary>NAZWA;PARAMETR=x;INNY="a:b":wartość</summary>
        private static bool Split(string line, out string name, out Dictionary<string, string>? args, out string value)
        {
            name = value = "";
            args = null;
            bool quoted = false;
            int colon = -1, first = -1;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') quoted = !quoted;
                else if (!quoted && c == ':') { colon = i; break; }
                else if (!quoted && c == ';' && first < 0) first = i;
            }
            if (colon <= 0) return false;
            name = line[..(first < 0 ? colon : first)].Trim().ToUpperInvariant();
            value = line[(colon + 1)..];
            for (int i = first; i >= 0 && i < colon;)
            {
                int next = i + 1;
                quoted = false;
                while (next < colon && (quoted || line[next] != ';')) { if (line[next] == '"') quoted = !quoted; next++; }
                string p = line[(i + 1)..next];
                int eq = p.IndexOf('=');
                if (eq > 0) (args ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))[p[..eq].Trim()] = p[(eq + 1)..].Trim().Trim('"');
                i = next;
            }
            return true;
        }

        private static string Plain(string v)
        {
            if (v.IndexOf('\\') < 0) return v.Trim();
            var sb = new StringBuilder(v.Length);
            for (int i = 0; i < v.Length; i++)
            {
                if (v[i] != '\\' || i + 1 >= v.Length) { sb.Append(v[i]); continue; }
                char c = v[++i];
                sb.Append(c is 'n' or 'N' ? '\n' : c);
            }
            return sb.ToString().Trim();
        }

        private static Moment? Time(string value, Dictionary<string, string>? args)
        {
            string v = value.Trim();
            bool utc = v.EndsWith('Z');
            if (utc) v = v[..^1];
            var c = CultureInfo.InvariantCulture;
            if (v.Length == 8 && DateTime.TryParseExact(v, "yyyyMMdd", c, DateTimeStyles.None, out var d)) return new Moment(d, Kind.Date, "");
            if (!DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", c, DateTimeStyles.None, out d) &&
                !DateTime.TryParseExact(v, "yyyyMMdd'T'HHmm", c, DateTimeStyles.None, out d)) return null;
            return utc ? new Moment(d, Kind.Utc, "") : new Moment(d, Kind.Wall, args != null && args.TryGetValue("TZID", out var z) ? z : "");
        }

        /// <summary>P1DT2H30M, PT45M, P2W</summary>
        internal static TimeSpan? Duration(string value)
        {
            string v = value.Trim().ToUpperInvariant();
            bool minus = v.StartsWith('-');
            v = v.TrimStart('+', '-');
            if (!v.StartsWith('P')) return null;
            double seconds = 0;
            int n = 0;
            bool digits = false;
            foreach (char c in v.AsSpan(1))
            {
                if (char.IsAsciiDigit(c)) { if (n > 10_000_000) return null; n = n * 10 + (c - '0'); digits = true; continue; }
                if (c == 'T' && !digits) continue;
                int unit = c switch { 'W' => 604800, 'D' => 86400, 'H' => 3600, 'M' => 60, 'S' => 1, _ => 0 };
                if (unit == 0 || !digits) return null;
                seconds += (double)n * unit;
                n = 0;
                digits = false;
            }
            return digits || seconds > 86400.0 * 3660 ? null : TimeSpan.FromSeconds(minus ? -seconds : seconds);
        }

        // ================================================================== strefy czasowe

        /// <summary>Strefa z Windows albo opisana w samym pliku.</summary>
        private sealed class Zone
        {
            public TimeZoneInfo? System;
            public List<(DateTime Wall, TimeSpan Before, TimeSpan After)> Changes = new();

            public DateTime Utc(DateTime wall)
            {
                if (System != null)
                {
                    // godzina, której nie ma (przejście na czas letni): liczy się przesunięcie sprzed zmiany
                    if (System.IsInvalidTime(wall)) return DateTime.SpecifyKind(wall - System.GetUtcOffset(wall.AddHours(-3)), DateTimeKind.Utc);
                    // godzina, która jest dwa razy: pierwsza z nich
                    if (System.IsAmbiguousTime(wall)) return DateTime.SpecifyKind(wall - System.GetAmbiguousTimeOffsets(wall).Max(), DateTimeKind.Utc);
                    return TimeZoneInfo.ConvertTimeToUtc(wall, System);
                }
                int lo = 0, hi = Changes.Count;
                while (lo < hi) { int mid = (lo + hi) / 2; if (Changes[mid].Wall <= wall) lo = mid + 1; else hi = mid; }
                var offset = lo > 0 ? Changes[lo - 1].After : Changes[0].Before;
                if (lo > 0 && Changes[lo - 1] is var last && last.After > last.Before && wall < last.Wall + (last.After - last.Before)) offset = last.Before;
                return DateTime.SpecifyKind(wall - offset, DateTimeKind.Utc);
            }
        }

        /// <summary>Opis strefy z pliku (VTIMEZONE) - na wypadek, gdy Windows nie zna jej nazwy.</summary>
        private sealed class ZoneBuilder
        {
            private sealed class Part { public DateTime Start; public TimeSpan From, To; public Rule? Rule; public List<DateTime> Dates = new(); }
            private readonly List<Part> _parts = new();
            public string Id = "";

            public void Begin() => _parts.Add(new Part());

            public void Read(string name, string value)
            {
                if (_parts.Count == 0) return;
                var p = _parts[^1];
                switch (name)
                {
                    case "DTSTART": if (Time(value, null) is { } t) p.Start = t.Wall; break;
                    case "TZOFFSETFROM": p.From = Offset(value); break;
                    case "TZOFFSETTO": p.To = Offset(value); break;
                    case "RRULE": p.Rule = Rule.Parse(value); break;
                    case "RDATE": foreach (var d in value.Split(',')) if (Time(d, null) is { } r) p.Dates.Add(r.Wall); break;
                }
            }

            private static TimeSpan Offset(string v)
            {
                v = v.Trim();
                int sign = v.StartsWith('-') ? -1 : 1;
                v = v.TrimStart('+', '-');
                return v.Length >= 4 && int.TryParse(v.AsSpan(0, 2), out int h) && int.TryParse(v.AsSpan(2, 2), out int m) && h < 24
                    ? new TimeSpan(sign * h, sign * m, 0) : TimeSpan.Zero;
            }

            public Zone? Build()
            {
                if (Id.Length == 0 || _parts.Count == 0) return null;
                var z = new Zone();
                var last = new DateTime(DateTime.UtcNow.Year + 12, 1, 1);
                foreach (var p in _parts)
                {
                    z.Changes.Add((p.Start, p.From, p.To));
                    foreach (var d in p.Dates) z.Changes.Add((d, p.From, p.To));
                    if (p.Rule == null) continue;
                    foreach (var at in p.Rule.From(p.Start, p.Start, w => w - p.From).Take(3000))
                    {
                        if (at > last) break;
                        z.Changes.Add((at, p.From, p.To));
                    }
                }
                z.Changes = z.Changes.Distinct().OrderBy(c => c.Wall).ToList();
                return z;
            }
        }

        private static readonly Dictionary<string, TimeZoneInfo?> SystemZones = new(StringComparer.OrdinalIgnoreCase);

        private Zone? Find(string id)
        {
            if (id.Length == 0) return null;
            string key = "\n" + id;   // osobno od stref z pliku
            if (_zones.TryGetValue(key, out var z)) return z.System != null || z.Changes.Count > 0 ? z : null;
            TimeZoneInfo? tz;
            lock (SystemZones)
                if (!SystemZones.TryGetValue(id, out tz))
                {
                    // "/citadel.org/20250101_1/Europe/Warsaw" i podobne: prawdziwa nazwa stoi na końcu
                    foreach (var name in new[] { id, string.Join("/", id.Split('/').TakeLast(2)) })
                        if (tz == null) TimeZoneInfo.TryFindSystemTimeZoneById(name, out tz);
                    SystemZones[id] = tz;
                }
            z = tz != null ? new Zone { System = tz } : _zones.TryGetValue(id, out var own) ? own : new Zone();
            _zones[key] = z;
            return z.System != null || z.Changes.Count > 0 ? z : null;
        }

        /// <summary>Chwila w UTC. Same daty nie mają strefy - zostają datą.</summary>
        private DateTime Utc(Moment m) => m.Kind switch
        {
            Kind.Date => DateTime.SpecifyKind(m.Wall, DateTimeKind.Utc),
            Kind.Utc => DateTime.SpecifyKind(m.Wall, DateTimeKind.Utc),
            _ => (Find(m.Zone) ?? _home).Utc(m.Wall),
        };

        private Zone _home => _homeZone ??= new Zone { System = _local };
        private Zone? _homeZone;

        private DateTime Local(DateTime utc) => DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utc, _local), DateTimeKind.Unspecified);

        // ================================================================== wydarzenia w podanym czasie

        /// <summary>Wydarzenia, które choć trochę zachodzą na podany czas, po kolei. Granice w czasie tego komputera.</summary>
        public List<CalEvent> Between(DateTime from, DateTime to, int source = 0)
        {
            var list = new List<CalEvent>();
            foreach (var e in _events)
            {
                bool day = e.Start.Kind == Kind.Date || e.OutlookDay && e.Start.Wall.TimeOfDay == TimeSpan.Zero;
                var length = Length(e, day);
                void Put(Moment at)
                {
                    var utc = Utc(at);
                    if (e.Recurrence == null && _moved.Contains((e.Uid, utc))) return;
                    foreach (var x in e.Except)
                        if (x.Kind == Kind.Date && !day ? x.Wall == at.Wall.Date : Utc(x) == utc) return;
                    DateTime start, end;
                    if (day) { start = at.Wall; end = at.Wall + length; }
                    else { start = Local(utc); end = Local(utc + length); }
                    if (start >= to || end < from || end == from && start != end) return;
                    list.Add(new CalEvent(e.Title, start, end, day, e.Place, source));
                }

                // w strefie wydarzenia bywa już jutro albo jeszcze wczoraj, stąd zapas doby z każdej strony
                var first = from - length - TimeSpan.FromDays(1);
                var last = to.AddDays(1);
                if (e.Rule == null || e.Recurrence != null) Put(e.Start);
                else
                    foreach (var at in e.Rule.From(e.Start.Wall, first, w => Utc(e.Start with { Wall = w })))
                    {
                        if (at >= last) break;
                        if (at >= first) Put(e.Start with { Wall = at });
                    }
                foreach (var x in e.Extra) if (Utc(x) != Utc(e.Start)) Put(day ? x with { Wall = x.Wall.Date } : x);
            }
            return list.Distinct().OrderBy(x => x.Start.Date).ThenByDescending(x => x.AllDay).ThenBy(x => x.Start).ThenBy(x => x.Title, StringComparer.CurrentCulture).ToList();
        }

        private TimeSpan Length(Item e, bool day)
        {
            TimeSpan l;
            if (e.End is { } end) l = day ? end.Wall - e.Start.Wall : Utc(end) - Utc(e.Start);
            else l = e.Length ?? (day ? TimeSpan.FromDays(1) : TimeSpan.Zero);
            if (day && l < TimeSpan.FromDays(1)) return TimeSpan.FromDays(1);
            return l < TimeSpan.Zero ? TimeSpan.Zero : l;
        }

        // ================================================================== powtórzenia

        /// <summary>Reguła powtarzania (RRULE).</summary>
        internal sealed class Rule
        {
            private enum Every { Year, Month, Week, Day, Hour, Minute }

            private Every _every;
            private int _interval = 1, _count;
            private Moment? _until;
            private DayOfWeek _weekStart = DayOfWeek.Monday;
            private List<(int Nth, DayOfWeek Day)> _days = new();
            private int[] _months = Array.Empty<int>(), _monthDays = Array.Empty<int>(), _yearDays = Array.Empty<int>(), _weeks = Array.Empty<int>(),
                          _hours = Array.Empty<int>(), _minutes = Array.Empty<int>(), _positions = Array.Empty<int>();

            private static readonly string[] DayNames = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

            public static Rule? Parse(string value)
            {
                var r = new Rule();
                bool known = false;
                foreach (var part in value.Trim().ToUpperInvariant().Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq < 0) continue;
                    string v = part[(eq + 1)..].Trim();
                    int[] Numbers(int min, int max) => v.Split(',').Select(x => int.TryParse(x.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : 0)
                        .Where(n => n >= min && n <= max && (n != 0 || min == 0)).Distinct().ToArray();
                    switch (part[..eq].Trim())
                    {
                        case "FREQ":
                            Every? f = v switch { "YEARLY" => Every.Year, "MONTHLY" => Every.Month, "WEEKLY" => Every.Week, "DAILY" => Every.Day, "HOURLY" => Every.Hour, "MINUTELY" => Every.Minute, _ => null };
                            if (f == null) return null;
                            r._every = f.Value;
                            known = true;
                            break;
                        case "INTERVAL": if (int.TryParse(v, out int n1) && n1 > 0) r._interval = Math.Min(n1, 10_000); break;
                        case "COUNT": if (int.TryParse(v, out int n2) && n2 > 0) r._count = n2; break;
                        case "UNTIL": r._until = Time(v, null); break;
                        case "WKST": if (Array.IndexOf(DayNames, v) is >= 0 and var ws) r._weekStart = (DayOfWeek)ws; break;
                        case "BYMONTH": r._months = Numbers(1, 12); break;
                        case "BYMONTHDAY": r._monthDays = Numbers(-31, 31); break;
                        case "BYYEARDAY": r._yearDays = Numbers(-366, 366); break;
                        case "BYWEEKNO": r._weeks = Numbers(-53, 53); break;
                        case "BYHOUR": r._hours = Numbers(0, 23); break;
                        case "BYMINUTE": r._minutes = Numbers(0, 59); break;
                        case "BYSETPOS": r._positions = Numbers(-366, 366); break;
                        case "BYDAY":
                            foreach (var d in v.Split(','))
                            {
                                string t = d.Trim();
                                if (t.Length < 2 || Array.IndexOf(DayNames, t[^2..]) is not (>= 0 and var i)) continue;
                                int nth = 0;
                                if (t.Length > 2 && !int.TryParse(t[..^2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out nth)) continue;
                                r._days.Add((nth, (DayOfWeek)i));
                            }
                            break;
                    }
                }
                return known ? r : null;
            }

            /// <summary>
            /// Kolejne wystąpienia od początku serii (zawsze razem z nim), rosnąco. Gdy nic ich nie liczy (COUNT), seria
            /// od razu przeskakuje w pobliże <paramref name="near"/> - wieloletnie spotkanie nie jest liczone od początku.
            /// </summary>
            public IEnumerable<DateTime> From(DateTime start, DateTime near, Func<DateTime, DateTime> utc)
            {
                int emitted = 0;
                bool first = true;
                bool Over(DateTime at) => _until switch
                {
                    { Kind: Kind.Date } d => at.Date > d.Wall,
                    { Kind: Kind.Utc } u => utc(at) > DateTime.SpecifyKind(u.Wall, DateTimeKind.Utc),
                    { } w => at > w.Wall,
                    _ => false,
                };
                long skip = _count > 0 ? 0 : Skip(start, near);
                if (skip > 0) first = false;   // początek serii jest dawno przed oknem
                int empty = 0;
                for (long k = skip; empty < MaxSteps; k++)
                {
                    List<DateTime>? set;
                    try { set = Period(start, k * _interval); }
                    catch (ArgumentOutOfRangeException) { yield break; }   // koniec kalendarza .NET
                    if (set == null) yield break;
                    set.Sort();
                    if (_positions.Length > 0)
                    {
                        var all = set.Distinct().ToList();
                        set = _positions.Select(p => p > 0 ? p - 1 : all.Count + p).Where(i => i >= 0 && i < all.Count).Distinct().OrderBy(i => i).Select(i => all[i]).ToList();
                    }
                    if (first)
                    {
                        first = false;
                        if (!Over(start)) { emitted++; yield return start; }
                        if (_count > 0 && emitted >= _count) yield break;
                    }
                    DateTime prev = default;
                    bool any = false;
                    foreach (var at in set)
                    {
                        if (at <= start || at == prev) continue;
                        prev = at;
                        any = true;
                        if (Over(at)) yield break;
                        yield return at;
                        if (_count > 0 && ++emitted >= _count) yield break;
                    }
                    empty = any ? 0 : empty + 1;
                }
            }

            private long Skip(DateTime start, DateTime near)
            {
                if (near <= start) return 0;
                double periods = _every switch
                {
                    Every.Year => near.Year - start.Year,
                    Every.Month => (near.Year - start.Year) * 12 + near.Month - start.Month,
                    Every.Week => (near - start).TotalDays / 7,
                    Every.Day => (near - start).TotalDays,
                    Every.Hour => (near - start).TotalHours,
                    _ => (near - start).TotalMinutes,
                };
                return Math.Max(0, (long)(periods / _interval) - 2);
            }

            /// <summary>Wszystkie wystąpienia jednego okresu (roku, miesiąca, tygodnia...); null - dalej już nic nie będzie.</summary>
            private List<DateTime>? Period(DateTime start, long offset)
            {
                var days = new List<DateTime>();
                switch (_every)
                {
                    case Every.Year:
                    {
                        long y = start.Year + offset;
                        if (y > 9998) return null;
                        Year(days, (int)y, start);
                        break;
                    }
                    case Every.Month:
                    {
                        long m = start.Year * 12L + start.Month - 1 + offset;
                        if (m / 12 > 9998) return null;
                        int year = (int)(m / 12), month = (int)(m % 12) + 1;
                        if (_months.Length == 0 || _months.Contains(month)) Month(days, year, month, start);
                        break;
                    }
                    case Every.Week:
                    {
                        var monday = start.Date.AddDays(-(((int)start.DayOfWeek - (int)_weekStart + 7) % 7)).AddDays(7 * offset);
                        for (int i = 0; i < 7; i++)
                        {
                            var d = monday.AddDays(i);
                            if (_days.Count == 0 ? d.DayOfWeek == start.DayOfWeek : _days.Any(x => x.Day == d.DayOfWeek)) days.Add(d);
                        }
                        if (_months.Length > 0) days.RemoveAll(d => !_months.Contains(d.Month));
                        break;
                    }
                    case Every.Day:
                    {
                        var d = start.Date.AddDays(offset);
                        if (Fits(d)) days.Add(d);
                        break;
                    }
                    default:
                    {
                        var at = _every == Every.Hour ? start.AddHours(offset) : start.AddMinutes(offset);
                        bool ok = Fits(at.Date) && (_hours.Length == 0 || _hours.Contains(at.Hour)) && (_every == Every.Hour || _minutes.Length == 0 || _minutes.Contains(at.Minute));
                        if (!ok) return days;
                        if (_every == Every.Hour && _minutes.Length > 0) return _minutes.Select(m => at.Date.AddHours(at.Hour).AddMinutes(m).AddSeconds(at.Second)).ToList();
                        return new List<DateTime> { at };
                    }
                }
                if (_hours.Length == 0 && _minutes.Length == 0) return days.Select(d => d + start.TimeOfDay).ToList();
                var hours = _hours.Length > 0 ? _hours : new[] { start.Hour };
                var minutes = _minutes.Length > 0 ? _minutes : new[] { start.Minute };
                return (from d in days from h in hours from m in minutes select d + new TimeSpan(h, m, start.Second)).ToList();
            }

            private bool Fits(DateTime d) =>
                (_months.Length == 0 || _months.Contains(d.Month))
                && (_monthDays.Length == 0 || _monthDays.Contains(d.Day) || _monthDays.Contains(d.Day - DateTime.DaysInMonth(d.Year, d.Month) - 1))
                && (_yearDays.Length == 0 || _yearDays.Contains(d.DayOfYear) || _yearDays.Contains(d.DayOfYear - (DateTime.IsLeapYear(d.Year) ? 366 : 365) - 1))
                && (_days.Count == 0 || _days.Any(x => x.Day == d.DayOfWeek));

            private void Year(List<DateTime> days, int year, DateTime start)
            {
                var first = new DateTime(year, 1, 1);
                if (_yearDays.Length > 0 || _weeks.Length > 0)
                {
                    int length = DateTime.IsLeapYear(year) ? 366 : 365;
                    if (_weeks.Length == 0)
                    {
                        for (int i = 0; i < length; i++) if (Fits(first.AddDays(i))) days.Add(first.AddDays(i));
                        return;
                    }
                    // tydzień pierwszy to ten, w którym wypadają co najmniej cztery dni roku; bywa, że zaczyna się w grudniu
                    DateTime WeekOne(int y)
                    {
                        var jan = new DateTime(y, 1, 1);
                        int shift = ((int)jan.DayOfWeek - (int)_weekStart + 7) % 7;
                        return jan.AddDays(shift <= 3 ? -shift : 7 - shift);
                    }
                    var one = WeekOne(year);
                    int count = (int)(WeekOne(year + 1) - one).TotalDays / 7;
                    foreach (int w in _weeks)
                    {
                        int n = w > 0 ? w : count + w + 1;
                        if (n < 1 || n > count) continue;
                        for (int i = 0; i < 7; i++)
                        {
                            var d = one.AddDays((n - 1) * 7 + i);
                            if ((_days.Count > 0 || d.DayOfWeek == start.DayOfWeek) && Fits(d)) days.Add(d);
                        }
                    }
                    return;
                }
                if (_monthDays.Length > 0 || _months.Length > 0)
                {
                    foreach (int m in _months.Length > 0 ? _months : Enumerable.Range(1, 12)) Month(days, year, m, start);
                    return;
                }
                if (_days.Count > 0) { Weekdays(days, first, DateTime.IsLeapYear(year) ? 366 : 365); return; }
                if (start.Day <= DateTime.DaysInMonth(year, start.Month)) days.Add(new DateTime(year, start.Month, start.Day));
            }

            private void Month(List<DateTime> days, int year, int month, DateTime start)
            {
                int length = DateTime.DaysInMonth(year, month);
                if (_monthDays.Length > 0)
                {
                    foreach (int n in _monthDays)
                    {
                        int d = n > 0 ? n : length + n + 1;
                        if (d < 1 || d > length) continue;
                        var at = new DateTime(year, month, d);
                        if (_days.Count == 0 || _days.Any(x => x.Day == at.DayOfWeek)) days.Add(at);
                    }
                }
                else if (_days.Count > 0) Weekdays(days, new DateTime(year, month, 1), length);
                else if (start.Day <= length) days.Add(new DateTime(year, month, start.Day));
            }

            /// <summary>Dni tygodnia w miesiącu albo roku: wszystkie, n-ty od początku albo n-ty od końca.</summary>
            private void Weekdays(List<DateTime> days, DateTime first, int length)
            {
                foreach (var (nth, day) in _days)
                {
                    int at = ((int)day - (int)first.DayOfWeek + 7) % 7, count = (length - at + 6) / 7;
                    if (nth == 0) for (int i = 0; i < count; i++) days.Add(first.AddDays(at + 7 * i));
                    else
                    {
                        int i = nth > 0 ? nth - 1 : count + nth;
                        if (i >= 0 && i < count) days.Add(first.AddDays(at + 7 * i));
                    }
                }
            }
        }
    }
}
