using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>
    /// Pomiar łącza na serwerach Cloudflare (speed.cloudflare.com - ten sam, którego używa ich strona):
    /// opóźnienie i wahania (zapytania bez danych), potem pobieranie i wysyłanie kilkoma połączeniami naraz
    /// przez stały czas. Wynik to średnia po rozpędzeniu się połączeń (pierwsze chwile się nie liczą).
    /// </summary>
    public sealed class SpeedTestEngine : IDisposable
    {
        public const string DefaultBase = "https://speed.cloudflare.com";
        /// <summary>Wielkość jednego zapytania pobierania (kolejne idą od razu po sobie).</summary>
        public long DownChunk { get; init; } = 25_000_000;
        /// <summary>Wielkość jednego wysyłanego bloku.</summary>
        public long UpChunk { get; init; } = 8_000_000;

        private readonly HttpClient _http;
        private readonly string _base;
        private static readonly byte[] Payload = MakePayload();

        public SpeedTestEngine(string? baseUrl = null, int maxStreams = 8)
        {
            _base = (baseUrl ?? DefaultBase).TrimEnd('/');
            var handler = new SocketsHttpHandler
            {
                MaxConnectionsPerServer = Math.Max(2, maxStreams + 1),
                AutomaticDecompression = DecompressionMethods.None,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(8),
            };
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Watted/" + UpdateChecker.Current.ToString(3));
        }

        public void Dispose() => _http.Dispose();

        private static byte[] MakePayload()
        {
            // dane losowe: żaden pośrednik nie skompresuje ich po drodze
            var b = new byte[256 * 1024];
            new Random(8).NextBytes(b);
            return b;
        }

        // ------------------------------------------------------------------ serwer

        public sealed record ServerInfo(string Colo, string Country);

        /// <summary>Który serwer Cloudflare odpowiada (kod lotniska, np. WAW) - /cdn-cgi/trace.</summary>
        public async Task<ServerInfo?> ServerAsync(CancellationToken ct)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                string text = await _http.GetStringAsync(_base + "/cdn-cgi/trace", cts.Token).ConfigureAwait(false);
                return ParseTrace(text);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return null; }
        }

        public static ServerInfo? ParseTrace(string text)
        {
            string colo = "", loc = "";
            foreach (var line in text.Split('\n'))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line[..i].Trim(), v = line[(i + 1)..].Trim();
                if (k == "colo") colo = v;
                else if (k == "loc") loc = v;
            }
            return colo.Length > 0 ? new ServerInfo(colo.ToUpperInvariant(), loc.ToUpperInvariant()) : null;
        }

        // ------------------------------------------------------------------ opóźnienie

        public sealed record LatencyResult(double Median, double Min, double Jitter, int Count);

        /// <summary>
        /// Czas odpowiedzi na puste zapytanie (połączenie już otwarte), bez czasu pracy serwera
        /// (nagłówek Server-Timing). Pierwsze zapytanie otwiera połączenie i się nie liczy.
        /// </summary>
        public async Task<LatencyResult> LatencyAsync(int count, Action<double>? sample, CancellationToken ct)
        {
            var list = new List<double>();
            for (int i = 0; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var sw = Stopwatch.StartNew();
                using var resp = await _http.GetAsync(_base + "/__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct);
                double ms = sw.Elapsed.TotalMilliseconds;
                Check(resp);
                ms = Math.Max(0.1, ms - ServerTime(resp));
                if (i == 0) continue;
                list.Add(ms);
                sample?.Invoke(ms);
            }
            return Summarize(list);
        }

        public static LatencyResult Summarize(IReadOnlyList<double> list)
        {
            if (list.Count == 0) return new LatencyResult(0, 0, 0, 0);
            var sorted = list.OrderBy(x => x).ToList();
            double median = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
            // wahania: średnia różnica między kolejnymi pomiarami
            double jitter = list.Count > 1 ? list.Zip(list.Skip(1), (a, b) => Math.Abs(b - a)).Average() : 0;
            return new LatencyResult(median, sorted[0], jitter, list.Count);
        }

        private static readonly Regex DurRx = new(@"dur=([0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);

        /// <summary>Czas pracy serwera z nagłówka "Server-Timing: cfRequestDuration;dur=1.23" (ms).</summary>
        public static double ServerTime(HttpResponseMessage resp)
        {
            if (!resp.Headers.TryGetValues("Server-Timing", out var values)) return 0;
            foreach (var v in values)
            {
                var m = DurRx.Match(v);
                if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    return Math.Clamp(d, 0, 1000);
            }
            return 0;
        }

        // ------------------------------------------------------------------ pobieranie i wysyłanie

        private sealed class Counter { public long Bytes; }

        /// <summary>
        /// Pobieranie (upload = false) albo wysyłanie przez <paramref name="duration"/> na <paramref name="streams"/> połączeniach.
        /// <paramref name="live"/> dostaje co ~200 ms (sekundy od startu, bieżąca prędkość w Mb/s). Wynik: średnia w Mb/s.
        /// </summary>
        public async Task<double> TransferAsync(bool upload, TimeSpan duration, int streams, Action<double, double>? live, CancellationToken ct)
        {
            var counter = new Counter();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(duration);
            var sw = Stopwatch.StartNew();
            var tasks = Enumerable.Range(0, Math.Max(1, streams))
                .Select(_ => Task.Run(() => upload ? UpLoop(counter, stop.Token) : DownLoop(counter, stop.Token)))
                .ToList();

            var samples = new List<(double T, long Bytes)> { (0, 0) };
            double ema = 0, lastT = 0;
            long lastB = 0;
            while (!stop.IsCancellationRequested && tasks.Any(t => !t.IsCompleted))
            {
                try { await Task.Delay(200, stop.Token); } catch (OperationCanceledException) { }
                double t = sw.Elapsed.TotalSeconds;
                long b = Interlocked.Read(ref counter.Bytes);
                samples.Add((t, b));
                double inst = Mbps(b - lastB, t - lastT);
                ema = ema <= 0 ? inst : ema * 0.65 + inst * 0.35;
                live?.Invoke(t, ema);
                lastB = b;
                lastT = t;
            }
            stop.Cancel();
            Exception? error = null;
            foreach (var t in tasks)
            {
                try { await t; }
                catch (OperationCanceledException) { }
                catch (Exception ex) { error ??= ex; }
            }
            ct.ThrowIfCancellationRequested();
            samples.Add((sw.Elapsed.TotalSeconds, Interlocked.Read(ref counter.Bytes)));
            if (samples[^1].Bytes == 0) throw error ?? new HttpRequestException("no data");
            return Result(samples);
        }

        /// <summary>Średnia po rozpędzeniu: bez pierwszych 25 % czasu (co najmniej 1 s), gdy zostaje dość próbek.</summary>
        public static double Result(IReadOnlyList<(double T, long Bytes)> samples)
        {
            if (samples.Count < 2) return 0;
            var end = samples[^1];
            double warm = Math.Max(1.0, end.T * 0.25);
            var start = samples.LastOrDefault(s => s.T <= warm);
            if (end.T - start.T < 0.8) start = samples[0];
            return Mbps(end.Bytes - start.Bytes, end.T - start.T);
        }

        public static double Mbps(long bytes, double seconds) => seconds <= 0.001 ? 0 : bytes * 8 / 1e6 / seconds;

        private async Task DownLoop(Counter c, CancellationToken ct)
        {
            var buf = new byte[64 * 1024];
            while (!ct.IsCancellationRequested)
            {
                using var resp = await _http.GetAsync(_base + "/__down?bytes=" + DownChunk.ToString(CultureInfo.InvariantCulture),
                                                      HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                Check(resp);
                await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                int n;
                while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) Interlocked.Add(ref c.Bytes, n);
            }
        }

        private async Task UpLoop(Counter c, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                using var content = new CountingContent(UpChunk, c);
                using var resp = await _http.PostAsync(_base + "/__up", content, ct).ConfigureAwait(false);
                Check(resp);
            }
        }

        private static void Check(HttpResponseMessage resp)
        {
            if (!resp.IsSuccessStatusCode) throw new SpeedTestException((int)resp.StatusCode);
        }

        /// <summary>Treść wysyłana kawałkami - każdy wysłany kawałek od razu się liczy.</summary>
        private sealed class CountingContent : HttpContent
        {
            private readonly long _length;
            private readonly Counter _counter;

            public CountingContent(long length, Counter counter)
            {
                _length = length;
                _counter = counter;
                Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            }

            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
                SerializeToStreamAsync(stream, context, CancellationToken.None);

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
            {
                long left = _length;
                while (left > 0)
                {
                    int n = (int)Math.Min(left, 64 * 1024);
                    int offset = (int)(left % (Payload.Length - n));
                    await stream.WriteAsync(Payload.AsMemory(offset, n), ct).ConfigureAwait(false);
                    Interlocked.Add(ref _counter.Bytes, n);
                    left -= n;
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _length;
                return true;
            }
        }
    }

    /// <summary>Serwer odrzucił pomiar (np. HTTP 403 albo 429 - za dużo pomiarów naraz).</summary>
    public sealed class SpeedTestException : Exception
    {
        public SpeedTestException(int status) : base("HTTP " + status) { Status = status; }
        public int Status { get; }
    }

    /// <summary>Wynik z historii pomiarów.</summary>
    public sealed class SpeedResult
    {
        public DateTime When { get; set; }
        public double Down { get; set; }
        public double Up { get; set; }
        public double Ping { get; set; }
        public double Jitter { get; set; }
        public string Server { get; set; } = "";
    }

    /// <summary>Wiersz historii pomiarów.</summary>
    public sealed class SpeedRowVM
    {
        public SpeedRowVM(SpeedResult r)
        {
            Result = r;
            WhenText = r.When.ToString("g", Loc.Culture);
            DownText = SpeedVM.FormatMbps(r.Down);
            UpText = SpeedVM.FormatMbps(r.Up);
            PingText = r.Ping.ToString("0", Loc.Culture) + " ms";
        }

        public SpeedResult Result { get; }
        public string WhenText { get; }
        public string DownText { get; }
        public string UpText { get; }
        public string PingText { get; }
    }

    /// <summary>Kafelek "Szybkość i ping": pomiar łącza.</summary>
    public sealed class SpeedVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private CancellationTokenSource? _cts;
        public static readonly TimeSpan DownTime = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan UpTime = TimeSpan.FromSeconds(8);
        private const int PingCount = 12;
        private const int MaxHistory = 8;

        /// <summary>Adres serwera pomiarowego (testy podmieniają na lokalny).</summary>
        internal string BaseUrl { get; set; } = SpeedTestEngine.DefaultBase;

        public SpeedVM(ToolsVM owner)
        {
            _owner = owner;
            StartCommand = new RelayCommand(Toggle);
            LoadHistory();
        }

        public RelayCommand StartCommand { get; }
        public ObservableCollection<SpeedRowVM> History { get; } = new();
        public bool HasHistory => History.Count > 0;
        public LiveChart? Chart { get; set; }

        private bool _running;
        private string _phase = "", _down = "—", _up = "—", _ping = "—", _jitter = "", _server = "", _status = "";
        private double _progress;

        public bool IsRunning
        {
            get => _running;
            private set
            {
                if (!Set(ref _running, value)) return;
                Raise(nameof(ButtonText));
                _owner.RunningChanged();
            }
        }
        public string ButtonText => Loc.T(_running ? "BwStop" : (_phase == "done" ? "BwAgain" : "BwStart"));
        /// <summary>"", "ping", "down", "up", "done".</summary>
        public string Phase { get => _phase; private set { if (Set(ref _phase, value)) { Raise(nameof(ButtonText)); Raise(nameof(HeadText)); } } }
        /// <summary>Duży napis: co się teraz mierzy, a poza pomiarem - ostatni wynik.</summary>
        public string HeadText => _phase switch
        {
            "ping" => Loc.T("BwPhasePing"),
            "down" => Loc.T("BwPhaseDown"),
            "up" => Loc.T("BwPhaseUp"),
            _ => History.Count > 0 ? Loc.F("BwHeadLast", History[0].DownText, History[0].UpText, History[0].PingText) : Loc.T("BwHeadIdle"),
        };
        public string DownText { get => _down; private set => Set(ref _down, value); }
        public string UpText { get => _up; private set => Set(ref _up, value); }
        public string PingText { get => _ping; private set => Set(ref _ping, value); }
        public string JitterText { get => _jitter; private set => Set(ref _jitter, value); }
        public string ServerText { get => _server; private set { if (Set(ref _server, value)) Raise(nameof(HasServer)); } }
        public bool HasServer => _server.Length > 0;
        public string Status { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
        public bool HasStatus => _status.Length > 0;
        private bool _hasChart;
        /// <summary>Wykres rozwija się przy pierwszym pomiarze (wcześniej byłby pusty).</summary>
        public bool HasChart { get => _hasChart; private set => Set(ref _hasChart, value); }
        /// <summary>Postęp całego pomiaru 0..1.</summary>
        public double Progress { get => _progress; private set => Set(ref _progress, value); }

        public static string FormatMbps(double v) =>
            v <= 0 ? "—" : v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00", Loc.Culture);

        private void Toggle()
        {
            if (IsRunning) { Stop(); return; }
            _ = Run();
        }

        public void Stop() => _cts?.Cancel();

        public async Task Run()
        {
            if (IsRunning) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            IsRunning = true;
            HasChart = true;
            Status = "";
            DownText = UpText = PingText = "—";
            JitterText = "";
            Progress = 0;
            Phase = "ping";
            Chart?.Reset((Loc.T("BwDownload"), Color.FromRgb(0x3B, 0x82, 0xF6)), (Loc.T("BwUpload"), Color.FromRgb(0xA8, 0x55, 0xF7)));
            if (Chart != null)
            {
                Chart.Unit = "Mb/s";
                Chart.Format = "0";
                Chart.MinTop = 10;
                Chart.Limit = null;
                Chart.Capacity = 200;
            }
            var result = new SpeedResult { When = DateTime.Now };
            var total = DownTime + UpTime + TimeSpan.FromSeconds(3);
            var sw = Stopwatch.StartNew();
            try
            {
                using var engine = new SpeedTestEngine(BaseUrl);
                var server = await engine.ServerAsync(ct);
                result.Server = server?.Colo ?? "";
                ServerText = server != null ? Loc.F("BwServer", ColoName(server.Colo)) : Loc.F("BwServer", "Cloudflare");

                var lat = await engine.LatencyAsync(PingCount, ms =>
                {
                    PingText = ms.ToString("0", Loc.Culture);
                    Progress = Math.Min(0.12, sw.Elapsed.TotalSeconds / total.TotalSeconds);
                }, ct);
                result.Ping = lat.Median;
                result.Jitter = lat.Jitter;
                PingText = lat.Median.ToString(lat.Median < 10 ? "0.0" : "0", Loc.Culture);
                JitterText = Loc.F("BwJitter", lat.Jitter.ToString("0.0", Loc.Culture));

                double offset = sw.Elapsed.TotalSeconds;
                Phase = "down";
                result.Down = await engine.TransferAsync(false, DownTime, 6, (t, mbps) =>
                {
                    DownText = FormatMbps(mbps);
                    Chart?.Push(offset + t, mbps, null);
                    Progress = Math.Min(0.99, (offset + t) / total.TotalSeconds);
                }, ct);
                DownText = FormatMbps(result.Down);

                offset = sw.Elapsed.TotalSeconds;
                Phase = "up";
                result.Up = await engine.TransferAsync(true, UpTime, 4, (t, mbps) =>
                {
                    UpText = FormatMbps(mbps);
                    Chart?.Push(offset + t, null, mbps);
                    Progress = Math.Min(0.99, (offset + t) / total.TotalSeconds);
                }, ct);
                UpText = FormatMbps(result.Up);

                Progress = 1;
                Phase = "done";
                AddHistory(result);
                _owner.AddEvent(Loc.F("EvSpeed", FormatMbps(result.Down), FormatMbps(result.Up), PingText));
            }
            catch (OperationCanceledException)
            {
                Phase = "";
                Status = Loc.T("BwCancelled");
            }
            catch (SpeedTestException ex)
            {
                Phase = "";
                Status = Loc.F("BwRefused", ex.Status);
                Log.Write("Speed test: " + ex.Message);
            }
            catch (Exception ex)
            {
                Phase = "";
                Status = Loc.F("BwError", (ex.InnerException ?? ex).Message);
                Log.Write("Speed test", ex);
            }
            finally
            {
                IsRunning = false;
            }
        }

        /// <summary>Kod lotniska serwera → miasto (najczęstsze w okolicy), inaczej sam kod.</summary>
        public static string ColoName(string colo)
        {
            string? city = colo switch
            {
                "WAW" => "Warszawa",
                "KTW" => "Katowice",
                "PRG" => "Praha",
                "BER" => "Berlin",
                "HAM" => "Hamburg",
                "FRA" => "Frankfurt",
                "MUC" => "München",
                "DUS" => "Düsseldorf",
                "VIE" => "Wien",
                "BUD" => "Budapest",
                "BTS" => "Bratislava",
                "AMS" => "Amsterdam",
                "BRU" => "Brussels",
                "CPH" => "København",
                "ARN" => "Stockholm",
                "OSL" => "Oslo",
                "HEL" => "Helsinki",
                "VNO" => "Vilnius",
                "RIX" => "Riga",
                "TLL" => "Tallinn",
                "LHR" or "LON" => "London",
                "MAN" => "Manchester",
                "DUB" => "Dublin",
                "CDG" or "PAR" => "Paris",
                "MRS" => "Marseille",
                "MAD" => "Madrid",
                "BCN" => "Barcelona",
                "LIS" => "Lisboa",
                "MXP" or "MIL" => "Milano",
                "FCO" => "Roma",
                "ZRH" => "Zürich",
                "GVA" => "Genève",
                "KBP" or "KIV" => "Kyiv",
                "OTP" => "București",
                "SOF" => "Sofia",
                "ATH" => "Athína",
                "IST" => "İstanbul",
                "JFK" or "EWR" => "New York",
                "IAD" => "Washington",
                "ORD" => "Chicago",
                "LAX" => "Los Angeles",
                "SJC" or "SFO" => "San Francisco",
                "SEA" => "Seattle",
                "DFW" => "Dallas",
                "YYZ" => "Toronto",
                _ => null,
            };
            return city != null ? $"{city} ({colo})" : colo;
        }

        // ------------------------------------------------------------------ historia

        private static string HistoryPath => Path.Combine(Log.Folder, "speedtest.json");

        private void LoadHistory()
        {
            try
            {
                if (!File.Exists(HistoryPath)) return;
                var list = JsonSerializer.Deserialize<List<SpeedResult>>(File.ReadAllText(HistoryPath)) ?? new();
                foreach (var r in list.OrderByDescending(r => r.When).Take(MaxHistory)) History.Add(new SpeedRowVM(r));
            }
            catch (Exception ex) { Log.Write("Speed history", ex); }
        }

        private void AddHistory(SpeedResult r)
        {
            History.Insert(0, new SpeedRowVM(r));
            while (History.Count > MaxHistory) History.RemoveAt(History.Count - 1);
            Raise(nameof(HasHistory));
            Raise(nameof(HeadText));
            try
            {
                Directory.CreateDirectory(Log.Folder);
                File.WriteAllText(HistoryPath, JsonSerializer.Serialize(History.Select(h => h.Result).ToList()));
            }
            catch (Exception ex) { Log.Write("Speed history save", ex); }
        }

        public void Relocalize()
        {
            Raise(nameof(ButtonText));
            Raise(nameof(HeadText));
            var rows = History.Select(h => h.Result).ToList();
            History.Clear();
            foreach (var r in rows) History.Add(new SpeedRowVM(r));
            Raise(nameof(HeadText));
            if (Chart != null)
            {
                Chart.Rename(0, Loc.T("BwDownload"));
                Chart.Rename(1, Loc.T("BwUpload"));
            }
        }
    }
}
