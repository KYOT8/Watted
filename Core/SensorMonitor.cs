using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Osobny wątek w tle: czyta czujniki w podanym tempie, liczy sumy i oddaje gotowy <see cref="Snapshot"/> przez zdarzenie.
    /// Źródła, które potrafią odpowiadać długo (bateria, urządzenia Bluetooth), czytane są obok, więc procesor i karta na nie nie czekają.
    /// </summary>
    public sealed class SensorMonitor : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _stop, _hurry, _resumed, _eager, _fastCpu;
        private long _interval = TimeSpan.TicksPerSecond;
        private readonly AutoResetEvent _wake = new(false);

        public event Action<Snapshot>? Updated;

        public TimeSpan Interval
        {
            get => TimeSpan.FromTicks(Interlocked.Read(ref _interval));
            init => _interval = value.Ticks;
        }

        /// <summary>Tempo odczytów. Szybsze działa od razu, nie po dokończeniu długiej przerwy.</summary>
        /// <param name="eager">Test: każda karta przy każdym odczycie, nawet gdy odpowiada wolno.</param>
        public void SetPace(int seconds, bool eager)
        {
            _eager = eager;
            long ticks = seconds * TimeSpan.TicksPerSecond;
            if (Interlocked.Exchange(ref _interval, ticks) > ticks) _wake.Set();
        }

        /// <summary>Świeży odczyt od razu (okno właśnie się pokazało).</summary>
        public void Hurry() { _hurry = true; _wake.Set(); }

        /// <summary>Komputer się wybudził: uchwyt baterii otwieramy od nowa.</summary>
        public void Resumed() { _resumed = true; Hurry(); }

        /// <summary>Szybkie odczyty poboru procesora między pełnymi odczytami (dla limitu mocy).</summary>
        public bool FastCpuEnabled
        {
            get => _fastCpu;
            set { _fastCpu = value; if (value) _wake.Set(); }
        }
        public event Action<double?>? FastCpu;
        private volatile HardwareService? _hw;

        /// <summary>Czujniki procesora i grafiki do informacji diagnostycznych.</summary>
        public string DescribeSensors() => _hw?.Describe() ?? "";

        public static readonly TimeSpan FastInterval = TimeSpan.FromMilliseconds(250);

        public SensorMonitor()
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "Watted.Sensors",
                Priority = ThreadPriority.BelowNormal,
            };
        }

        public void Start() => _thread.Start();

        private void Run()
        {
            using var hw = new HardwareService();
            _hw = hw;
            using var batteryService = new BatteryService();

            // Bateria jest gotowa od razu - pokaż ją, zanim biblioteka czujników skończy wykrywanie
            BatteryReading? firstBattery = null;
            try
            {
                firstBattery = batteryService.Read();
                Updated?.Invoke(new Snapshot { Initializing = true, Battery = firstBattery });
            }
            catch (Exception ex) { Log.Write("Early snapshot", ex); }

            StartupTrace.Mark("wątek czujników");
            var openSw = Stopwatch.StartNew();
            hw.Open();
            long openMs = openSw.ElapsedMilliseconds;
            StartupTrace.Mark("czujniki wykryte");

            var times = hw.Times;
            var perf = new PerfStats(openMs, times);
            var battery = new SideReader<BatteryReading?>("bateria", firstBattery, batteryService.Read);
            var devices = new SideReader<List<PeripheralReading>>("urządzenia", new(), Peripherals.Read);
            devices.Delay(TimeSpan.FromSeconds(1));   // pierwszy odczyt nie dzieli procesora z listą urządzeń

            // płyta główna (wentylatory, temperatury): co 2 s - zmieniają się wolno
            var board = (Fans: new List<FanReading>(), Temps: new List<BoardTempReading>(), Name: "");
            long boardAt = 0;
            int acLine = -1;
            var sw = new Stopwatch();
            bool first = true;
            while (!_stop)
            {
                double since = first ? Interval.TotalSeconds : sw.Elapsed.TotalSeconds;
                sw.Restart();
                _hurry = false;
                hw.Eager = _eager;

                if (_resumed) { _resumed = false; batteryService.Reopen(); battery.Hurry(); }
                int line = PowerStatus.Get().ACLineStatus;
                if (line != acLine) { acLine = line; battery.Hurry(); }   // zasilacz podłączony albo odłączony
                bool slowPace = Interval.TotalSeconds >= 5;
                battery.Start(TimeSpan.FromSeconds(battery.Value is { OnAcPower: false } ? 2 : 5), times);
                // rozłączona mysz albo słuchawki mają zniknąć szybko, ale tylko gdy ktoś na to patrzy
                devices.Start(TimeSpan.FromSeconds(slowPace ? 30 : 5), times);

                Snapshot snap;
                try
                {
                    var components = hw.Read();
                    snap = BuildSnapshot(components, battery.Take(40, times), hw.InitError);
                    snap.Elapsed = since;
                    snap.Peripherals = devices.Take(0, times);
                    if (Environment.TickCount64 - boardAt >= 1900)
                    {
                        boardAt = Environment.TickCount64;
                        try { board = hw.ReadBoard(); }
                        catch (Exception ex) { Log.Write("Board read", ex); }
                    }
                    snap.Fans = board.Fans;
                    snap.BoardTemps = board.Temps;
                    snap.BoardName = board.Name;
                }
                catch (Exception ex)
                {
                    Log.Write("BuildSnapshot", ex);
                    snap = new Snapshot { HardwareError = ex.Message, Elapsed = since };
                }
                double readMs = sw.Elapsed.TotalMilliseconds;

                try { Updated?.Invoke(snap); }
                catch (Exception ex) { Log.Write("Updated handler", ex); }

                if (first)
                {
                    first = false;
                    StartupTrace.FirstRead($"pierwszy odczyt ({readMs:0} ms)");
                    perf.LogStartup(batteryService.Source);
                }
                perf.Add(readMs, Interval.TotalSeconds);

                // przerwa do następnego odczytu; zmiana tempa przerywa ją od razu
                while (!_stop)
                {
                    double due = Math.Max(_hurry ? Math.Min(400, Interval.TotalMilliseconds) : Interval.TotalMilliseconds, readMs + 100);
                    var left = TimeSpan.FromMilliseconds(due) - sw.Elapsed;
                    if (left <= TimeSpan.Zero) break;
                    if (!FastCpuEnabled || left <= FastInterval) { _wake.WaitOne(left); continue; }
                    // limit mocy: między pełnymi odczytami pobór procesora co 250 ms
                    if (_wake.WaitOne(FastInterval)) continue;
                    try { FastCpu?.Invoke(hw.ReadCpuPowerFast()); }
                    catch (Exception ex) { Log.Write("Fast CPU handler", ex); }
                }
            }
            _hw = null;
            battery.Take(1000);   // uchwyt baterii zamykamy dopiero po ostatnim odczycie
            // hw.Dispose() zamyka bibliotekę i zwalnia sterownik
        }

        /// <summary>Pomiary wydajności w dzienniku: po pierwszej minucie, a potem co 5 minut (czas odczytu, źródła, CPU, RAM).</summary>
        private sealed class PerfStats
        {
            private readonly long _openMs;
            private readonly SensorTimes _times;
            private readonly Process _proc = Process.GetCurrentProcess();
            private TimeSpan _cpuStart;
            private DateTime _wallStart;
            private double _sum, _max;
            private int _n;
            private bool _early = true;

            public PerfStats(long openMs, SensorTimes times)
            {
                _openMs = openMs;
                _times = times;
                _cpuStart = _proc.TotalProcessorTime;
                _wallStart = DateTime.UtcNow;
            }

            public void LogStartup(string batterySource)
            {
                try
                {
                    _proc.Refresh();
                    var sinceStart = DateTime.Now - _proc.StartTime;
                    Log.Write($"perf start: pierwszy odczyt {sinceStart.TotalMilliseconds:0} ms od uruchomienia, " +
                              $"wykrywanie czujników {_openMs} ms, bateria: {batterySource}");
                }
                catch { }
            }

            public void Add(double ms, double interval)
            {
                // komputer spał w trakcie odczytu: taki pomiar nic nie mówi i psułby średnią
                if (ms > 60_000)
                {
                    try { _proc.Refresh(); } catch { }
                    Restart();
                    return;
                }
                _sum += ms; _n++;
                if (ms > _max) _max = ms;
                var wall = DateTime.UtcNow - _wallStart;
                if (wall.TotalSeconds < (_early ? 60 : 300)) return;
                _early = false;
                try
                {
                    _proc.Refresh();
                    var cpu = _proc.TotalProcessorTime - _cpuStart;
                    double cpuPct = cpu.TotalMilliseconds / wall.TotalMilliseconds / Environment.ProcessorCount * 100.0;
                    Log.Write($"perf: odczyt co {interval:0} s{(ScreenState.On ? "" : " (ekran zgaszony)")}, śr. {_sum / _n:0.0} ms, max {_max:0} ms " +
                              $"[{_times}], CPU {cpuPct:0.00} %, " +
                              $"RAM {_proc.WorkingSet64 / 1048576} MB, prywatna {_proc.PrivateMemorySize64 / 1048576} MB, " +
                              StartupTrace.RuntimeStats());
                }
                catch { }
                Restart();
            }

            private void Restart()
            {
                _sum = _max = 0;
                _n = 0;
                _times.Clear();
                _wallStart = DateTime.UtcNow;
                try { _cpuStart = _proc.TotalProcessorTime; } catch { }
            }
        }

        private static Snapshot BuildSnapshot(List<ComponentReading> components, BatteryReading? battery, string? error)
        {
            var snap = new Snapshot
            {
                Components = components,
                Battery = battery,
                HardwareError = error,
            };

            var cpus = components.Where(c => c.Kind == ComponentKind.Cpu).ToList();
            var counted = components.Where(c => c.CountsToTotal).ToList();
            snap.CpuPowerMissing = cpus.Count == 0 || cpus.Any(c => c.Watts == null);
            snap.CpuSensorsLimited = cpus.Any(c => c.CpuSensorsLimited);

            double componentsSum = counted.Where(c => c.Watts.HasValue).Sum(c => c.Watts!.Value);
            bool componentsPartial = counted.Any(c => c.Watts == null);

            bool onBattery = battery is { IsDischarging: true, DischargeW: > 0 };
            snap.OnBattery = battery is { IsDischarging: true };

            if (onBattery)
            {
                // Laptop na baterii: bateria mówi ile pobiera CAŁY komputer.
                double systemW = battery!.DischargeW!.Value;
                snap.TotalWatts = systemW;
                snap.TotalLabel = Loc.T("TotalBattery");

                var rest = new ComponentReading
                {
                    Id = "rest",
                    Kind = ComponentKind.Rest,
                    TypeLabel = Loc.T("TypeRest"),
                    Name = Loc.T("RestName"),
                    CountsToTotal = false,
                    IsEstimate = true,
                };
                if (!componentsPartial && counted.Count > 0)
                {
                    rest.Watts = Math.Max(0, systemW - componentsSum);
                    rest.Note = Loc.T("RestNote");
                }
                else
                {
                    rest.Note = Loc.T("RestNoteMissing");
                }
                components.Add(rest);
            }
            else if (counted.Count > 0 && counted.Any(c => c.Watts.HasValue))
            {
                snap.TotalWatts = componentsSum;
                snap.TotalIsPartial = componentsPartial;
                snap.TotalLabel = componentsPartial
                    ? Loc.T("TotalPartial")
                    : Loc.T("TotalSum");
            }
            else
            {
                snap.TotalWatts = null;
                snap.TotalLabel = Loc.T("TotalNone");
            }

            return snap;
        }

        public void Dispose()
        {
            _stop = true;
            _wake.Set();
            if (_thread.IsAlive) _thread.Join(TimeSpan.FromSeconds(3));
        }
    }
}
