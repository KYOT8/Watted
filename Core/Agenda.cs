using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>Podłączony kalendarz. Adres daje wgląd we wszystkie wydarzenia, więc w pliku ustawień leży tylko zaszyfrowany.</summary>
    public sealed class CalendarLink
    {
        public string Name { get; set; } = "";
        public string Hidden { get; set; } = "";
    }

    public enum CalendarFault { None, NotLink, PageLink, Refused, Offline, NotCalendar }

    /// <summary>
    /// Wydarzenia z kalendarzy podłączonych prywatnym linkiem iCal (Google, Outlook, iCloud i inne) albo plikiem .ics.
    /// Tylko odczyt, prosto z serwera kalendarza na ten komputer: bez logowania i bez serwera pośrodku.
    /// Wydarzenia są tylko w pamięci, a adres nie trafia do dziennika, profili wyglądu ani kopii.
    /// </summary>
    public static class Agenda
    {
        public const int MaxLinks = 6;
        private const int MaxBytes = 24 * 1024 * 1024;
        private static readonly TimeSpan Every = TimeSpan.FromMinutes(20), Fresh = TimeSpan.FromMinutes(4);

        private sealed class Source
        {
            public string Hidden = "";
            public IcsCalendar? Data;
            public DateTime At;
            public CalendarFault Fault;
            public string? Tag;
            public bool Busy;
        }

        private static readonly object Gate = new();
        private static List<Source> _sources = new();
        private static Timer? _timer;
        private static readonly HashSet<object> _keepers = new();
        private static (DateTime From, DateTime To, IReadOnlyList<CalEvent> List)? _cache;

        private static readonly Lazy<HttpClient> Http = new(() =>
        {
            // przekierowania z https na http ten klient odrzuca sam
            var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(25) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Watted (https://github.com/KYOT8/Watted)");
            return h;
        });

        /// <summary>Nowe wydarzenia albo inny stan. W wątku z puli.</summary>
        public static event Action? Changed;

        public static bool Any { get { lock (Gate) return _sources.Count > 0; } }

        /// <summary>Lista z ustawień. Znane kalendarze zachowują to, co już wczytały.</summary>
        public static void Use(IEnumerable<CalendarLink> links)
        {
            lock (Gate)
            {
                _sources = links.Select(l => _sources.FirstOrDefault(s => s.Hidden == l.Hidden) ?? new Source { Hidden = l.Hidden }).ToList();
                _cache = null;
            }
            Schedule();
            Changed?.Invoke();
        }

        /// <summary>Wydarzenia widać cały czas (pasek, widżet na pulpicie): kalendarze odświeżają się same. Bez tego tylko przy otwarciu panelu.</summary>
        public static void Keep(object user, bool on)
        {
            lock (Gate) if (on ? !_keepers.Add(user) : !_keepers.Remove(user)) return;
            Schedule();
        }

        private static void Schedule()
        {
            lock (Gate)
            {
                bool run = _keepers.Count > 0 && _sources.Count > 0;
                if (!run) { _timer?.Dispose(); _timer = null; }
                else _timer ??= new Timer(_ => { if (ScreenState.On) Refresh(); }, null, TimeSpan.Zero, Every);
            }
        }

        /// <summary>Wczytuje kalendarze starsze niż kilka minut.</summary>
        public static void Refresh(bool all = false)
        {
            List<Source> due;
            lock (Gate)
            {
                due = _sources.Where(s => !s.Busy && (all || DateTime.UtcNow - s.At > Fresh)).ToList();
                foreach (var s in due) s.Busy = true;
            }
            foreach (var s in due) _ = Load(s);
        }

        private static async Task Load(Source s)
        {
            string? address = Secret.Show(s.Hidden);
            var r = address == null ? new Got(null, CalendarFault.NotLink, null) : await Download(address, s.Data != null ? s.Tag : null).ConfigureAwait(false);
            lock (Gate)
            {
                s.Busy = false;
                s.At = DateTime.UtcNow;
                s.Fault = r.Fault;
                if (r.Data != null) { s.Data = r.Data; s.Tag = r.Tag; }
                _cache = null;
            }
            Changed?.Invoke();
        }

        /// <summary>Stan kalendarza na liście w ustawieniach.</summary>
        public static (CalendarFault Fault, bool Loaded) State(int index)
        {
            lock (Gate) return index >= 0 && index < _sources.Count ? (_sources[index].Fault, _sources[index].Data != null) : (CalendarFault.None, false);
        }

        /// <summary>Czy jest już co pokazać; jeśli nie, to dlaczego (None - jeszcze się wczytuje).</summary>
        public static (CalendarFault Fault, bool Loaded) Overall()
        {
            lock (Gate) return (_sources.Select(s => s.Fault).FirstOrDefault(f => f != CalendarFault.None), _sources.Any(s => s.Data != null));
        }

        // ------------------------------------------------------------------ wydarzenia

        /// <summary>Wydarzenia z podanych dni (z zapasem - kolejne pytania o ten sam miesiąc są za darmo).</summary>
        public static IReadOnlyList<CalEvent> Between(DateTime from, DateTime to)
        {
            lock (Gate)
            {
                if (_cache is { } c && c.From <= from && c.To >= to) return c.List.Where(e => e.Start < to && (e.End > from || e.Start >= from)).ToList();
                var list = new List<CalEvent>();
                for (int i = 0; i < _sources.Count; i++)
                    if (_sources[i].Data is { } d) list.AddRange(d.Between(from, to, i));
                list = list.OrderBy(e => e.Start.Date).ThenByDescending(e => e.AllDay).ThenBy(e => e.Start).ToList();
                _cache = (from, to, list);
                return list;
            }
        }

        /// <summary>
        /// Co pokazać na pasku: wydarzenie, które właśnie się zaczęło albo zacznie się w ciągu pół dnia. Całodniowe nie mają godziny,
        /// więc na pasek nie trafiają.
        /// </summary>
        public static CalEvent? Next(DateTime now) => Pick(Between(now.Date, now.Date.AddDays(2)), now);

        internal static CalEvent? Pick(IEnumerable<CalEvent> events, DateTime now) =>
            events.Where(e => !e.AllDay && e.Start > now.AddMinutes(-10) && e.Start <= now.AddHours(12)).OrderBy(e => e.Start).FirstOrDefault();

        // ------------------------------------------------------------------ podłączanie

        /// <summary>Sprawdza wklejony adres i od razu wczytuje kalendarz. Name jest puste, gdy plik nie ma nazwy.</summary>
        public static async Task<(CalendarLink? Link, CalendarFault Fault)> Connect(string text, string fallbackName)
        {
            var (address, fault) = Address(text);
            if (address == null) return (null, fault);
            var r = await Download(address, null).ConfigureAwait(false);
            if (r.Data == null) return (null, r.Fault);
            if (Secret.Hide(address) is not { } hidden) return (null, CalendarFault.NotLink);
            string name = r.Data.Name.Length > 0 ? r.Data.Name : fallbackName;
            lock (Gate)
                _sources = _sources.Append(new Source { Hidden = hidden, Data = r.Data, Tag = r.Tag, At = DateTime.UtcNow }).ToList();
            return (new CalendarLink { Name = name.Length > 60 ? name[..60] : name, Hidden = hidden }, CalendarFault.None);
        }

        /// <summary>Adres gotowy do pobrania (zawsze https) albo ścieżka pliku.</summary>
        public static (string? Address, CalendarFault Fault) Address(string? text)
        {
            string s = (text ?? "").Trim().Trim('"', '<', '>');
            if (s.Length == 0 || s.Length > 4000) return (null, CalendarFault.NotLink);
            if (Path.IsPathFullyQualified(s)) return s.EndsWith(".ics", StringComparison.OrdinalIgnoreCase) ? (s, CalendarFault.None) : (null, CalendarFault.NotLink);
            foreach (var scheme in new[] { "webcals://", "webcal://", "http://" })
                if (s.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) s = "https://" + s[scheme.Length..];
            if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.Host.Contains('.')) return (null, CalendarFault.NotLink);
            // adres strony kalendarza zamiast adresu iCal - najczęstsza pomyłka
            if (u.Host.Equals("calendar.google.com", StringComparison.OrdinalIgnoreCase) && !u.AbsolutePath.Contains("/ical/", StringComparison.OrdinalIgnoreCase))
                return (null, CalendarFault.PageLink);
            // Outlook daje dwa linki różniące się końcówką
            if (u.Host.Contains("outlook", StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                s = s.Replace(".html", ".ics", StringComparison.OrdinalIgnoreCase);
            return (s, CalendarFault.None);
        }

        private readonly record struct Got(IcsCalendar? Data, CalendarFault Fault, string? Tag);

        private static async Task<Got> Download(string address, string? tag)
        {
            try
            {
                string text;
                string? newTag = null;
                if (Path.IsPathFullyQualified(address))
                {
                    var file = new FileInfo(address);
                    if (!file.Exists || file.Length > MaxBytes) return new Got(null, CalendarFault.Refused, null);
                    text = await File.ReadAllTextAsync(address).ConfigureAwait(false);
                }
                else
                {
                    using var ask = new HttpRequestMessage(HttpMethod.Get, address);
                    if (tag != null) ask.Headers.TryAddWithoutValidation("If-None-Match", tag);
                    using var r = await Http.Value.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                    if (r.StatusCode == HttpStatusCode.NotModified) return new Got(null, CalendarFault.None, tag);
                    if (!r.IsSuccessStatusCode) return new Got(null, (int)r.StatusCode >= 500 ? CalendarFault.Offline : CalendarFault.Refused, null);
                    newTag = r.Headers.ETag?.ToString();
                    await using var body = await r.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    using var all = new MemoryStream();
                    var part = new byte[65536];
                    for (int n; (n = await body.ReadAsync(part).ConfigureAwait(false)) > 0;)
                    {
                        all.Write(part, 0, n);
                        if (all.Length > MaxBytes) return new Got(null, CalendarFault.NotCalendar, null);
                    }
                    text = Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
                }
                var data = IcsCalendar.Parse(text);
                return data == null ? new Got(null, CalendarFault.NotCalendar, null) : new Got(data, CalendarFault.None, newTag);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
            {
                // treść wyjątku bywa z adresem - do dziennika idzie tylko jego rodzaj
                Log.Write("Calendar: " + ex.GetType().Name);
                return new Got(null, ex is UnauthorizedAccessException ? CalendarFault.Refused : CalendarFault.Offline, null);
            }
        }
    }
}
