using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace Watted.Core
{
    /// <summary>
    /// Ping i prędkość sieci do zasobnika na pasku. Pracuje tylko wtedy, gdy któraś z tych pozycji jest na pasku, ekran świeci
    /// i jest sieć. Jeden pakiet co kilka sekund, jeden odczyt licznika karty na raz - bez osobnego wątku.
    /// </summary>
    public static class NetMeter
    {
        public const string DefaultHost = "1.1.1.1", Router = "router";
        /// <summary>Gotowe adresy do wyboru; każdy inny tekst to własny adres.</summary>
        public static readonly string[] Hosts = { DefaultHost, "8.8.8.8", Router };

        private static readonly TimeSpan SpeedEvery = TimeSpan.FromSeconds(2), PingEvery = TimeSpan.FromSeconds(5);
        private const int Patience = 2000;

        private static readonly object Gate = new();
        private static Timer? _timer;
        private static bool _wantPing, _wantSpeed, _hooked, _pinging;
        private static string _host = DefaultHost;
        private static NetworkInterface? _nic;
        private static bool _nicKnown;
        private static long _in, _out, _at, _pingAt;
        private static int _lost;

        /// <summary>Czas odpowiedzi (ms); null - jeszcze nie zmierzony albo brak odpowiedzi.</summary>
        public static int? Ping { get; private set; }

        /// <summary>Ostatnie pakiety przepadły.</summary>
        public static bool Lost => _wantPing && _lost > 1;

        /// <summary>Bajty na sekundę; null przed drugim odczytem licznika i bez sieci.</summary>
        public static (double Down, double Up)? Speed { get; private set; }

        /// <summary>Nowy pomiar. W wątku z puli.</summary>
        public static event Action? Changed;

        public static void Want(bool ping, bool speed, string host)
        {
            lock (Gate)
            {
                if (!_hooked && (ping || speed))
                {
                    _hooked = true;
                    try { NetworkChange.NetworkAddressChanged += (_, _) => Reset(); } catch (NetworkInformationException) { }
                    ScreenState.Changed += Pace;
                }
                if (_host != host) { _host = host; Ping = null; _pingAt = 0; _lost = 0; }
                // ostatnie wyniki zostają: po grze na pełnym ekranie są od razu, a świeże przyjdą za chwilę
                if (!ping) _pingAt = 0;
                if (!speed) _at = 0;
                _wantPing = ping;
                _wantSpeed = speed;
            }
            Pace();
        }

        /// <summary>Inna karta albo inny adres: liczniki i router od nowa.</summary>
        private static void Reset()
        {
            lock (Gate) { _nicKnown = false; _nic = null; _at = 0; _pingAt = 0; Speed = null; }
        }

        private static void Pace()
        {
            lock (Gate)
            {
                bool run = (_wantPing || _wantSpeed) && ScreenState.On;
                if (!run) { _timer?.Dispose(); _timer = null; _at = 0; return; }
                var every = _wantSpeed ? SpeedEvery : PingEvery;
                if (_timer == null) _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, every);
                else _timer.Change(TimeSpan.Zero, every);
            }
        }

        private static void Tick()
        {
            try
            {
                bool speed, ping;
                lock (Gate)
                {
                    speed = _wantSpeed;
                    ping = _wantPing && !_pinging && Environment.TickCount64 - _pingAt >= PingEvery.TotalMilliseconds - 300;
                    if (ping) { _pinging = true; _pingAt = Environment.TickCount64; }
                }
                if (speed) ReadSpeed();
                if (ping) _ = Measure();
                if (speed) Changed?.Invoke();
            }
            catch (Exception ex) { Log.Write("Network meter", ex); }
        }

        /// <summary>Karta, przez którą idzie internet: z bramą, kabel przed Wi-Fi (jak w panelu sieci).</summary>
        private static NetworkInterface? Nic()
        {
            lock (Gate) { if (_nicKnown) return _nic; }
            var nic = SystemControls.ActiveAdapter();
            lock (Gate) { _nic = nic; _nicKnown = true; return nic; }
        }

        private static void ReadSpeed()
        {
            var nic = Nic();
            if (nic == null) { lock (Gate) { Speed = null; _at = 0; } return; }
            long now = Environment.TickCount64;
            IPInterfaceStatistics s;
            try { s = nic.GetIPStatistics(); }
            catch (NetworkInformationException) { Reset(); return; }
            long i = s.BytesReceived, o = s.BytesSent;
            lock (Gate)
            {
                if (!_wantSpeed) return;
                if (_at > 0 && now > _at) Speed = Rate(_in, _out, i, o, now - _at);
                (_in, _out, _at) = (i, o, now);
            }
        }

        /// <summary>Licznik karty po uśpieniu potrafi zacząć od zera - wtedy zero, a nie ujemna prędkość.</summary>
        internal static (double Down, double Up) Rate(long in0, long out0, long in1, long out1, long ms) =>
            (Math.Max(0, in1 - in0) * 1000.0 / ms, Math.Max(0, out1 - out0) * 1000.0 / ms);

        private static async Task Measure()
        {
            int? ms = null;
            string host;
            lock (Gate) host = _host;
            try
            {
                object? target = host == Router ? Gateway() : host;
                if (target != null)
                {
                    using var p = new Ping();
                    var r = target is IPAddress ip ? await p.SendPingAsync(ip, Patience).ConfigureAwait(false) : await p.SendPingAsync((string)target, Patience).ConfigureAwait(false);
                    if (r.Status == IPStatus.Success) ms = (int)r.RoundtripTime;
                }
            }
            catch (Exception ex) when (ex is PingException or InvalidOperationException or ArgumentException or NotSupportedException) { }
            lock (Gate)
            {
                _pinging = false;
                if (!_wantPing || host != _host) return;
                // jeden zgubiony pakiet to nic takiego; dwa z rzędu - brak odpowiedzi
                _lost = ms == null ? _lost + 1 : 0;
                if (ms != null || _lost > 1) Ping = ms;
            }
            Changed?.Invoke();
        }

        private static IPAddress? Gateway() =>
            Nic()?.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                .Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
                .OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1).FirstOrDefault();

        /// <summary>Adres wpisany przez użytkownika: sama nazwa albo IP, bez "https://", portu i ścieżki. Null - nie da się użyć.</summary>
        public static string? CleanHost(string? text)
        {
            string s = (text ?? "").Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s[(scheme + 3)..];
            s = s.Split('/', '?', '#')[0];
            if (IPAddress.TryParse(s, out _) && (s.Contains(':') || s.Count(c => c == '.') == 3)) return s;
            int port = s.IndexOf(':');
            if (port >= 0) s = s[..port];
            return s.Length is > 0 and <= 253 && !s.All(c => char.IsDigit(c) || c == '.') && Uri.CheckHostName(s) == UriHostNameType.Dns ? s.ToLowerInvariant() : null;
        }
    }
}
