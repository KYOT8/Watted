using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Watted.Core;
using Watted.UI;

namespace Watted.Module.Tools
{
    /// <summary>Dostawca DNS do wyboru.</summary>
    internal sealed record DnsProvider(string Id, string Name, string[] V4, string[] V6);

    /// <summary>Wiersz szczegółów: nazwa i wartość.</summary>
    public sealed record InfoRowVM(string Label, string Value);

    /// <summary>Aktywne połączenie sieciowe (karta) w zakładce Połączenie.</summary>
    public sealed class ConnectionVM
    {
        public string Title { get; init; } = "";
        public string Sub { get; init; } = "";
        public string Icon { get; init; } = "IcoGlobe";
        public bool IsMain { get; init; }
        public IReadOnlyList<InfoRowVM> Rows { get; init; } = Array.Empty<InfoRowVM>();
    }

    /// <summary>
    /// Sieć: wybór serwerów DNS (z pomiarem, który odpowiada najszybciej), ping z wykresem
    /// (opóźnienie, wahania, utrata pakietów) i szczegóły połączenia Wi-Fi.
    /// </summary>
    public sealed class NetworkVM : ObservableObject
    {
        private readonly ToolsVM _owner;
        private readonly DispatcherTimer _wifiTimer;
        private CancellationTokenSource? _pingCts;

        private static readonly DnsProvider[] Providers =
        {
            new("auto", "", Array.Empty<string>(), Array.Empty<string>()),
            new("cloudflare", "Cloudflare", new[] { "1.1.1.1", "1.0.0.1" }, new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" }),
            new("google", "Google", new[] { "8.8.8.8", "8.8.4.4" }, new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" }),
            new("quad9", "Quad9", new[] { "9.9.9.9", "149.112.112.112" }, new[] { "2620:fe::fe", "2620:fe::9" }),
            new("adguard", "AdGuard", new[] { "94.140.14.14", "94.140.15.15" }, new[] { "2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff" }),
            new("opendns", "OpenDNS", new[] { "208.67.222.222", "208.67.220.220" }, new[] { "2620:119:35::35", "2620:119:53::53" }),
        };

        public NetworkVM(ToolsVM owner)
        {
            _owner = owner;
            ApplyDnsCommand = new RelayCommand(() => _ = ApplyDns(), () => !DnsBusy && SelectedAdapter != null && SelectedDns != null);
            BenchCommand = new RelayCommand(() => _ = Benchmark(), () => !DnsBusy);
            PingCommand = new RelayCommand(TogglePing);
            Ping = new TileVM("net.avg", "IcoTrend");
            Jitter = new TileVM("net.jitter", "IcoShuffle");
            Loss = new TileVM("net.loss", "IcoAlert");
            Range = new TileVM("net.range", "IcoGauge");
            PingTiles = new[] { Ping, Range, Jitter, Loss };
            _wifiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _wifiTimer.Tick += (_, _) => RefreshWifi();
            Relocalize();
        }

        public ObservableCollection<ChoiceVM> Adapters { get; } = new();
        public ObservableCollection<ConnectionVM> Connections { get; } = new();
        public bool ManyAdapters => Adapters.Count > 1;
        public bool NoConnection => _adaptersRead && Adapters.Count == 0;
        public ObservableCollection<ChoiceVM> DnsChoices { get; } = new();
        public RelayCommand ApplyDnsCommand { get; }
        public RelayCommand BenchCommand { get; }
        public RelayCommand PingCommand { get; }
        public TileVM Ping { get; }
        public TileVM Jitter { get; }
        public TileVM Loss { get; }
        public TileVM Range { get; }
        public IReadOnlyList<TileVM> PingTiles { get; }
        public LiveChart? Chart { get; set; }

        public ChoiceVM? SelectedAdapter => Adapters.FirstOrDefault(a => a.IsSelected);
        public ChoiceVM? SelectedDns => DnsChoices.FirstOrDefault(a => a.IsSelected);
        public bool HasAdapters => Adapters.Count > 0;

        private bool _dnsBusy, _pinging, _hasPing, _hasWifi;
        private string _dnsStatus = "", _currentDns = "", _target = "1.1.1.1", _pingStatus = "";
        public bool DnsBusy
        {
            get => _dnsBusy;
            private set
            {
                if (!Set(ref _dnsBusy, value)) return;
                ApplyDnsCommand.Refresh();
                BenchCommand.Refresh();
                _owner.RunningChanged();
            }
        }
        public string DnsStatus { get => _dnsStatus; private set { if (Set(ref _dnsStatus, value)) Raise(nameof(HasDnsStatus)); } }
        public bool HasDnsStatus => _dnsStatus.Length > 0;
        public string CurrentDns { get => _currentDns; private set { if (Set(ref _currentDns, value)) Raise(nameof(DnsHead)); } }
        /// <summary>Podpis zwiniętego kafelka DNS: ustawione serwery albo krótki opis.</summary>
        public string DnsHead => _currentDns.Length > 0 ? _currentDns : Loc.T("NwDnsIdle");
        /// <summary>Podpis kafelka Połączenie: główna karta sieciowa albo krótki opis.</summary>
        public string ConnHead => _lastAdapters.Count > 0 ? _lastAdapters[0].Name + " · " + AdapterSub(_lastAdapters[0])
            : Loc.T(_adaptersRead ? "NwNoConnection" : "NwConnIdle");
        public bool IsPinging
        {
            get => _pinging;
            private set
            {
                if (!Set(ref _pinging, value)) return;
                Raise(nameof(PingButtonText));
                _owner.RunningChanged();
            }
        }
        public string PingButtonText => Loc.T(_pinging ? "NtStopPing" : "NtStartPing");
        private string _pingHead = "", _pingTarget = "";
        /// <summary>Duży napis: średni ping do celu albo zachęta.</summary>
        public string PingHead { get => _pingHead.Length > 0 ? _pingHead : Loc.T("NwPingHeadIdle"); private set => Set(ref _pingHead, value); }
        public bool HasPing { get => _hasPing; private set => Set(ref _hasPing, value); }
        public string Target { get => _target; set => Set(ref _target, value.Trim()); }
        public string PingStatus { get => _pingStatus; private set { if (Set(ref _pingStatus, value)) Raise(nameof(HasPingStatus)); } }
        public bool HasPingStatus => _pingStatus.Length > 0;
        public string Gateway { get; private set; } = "";

        // ------------------------------------------------------------------ karty sieciowe

        private sealed record AdapterInfo(string Id, string Name, string Description, NetworkInterfaceType Type, long Speed, string Ipv4, string Gateway, string[] Dns, bool DnsAuto,
                                          string Ipv6 = "", string Mac = "");

        private bool _refreshing, _adaptersRead;
        private List<AdapterInfo> _lastAdapters = new();

        /// <summary>Karty sieciowe - odczyt w tle (u niektórych sterowników trwa nawet pół sekundy).</summary>
        public async void Refresh()
        {
            if (_refreshing) return;
            _refreshing = true;
            List<AdapterInfo> list;
            try { list = await Task.Run(ReadAdapters); }
            catch (Exception ex)
            {
                Log.Write("Network adapters", ex);
                list = new();
            }
            finally { _refreshing = false; }
            _adaptersRead = true;
            _lastAdapters = list;
            string? sel = SelectedAdapter?.Id;
            Adapters.Clear();
            foreach (var a in list)
            {
                Adapters.Add(new ChoiceVM(a.Id, a.Name, AdapterSub(a), OnAdapter)
                {
                    Tag = a,
                    Icon = a.Type == NetworkInterfaceType.Wireless80211 ? "IcoWifi" : "IcoGlobe",
                });
            }
            // domyślnie karta z bramą (tą idzie internet)
            var pick = Adapters.FirstOrDefault(a => a.Id == sel)
                       ?? Adapters.FirstOrDefault(a => a.Tag is AdapterInfo { Gateway.Length: > 0 })
                       ?? Adapters.FirstOrDefault();
            if (pick != null)
            {
                pick.Select(true);
                OnAdapter(pick);
            }
            Raise(nameof(HasAdapters));
            Raise(nameof(ManyAdapters));
            Raise(nameof(NoConnection));
            if (DnsChoices.Count == 0) BuildDnsChoices();
            BuildConnections();
        }

        private static string LinkSpeed(long bps) =>
            bps <= 0 ? "" : bps >= 1_000_000_000 ? $"{bps / 1e9:0.#} Gb/s" : $"{bps / 1e6:0} Mb/s";

        private static string AdapterSub(AdapterInfo a)
        {
            var sub = new List<string> { a.Type == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet" };
            if (a.Speed > 0) sub.Add(LinkSpeed(a.Speed));
            if (a.Ipv4.Length > 0) sub.Add(a.Ipv4);
            return string.Join(" · ", sub);
        }

        private void BuildConnections()
        {
            Connections.Clear();
            bool first = true;
            foreach (var a in _lastAdapters)
            {
                var rows = new List<InfoRowVM>();
                void Add(string key, string value) { if (value.Length > 0) rows.Add(new InfoRowVM(Loc.T(key), value)); }
                Add("NwRowSpeed", LinkSpeed(a.Speed));
                Add("NwRowIpv4", a.Ipv4);
                Add("NwRowIpv6", a.Ipv6);
                Add("NwRowGateway", a.Gateway);
                Add("NwRowDns", string.Join(", ", a.Dns.Take(4)) + (a.Dns.Length > 0 && a.DnsAuto ? " " + Loc.T("NwRowDnsAuto") : ""));
                Add("NwRowMac", a.Mac);
                Connections.Add(new ConnectionVM
                {
                    Title = a.Name,
                    Sub = (a.Type == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Ethernet") + " · " + a.Description,
                    Icon = a.Type == NetworkInterfaceType.Wireless80211 ? "IcoWifi" : "IcoGlobe",
                    IsMain = first && a.Gateway.Length > 0,
                    Rows = rows,
                });
                first = false;
            }
            Raise(nameof(ConnHead));
            Raise(nameof(DnsHead));
        }

        /// <summary>Zakładka Połączenie otwarta: Wi-Fi odświeżane co 2 s.</summary>
        public void StartWifi()
        {
            RefreshWifi();
            _wifiTimer.Start();
        }

        private static List<AdapterInfo> ReadAdapters()
        {
            var list = new List<AdapterInfo>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                    if (n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                        || n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase)) continue;
                    var ip = n.GetIPProperties();
                    string v4 = ip.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "";
                    string gw = ip.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any))?.Address.ToString() ?? "";
                    var dns = ip.DnsAddresses.Select(d => d.ToString()).Where(d => !d.StartsWith("fec0:", StringComparison.OrdinalIgnoreCase)).ToArray();
                    string v6 = ip.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6
                                    && !u.Address.IsIPv6LinkLocal && !u.Address.IsIPv6SiteLocal)?.Address.ToString() ?? "";
                    var macBytes = n.GetPhysicalAddress().GetAddressBytes();
                    string mac = macBytes.Length == 6 ? string.Join("-", macBytes.Select(b => b.ToString("X2"))) : "";
                    list.Add(new AdapterInfo(n.Id, n.Name, n.Description, n.NetworkInterfaceType, n.Speed, v4, gw, dns, IsDnsAuto(n.Id), v6, mac));
                }
                catch { }
            }
            return list.OrderByDescending(a => a.Gateway.Length > 0).ToList();
        }

        /// <summary>DNS z DHCP, gdy w ustawieniach karty nie ma wpisanych serwerów.</summary>
        private static bool IsDnsAuto(string id)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{id}");
                return string.IsNullOrWhiteSpace(k?.GetValue("NameServer") as string);
            }
            catch { return true; }
        }

        private void OnAdapter(ChoiceVM c)
        {
            foreach (var a in Adapters) if (!ReferenceEquals(a, c)) a.Select(false);
            if (c.Tag is AdapterInfo info)
            {
                Gateway = info.Gateway;
                Raise(nameof(Gateway));
                CurrentDns = info.Dns.Length > 0
                    ? Loc.F(info.DnsAuto ? "NwDnsNowAuto" : "NwDnsNow", string.Join(", ", info.Dns.Take(4)))
                    : Loc.T("NwDnsNone");
                // zaznacz dostawcę, którego serwery są ustawione
                var match = info.DnsAuto ? Providers[0] : Providers.FirstOrDefault(p => p.V4.Length > 0 && info.Dns.Contains(p.V4[0]));
                foreach (var d in DnsChoices) d.Select(match != null && d.Id == match.Id);
            }
            ApplyDnsCommand.Refresh();
        }

        private void BuildDnsChoices()
        {
            DnsChoices.Clear();
            foreach (var p in Providers)
            {
                DnsChoices.Add(new ChoiceVM(p.Id, p.Id == "auto" ? Loc.T("NwDnsAuto") : p.Name, DnsSub(p), OnDns)
                {
                    Icon = p.Id == "auto" ? "IcoShuffle" : "IcoGlobe",
                    Tag = p,
                });
            }
            if (SelectedAdapter is { } a) OnAdapter(a);
        }

        private static string DnsSub(DnsProvider p) => p.Id switch
        {
            "auto" => Loc.T("NwDnsAutoSub"),
            "adguard" => Loc.T("NwDnsAdguardSub"),
            "quad9" => Loc.T("NwDnsQuad9Sub"),
            _ => string.Join(", ", p.V4),
        };

        private void OnDns(ChoiceVM c)
        {
            foreach (var d in DnsChoices) if (!ReferenceEquals(d, c)) d.Select(false);
            ApplyDnsCommand.Refresh();
        }

        // ------------------------------------------------------------------ zmiana DNS (netsh)

        private async Task ApplyDns()
        {
            if (SelectedAdapter?.Tag is not AdapterInfo a || SelectedDns?.Tag is not DnsProvider p) return;
            DnsBusy = true;
            DnsStatus = Loc.T("NwDnsApplying");
            try
            {
                string name = a.Name.Replace("\"", "");
                var cmds = new List<string>();
                if (p.V4.Length == 0)
                {
                    cmds.Add($"interface ipv4 set dnsservers name=\"{name}\" source=dhcp");
                    cmds.Add($"interface ipv6 set dnsservers name=\"{name}\" source=dhcp");
                }
                else
                {
                    cmds.Add($"interface ipv4 set dnsservers name=\"{name}\" static {p.V4[0]} primary validate=no");
                    for (int i = 1; i < p.V4.Length; i++) cmds.Add($"interface ipv4 add dnsservers name=\"{name}\" {p.V4[i]} index={i + 1} validate=no");
                    cmds.Add($"interface ipv6 set dnsservers name=\"{name}\" static {p.V6[0]} primary validate=no");
                    for (int i = 1; i < p.V6.Length; i++) cmds.Add($"interface ipv6 add dnsservers name=\"{name}\" {p.V6[i]} index={i + 1} validate=no");
                }
                string? error = null;
                foreach (var cmd in cmds)
                {
                    var (code, output) = await Run("netsh.exe", cmd);
                    // IPv6 może być wyłączone na karcie - to nie błąd
                    if (code != 0 && cmd.Contains("ipv4")) { error = output.Trim(); break; }
                }
                if (error != null) throw new InvalidOperationException(error);
                try { DnsFlushResolverCache(); } catch { }
                DnsStatus = Loc.F("NwDnsApplied", SelectedDns.Title, a.Name);
                _owner.AddEvent(Loc.F("EvDns", SelectedDns.Title));
                await Task.Delay(800);
                Refresh();
            }
            catch (Exception ex)
            {
                Log.Write("DNS apply", ex);
                DnsStatus = Loc.F("NwDnsError", ex.Message);
            }
            finally { DnsBusy = false; }
        }

        private static async Task<(int Code, string Output)> Run(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe);
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (p.ExitCode, (await o) + (await e));
        }

        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        private static extern uint DnsFlushResolverCache();

        // ------------------------------------------------------------------ pomiar szybkości DNS

        /// <summary>Zapytania o kilka popularnych nazw do każdego serwera (UDP), mediana czasu odpowiedzi.</summary>
        private async Task Benchmark()
        {
            DnsBusy = true;
            DnsStatus = Loc.T("NwBenchRunning");
            try
            {
                var results = new Dictionary<string, double>();
                var current = (SelectedAdapter?.Tag as AdapterInfo)?.Dns.FirstOrDefault(d => IPAddress.TryParse(d, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork);
                foreach (var c in DnsChoices)
                {
                    var p = (DnsProvider)c.Tag!;
                    string? server = p.V4.FirstOrDefault() ?? current;
                    if (server == null) continue;
                    c.Detail = Loc.T("NwBenchMeasuring");
                    double? ms = await Task.Run(() => MeasureDns(server));
                    if (ms is { } v) results[c.Id] = v;
                    c.Detail = ms is { } x ? $"{x:0} ms" : Loc.T("NwBenchNoReply");
                }
                if (results.Count > 0)
                {
                    var best = results.OrderBy(r => r.Value).First();
                    var bestChoice = DnsChoices.First(c => c.Id == best.Key);
                    bestChoice.Detail += " · " + Loc.T("NwFastest");
                    DnsStatus = Loc.F("NwBenchDone", bestChoice.Title, best.Value.ToString("0", Loc.Culture));
                }
                else DnsStatus = Loc.T("NwBenchFailed");
            }
            catch (Exception ex)
            {
                Log.Write("DNS bench", ex);
                DnsStatus = Loc.F("NwDnsError", ex.Message);
            }
            finally { DnsBusy = false; }
        }

        private static readonly string[] BenchNames = { "www.google.com", "www.youtube.com", "www.facebook.com", "www.wikipedia.org", "www.microsoft.com", "allegro.pl", "onet.pl" };

        private static double? MeasureDns(string server)
        {
            var times = new List<double>();
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.ReceiveTimeout = 1500;
            var ep = new IPEndPoint(IPAddress.Parse(server), 53);
            var rnd = new Random();
            int failed = 0;
            foreach (var name in BenchNames)
            {
                // sieć blokuje ten serwer (np. szkoła, firma) - nie czekamy 7 × 1,5 s
                if (times.Count == 0 && failed >= 2) break;
                try
                {
                    ushort id = (ushort)rnd.Next(1, 65535);
                    byte[] q = DnsQuery(id, name);
                    var sw = Stopwatch.StartNew();
                    udp.Send(q, q.Length, ep);
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    while (true)
                    {
                        byte[] r = udp.Receive(ref from);
                        if (r.Length >= 2 && (r[0] << 8 | r[1]) == id) break;
                    }
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }
                catch (SocketException) { failed++; /* brak odpowiedzi w czasie */ }
            }
            if (times.Count < 3) return null;
            times.Sort();
            return times[times.Count / 2];
        }

        /// <summary>Zapytanie DNS typu A (RFC 1035) z rekurencją.</summary>
        private static byte[] DnsQuery(ushort id, string name)
        {
            var b = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in name.Split('.'))
            {
                b.Add((byte)label.Length);
                b.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
            }
            b.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            return b.ToArray();
        }

        // ------------------------------------------------------------------ ping

        private readonly List<double> _rtts = new();
        private int _sent, _lost;

        private void TogglePing()
        {
            if (IsPinging) { StopPing(); return; }
            string target = Target.Length > 0 ? Target : "1.1.1.1";
            _pingCts = new CancellationTokenSource();
            _rtts.Clear();
            _sent = _lost = 0;
            if (Chart != null)
            {
                Chart.Unit = "ms";
                Chart.Format = "0";
                Chart.MinTop = 50;
                Chart.Limit = null;
                Chart.Capacity = 300;
                Chart.Reset((target, Color.FromRgb(0x3B, 0x82, 0xF6)));
            }
            foreach (var t in PingTiles) { t.Clear(); t.Value = "…"; }
            _pingTarget = target;
            PingHead = Loc.F("NwPingHeadWait", target);
            HasPing = true;
            PingStatus = "";
            IsPinging = true;
            _ = PingLoop(target, _pingCts.Token);
        }

        public void StopPing()
        {
            _pingCts?.Cancel();
            IsPinging = false;
        }

        private async Task PingLoop(string target, CancellationToken ct)
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var start = DateTime.Now;
            while (!ct.IsCancellationRequested)
            {
                var tick = Stopwatch.StartNew();
                double? rtt = null;
                try
                {
                    var reply = await ping.SendPingAsync(target, 2000);
                    _sent++;
                    if (reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
                    else _lost++;
                    PingStatus = reply.Status == IPStatus.Success ? "" : Loc.F("NwPingNoReply", reply.Status);
                }
                catch (Exception ex)
                {
                    _sent++;
                    _lost++;
                    PingStatus = Loc.F("NwPingError", ex.InnerException?.Message ?? ex.Message);
                }
                if (ct.IsCancellationRequested) break;
                if (rtt is { } r) _rtts.Add(r);
                Chart?.Push((DateTime.Now - start).TotalSeconds, rtt);
                UpdatePingTiles();
                var wait = TimeSpan.FromSeconds(1) - tick.Elapsed;
                if (wait > TimeSpan.Zero)
                {
                    try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; }
                }
            }
        }

        private void UpdatePingTiles()
        {
            var last = _rtts.TakeLast(300).ToList();
            if (last.Count > 0)
            {
                double avg = last.Average();
                PingHead = Loc.F("NwPingHeadLive", avg.ToString("0", Loc.Culture), _pingTarget);
                Ping.Value = $"{avg:0} ms";
                Ping.State = avg < 30 ? "ok" : avg < 80 ? "" : "warn";
                Ping.Sub = Loc.F("NwPingLast", last[^1].ToString("0", Loc.Culture));
                Range.Value = $"{last.Min():0}–{last.Max():0} ms";
                Range.Sub = Loc.T("NwRangeSub");
                // wahania: średnia różnica między kolejnymi pomiarami (ważne w grach i rozmowach)
                double jitter = last.Count > 1 ? last.Zip(last.Skip(1), (a, b) => Math.Abs(b - a)).Average() : 0;
                Jitter.Value = $"{jitter:0.0} ms";
                Jitter.State = jitter < 5 ? "ok" : jitter < 20 ? "" : "warn";
                Jitter.Sub = Loc.T("NwJitterSub");
            }
            double loss = _sent > 0 ? _lost * 100.0 / _sent : 0;
            Loss.Value = loss.ToString(loss > 0 && loss < 10 ? "0.0" : "0", Loc.Culture) + " %";
            Loss.State = loss == 0 ? "ok" : loss < 2 ? "" : "bad";
            Loss.Sub = Loc.F("NwLossSub", _lost, _sent);
        }

        public void UseGateway()
        {
            if (Gateway.Length > 0) Target = Gateway;
        }

        // ------------------------------------------------------------------ Wi-Fi

        private string _wifiSsid = "", _wifiSignal = "", _wifiBand = "", _wifiStandard = "", _wifiSpeed = "", _wifiSecurity = "", _wifiBssid = "";
        private double _wifiQuality;
        public bool HasWifi { get => _hasWifi; private set => Set(ref _hasWifi, value); }
        public string WifiSsid { get => _wifiSsid; private set => Set(ref _wifiSsid, value); }
        public string WifiSignal { get => _wifiSignal; private set => Set(ref _wifiSignal, value); }
        public double WifiQuality { get => _wifiQuality; private set => Set(ref _wifiQuality, value); }
        public string WifiBand { get => _wifiBand; private set => Set(ref _wifiBand, value); }
        public string WifiStandard { get => _wifiStandard; private set => Set(ref _wifiStandard, value); }
        public string WifiSpeed { get => _wifiSpeed; private set => Set(ref _wifiSpeed, value); }
        public string WifiSecurity { get => _wifiSecurity; private set => Set(ref _wifiSecurity, value); }
        public string WifiBssid { get => _wifiBssid; private set => Set(ref _wifiBssid, value); }

        private bool _wifiBusy;
        private WlanInfo? _wifi;

        private async void RefreshWifi()
        {
            if (_wifiBusy) return;
            _wifiBusy = true;
            WlanInfo? w, last = _wifi;
            try { w = await Task.Run(() => WlanInfo.Current(last)); }
            catch { w = null; }
            finally { _wifiBusy = false; }
            _wifi = w;
            HasWifi = w != null;
            if (w == null) return;
            WifiSsid = w.Ssid;
            WifiQuality = w.Quality / 100.0;
            WifiSignal = w.Rssi is { } rssi ? $"{w.Quality} % · {rssi} dBm" : $"{w.Quality} %";
            WifiBand = w.FrequencyMHz > 0
                ? Loc.F("NwBandValue", w.FrequencyMHz < 3000 ? "2,4" : w.FrequencyMHz < 5925 ? "5" : "6", w.Channel)
                : (w.Channel > 0 ? Loc.F("NwChannel", w.Channel) : "—");
            WifiStandard = w.Phy switch
            {
                11 => "Wi-Fi 7 (802.11be)",
                10 => w.FrequencyMHz >= 5925 ? "Wi-Fi 6E (802.11ax)" : "Wi-Fi 6 (802.11ax)",
                8 => "Wi-Fi 5 (802.11ac)",
                7 => "Wi-Fi 4 (802.11n)",
                6 => "802.11g",
                5 => "802.11b",
                4 => "802.11a",
                _ => "—",
            };
            WifiSpeed = Loc.F("NwLinkSpeed", w.RxMbps.ToString("0", Loc.Culture), w.TxMbps.ToString("0", Loc.Culture));
            WifiSecurity = w.Auth switch
            {
                0 => "—",
                1 => Loc.T("NwOpen"),
                6 or 7 => "WPA2",
                8 or 9 or 10 or 11 => "WPA3",
                3 or 4 => "WPA",
                _ => w.Secured ? Loc.T("NwSecured") : Loc.T("NwOpen"),
            };
            WifiBssid = w.Bssid.Length > 0 ? w.Bssid : "—";
        }

        public void OnHidden()
        {
            _wifiTimer.Stop();
            _wifi = null;
        }

        public void Stop()
        {
            StopPing();
            _wifiTimer.Stop();
        }

        public void Relocalize()
        {
            Ping.Title = Loc.T("NwTilePing");
            Range.Title = Loc.T("NwTileRange");
            Jitter.Title = Loc.T("NwTileJitter");
            Loss.Title = Loc.T("NwTileLoss");
            Raise(nameof(PingButtonText));
            Raise(nameof(PingHead));
            foreach (var c in DnsChoices)
                if (c.Tag is DnsProvider p)
                {
                    c.Title = p.Id == "auto" ? Loc.T("NwDnsAuto") : p.Name;
                    c.Sub = DnsSub(p);
                }
            if (SelectedAdapter is { } a) OnAdapter(a);
            foreach (var a2 in Adapters) if (a2.Tag is AdapterInfo info) a2.Sub = AdapterSub(info);
            BuildConnections();
            if (HasPing) UpdatePingTiles();
            if (HasWifi) RefreshWifi();
        }
    }

    /// <summary>
    /// Aktualne połączenie Wi-Fi (WLAN API): sieć, sygnał, pasmo, standard, prędkość łącza. Pełny odczyt jest dla Windows użyciem
    /// lokalizacji (pokazuje jej ikonę), więc robimy go raz na połączenie, a potem odświeżamy tylko sygnał i prędkość.
    /// </summary>
    internal sealed class WlanInfo
    {
        public string Ssid = "", Bssid = "";
        public int Quality, Channel, Phy, Auth, FrequencyMHz;
        public int? Rssi;
        public double RxMbps, TxMbps;
        public bool Secured;
        private Guid _card;
        private string _network = "";
        private long _speed;

        /// <param name="last">Poprzedni odczyt tego samego połączenia albo null.</param>
        public static WlanInfo? Current(WlanInfo? last)
        {
            IntPtr h = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out h) != 0) return null;
                if (WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return null;
                int count = Marshal.ReadInt32(list, 0);
                // WLAN_INTERFACE_INFO_LIST: dwNumberOfItems, dwIndex, potem elementy po 532 B (GUID 16 + opis 512 + stan 4)
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = list + 8 + i * 532;
                    var guid = Marshal.PtrToStructure<Guid>(item);
                    int state = Marshal.ReadInt32(item, 16 + 512);
                    if (state != 1 /* connected */) continue;
                    var card = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => Guid.TryParse(n.Id, out var id) && id == guid);
                    string network = card == null ? "" : NetworkName.Of(card.Id) ?? "";
                    if (last != null && last._card == guid && last._network == network && last.Follow(h, card)) return last;
                    // bez zgody na lokalizację Windows nie podaje pasma, standardu ani zabezpieczeń - zostaje reszta
                    var info = Query(h, guid);
                    bool partial = info == null;
                    info ??= new WlanInfo { Ssid = network };
                    (info._card, info._network, info._speed) = (guid, network, partial ? 0 : card?.Speed ?? 0);
                    if (partial)
                    {
                        info.Channel = info.Number(h, 8) ?? 0;
                        info.Follow(h, card);
                        info.TxMbps = info.RxMbps;
                    }
                    return info;
                }
                return null;
            }
            catch (DllNotFoundException) { return null; }
            catch (Exception ex)
            {
                Log.Write("WLAN info", ex);
                return null;
            }
            finally
            {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
            }
        }

        /// <summary>Sygnał i kanał bez pytania o punkt dostępu. false: kanał się zmienił, potrzebny pełny odczyt.</summary>
        private bool Follow(IntPtr h, NetworkInterface? card)
        {
            if (Number(h, 8 /* channel_number */) is { } channel && channel != Channel) return false;
            if (Number(h, 0x10000102 /* rssi */) is { } rssi and < 0 and > -120) (Rssi, Quality) = (rssi, Math.Clamp(2 * (rssi + 100), 0, 100));
            if (card != null && card.Speed > 0 && card.Speed != _speed) (_speed, RxMbps) = (card.Speed, card.Speed / 1e6);
            return true;
        }

        private int? Number(IntPtr h, int opcode)
        {
            if (WlanQueryInterface(h, ref _card, opcode, IntPtr.Zero, out _, out var data, out _) != 0 || data == IntPtr.Zero) return null;
            try { return Marshal.ReadInt32(data); }
            finally { WlanFreeMemory(data); }
        }

        private static WlanInfo? Query(IntPtr h, Guid guid)
        {
            IntPtr data = IntPtr.Zero;
            try
            {
                if (WlanQueryInterface(h, ref guid, 7 /* current_connection */, IntPtr.Zero, out _, out data, out _) != 0) return null;
                var w = new WlanInfo();
                // WLAN_CONNECTION_ATTRIBUTES: stan 4, tryb 4, profil 512, potem WLAN_ASSOCIATION_ATTRIBUTES od 520
                int ssidLen = Math.Clamp(Marshal.ReadInt32(data, 520), 0, 32);
                var ssid = new byte[ssidLen];
                Marshal.Copy(data + 524, ssid, 0, ssidLen);
                w.Ssid = System.Text.Encoding.UTF8.GetString(ssid);
                var bssid = new byte[6];
                Marshal.Copy(data + 560, bssid, 0, 6);
                w.Bssid = string.Join(":", bssid.Select(b => b.ToString("X2")));
                w.Phy = Marshal.ReadInt32(data, 568);
                w.Quality = Marshal.ReadInt32(data, 576);
                w.RxMbps = (uint)Marshal.ReadInt32(data, 580) / 1000.0;
                w.TxMbps = (uint)Marshal.ReadInt32(data, 584) / 1000.0;
                w.Secured = Marshal.ReadInt32(data, 588) != 0;
                w.Auth = Marshal.ReadInt32(data, 596);
                WlanFreeMemory(data);
                data = IntPtr.Zero;

                if (WlanQueryInterface(h, ref guid, 8 /* channel_number */, IntPtr.Zero, out _, out data, out _) == 0)
                {
                    w.Channel = Marshal.ReadInt32(data);
                    WlanFreeMemory(data);
                    data = IntPtr.Zero;
                }
                ReadBss(h, guid, bssid, w);
                return w;
            }
            finally { if (data != IntPtr.Zero) WlanFreeMemory(data); }
        }

        /// <summary>Siła sygnału (dBm) i częstotliwość z listy punktów dostępu - dla podłączonego BSSID.</summary>
        private static void ReadBss(IntPtr h, Guid guid, byte[] bssid, WlanInfo w)
        {
            IntPtr list = IntPtr.Zero;
            try
            {
                if (WlanGetNetworkBssList(h, ref guid, IntPtr.Zero, 3 /* dot11_BSS_type_any */, false, IntPtr.Zero, out list) != 0) return;
                int n = Marshal.ReadInt32(list, 4);
                for (int i = 0; i < n && i < 512; i++)
                {
                    IntPtr e = list + 8 + i * 360;
                    var b = new byte[6];
                    Marshal.Copy(e + 40, b, 0, 6);
                    if (!b.SequenceEqual(bssid)) continue;
                    w.Rssi = Marshal.ReadInt32(e, 56);
                    w.FrequencyMHz = (int)((uint)Marshal.ReadInt32(e, 92) / 1000);
                    break;
                }
            }
            catch { }
            finally { if (list != IntPtr.Zero) WlanFreeMemory(list); }
        }

        [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
        [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, out int valueType);
        [DllImport("wlanapi.dll")] private static extern int WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
    }
}
