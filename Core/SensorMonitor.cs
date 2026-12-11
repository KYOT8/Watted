using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Osobny wątek w tle: co 1 s czyta czujniki i baterię, liczy sumy
    /// i oddaje gotowy <see cref="Snapshot"/> przez zdarzenie.
    /// </summary>
    public sealed class SensorMonitor : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _stop;
        private readonly ManualResetEventSlim _wake = new(false);

        public event Action<Snapshot>? Updated;
        public event Action? Initialized;

        public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>Szybkie odczyty poboru procesora między pełnymi odczytami (dla limitu mocy).</summary>
        public volatile bool FastCpuEnabled;
        public event Action<double?>? FastCpu;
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
            using var battery = new BatteryService();

            // Bateria jest gotowa od razu - pokaż ją, zanim biblioteka czujników skończy wykrywanie
            try
            {
                var early = new Snapshot { Initializing = true, Battery = battery.Read() };
                Updated?.Invoke(early);
            }
            catch (Exception ex) { Log.Write("Early snapshot", ex); }

            var openSw = Stopwatch.StartNew();
            hw.Open();
            long openMs = openSw.ElapsedMilliseconds;
            try { Initialized?.Invoke(); } catch { }

            var perf = new PerfStats(openMs);

            // Urządzenia Bluetooth: skan co 5 s - szybko widać rozłączenie i nowy poziom baterii,
            // a koszt jest mały (czytamy tylko 2 właściwości na urządzenie)
            var peripherals = new List<PeripheralReading>();
            var peripheralsAt = DateTime.MinValue;
            var sw = new Stopwatch();
            bool first = true;
            while (!_stop)
            {
                sw.Restart();
                Snapshot snap;
                if ((DateTime.Now - peripheralsAt).TotalSeconds >= 5)
                {
                    peripheralsAt = DateTime.Now;
                    try { peripherals = Peripherals.Read(); }
                    catch (Exception ex) { Log.Write("Peripherals read", ex); }
                }

                try
                {
                    snap = BuildSnapshot(hw, battery);
                    snap.Peripherals = peripherals;
                }
                catch (Exception ex)
                {
                    Log.Write("BuildSnapshot", ex);
                    snap = new Snapshot { HardwareError = ex.Message };
                }
                long readMs = sw.ElapsedMilliseconds;

                try { Updated?.Invoke(snap); }
                catch (Exception ex) { Log.Write("Updated handler", ex); }

                if (first)
                {
                    first = false;
                    perf.LogStartup(battery.Source);
                }
                perf.Add(readMs);

                var wait = Interval - sw.Elapsed;
                if (wait < TimeSpan.FromMilliseconds(100)) wait = TimeSpan.FromMilliseconds(100);

                // limit mocy: między pełnymi odczytami pobór procesora co 250 ms
                var until = DateTime.UtcNow + wait;
                while (!_stop && FastCpuEnabled)
                {
                    var left = until - DateTime.UtcNow;
                    if (left <= FastInterval) break;
                    if (_wake.Wait(FastInterval)) break;
                    try { FastCpu?.Invoke(hw.ReadCpuPowerFast()); }
                    catch (Exception ex) { Log.Write("Fast CPU handler", ex); }
                }
                var rest = until - DateTime.UtcNow;
                if (rest > TimeSpan.Zero && !_stop) _wake.Wait(rest);
            }
            // hw.Dispose() zamyka bibliotekę i zwalnia sterownik
        }

        /// <summary>Pomiary wydajności zapisywane do logu co minutę (czas odczytu, CPU, RAM).</summary>
        private sealed class PerfStats
        {
            private readonly long _openMs;
            private readonly Process _proc = Process.GetCurrentProcess();
            private TimeSpan _cpuStart;
            private DateTime _wallStart;
            private long _sum, _max;
            private int _n;

            public PerfStats(long openMs)
            {
                _openMs = openMs;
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

            public void Add(long ms)
            {
                _sum += ms; _n++;
                if (ms > _max) _max = ms;
                if (_n < 60) return;
                try
                {
                    _proc.Refresh();
                    var cpu = _proc.TotalProcessorTime - _cpuStart;
                    var wall = DateTime.UtcNow - _wallStart;
                    double cpuPct = cpu.TotalMilliseconds / wall.TotalMilliseconds / Environment.ProcessorCount * 100.0;
                    Log.Write($"perf: odczyt śr. {(double)_sum / _n:0.0} ms, max {_max} ms, CPU {cpuPct:0.00} %, " +
                              $"RAM {_proc.WorkingSet64 / 1048576} MB, prywatna {_proc.PrivateMemorySize64 / 1048576} MB");
                    _cpuStart = _proc.TotalProcessorTime;
                    _wallStart = DateTime.UtcNow;
                }
                catch { }
                _sum = 0; _max = 0; _n = 0;
            }
        }

        private static Snapshot BuildSnapshot(HardwareService hw, BatteryService batteryService)
        {
            var components = hw.Read();

            BatteryReading? battery = null;
            try { battery = batteryService.Read(); }
            catch (Exception ex) { Log.Write("Battery", ex); }

            var snap = new Snapshot
            {
                Components = components,
                Battery = battery,
                HardwareError = hw.InitError,
            };

            var cpus = components.Where(c => c.Kind == ComponentKind.Cpu).ToList();
            var counted = components.Where(c => c.CountsToTotal).ToList();
            snap.CpuPowerMissing = cpus.Count == 0 || cpus.Any(c => c.Watts == null);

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
