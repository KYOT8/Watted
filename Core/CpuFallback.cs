using System;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Zapasowe odczyty procesora, gdy biblioteka czujników nic nie podaje (np. nowe procesory, brak sterownika).
    /// Wszystko pochodzi z samego Windows i nie wymaga sterownika:
    ///  - obciążenie: czasy procesora z jądra (GetSystemTimes),
    ///  - pobór: liczniki "Energy Meter" (RAPL, te same, z których korzysta Menedżer zadań),
    ///  - temperatura: strefa termiczna ACPI (przybliżona, nie każdy komputer ją podaje),
    ///  - taktowanie: licznik "Processor Information" (jak "Szybkość" w Menedżerze zadań).
    /// Używać tylko z wątku czujników (wolne przygotowanie liczników i WMI idą osobno w tle).
    /// </summary>
    internal static class CpuFallback
    {
        // ------------------------------------------------------------------ obciążenie

        private static long _idle, _kernel, _user;
        private static bool _haveTimes;
        private static double? _lastLoad;
        private static DateTime _loadAt;

        public static double? Load()
        {
            try
            {
                // co najmniej 0,5 s między próbkami - przy szybkim odczycie (limit mocy) zostaje poprzednia wartość
                if (_haveTimes && (DateTime.UtcNow - _loadAt).TotalMilliseconds < 500) return _lastLoad;
                if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
                double? result = null;
                if (_haveTimes)
                {
                    long di = idle - _idle, dk = kernel - _kernel, du = user - _user;
                    long total = dk + du; // czas jądra zawiera już czas bezczynności
                    if (total > 0) result = Math.Clamp((total - di) * 100.0 / total, 0, 100);
                }
                _idle = idle; _kernel = kernel; _user = user;
                _haveTimes = true;
                _loadAt = DateTime.UtcNow;
                if (result != null) _lastLoad = result;
                return _lastLoad;
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------ tworzenie liczników w tle
        // Pierwsze użycie kategorii liczników Windows potrafi trwać kilka sekund (system wczytuje jej opis),
        // a zapytanie WMI o temperaturę - setki milisekund. Wątek czujników na to nie czeka: liczniki
        // powstają w tle, a do tego czasu dana wartość jest po prostu pusta.

        private static void InBackground(ref int started, string what, Action init)
        {
            if (Interlocked.Exchange(ref started, 1) != 0) return;
            var t = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                try { init(); }
                catch (Exception ex) { Log.Write(what, ex); }
                if (sw.ElapsedMilliseconds > 500) Log.Write($"{what}: przygotowanie {sw.ElapsedMilliseconds} ms (w tle)");
            })
            { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Watted " + what };
            t.Start();
        }

        // ------------------------------------------------------------------ pobór (Energy Meter)

        private static PerformanceCounter? _pkg, _gfx;
        private static volatile bool _meterReady;
        private static int _meterStarted;

        private static void EnsureMeter() => InBackground(ref _meterStarted, "Energy Meter", () =>
        {
            try
            {
                if (!PerformanceCounterCategory.Exists("Energy Meter")) { Log.Write("Energy Meter: brak liczników"); return; }
                var names = new PerformanceCounterCategory("Energy Meter").GetInstanceNames();
                Log.Write("Energy Meter: " + string.Join(", ", names));
                var pkg = names.FirstOrDefault(n => n.Contains("pkg", StringComparison.OrdinalIgnoreCase))
                          ?? names.FirstOrDefault(n => n.Contains("package", StringComparison.OrdinalIgnoreCase) &&
                                                       !n.Contains("pp0", StringComparison.OrdinalIgnoreCase) &&
                                                       !n.Contains("pp1", StringComparison.OrdinalIgnoreCase) &&
                                                       !n.Contains("dram", StringComparison.OrdinalIgnoreCase));
                var gfx = names.FirstOrDefault(n => n.Contains("pp1", StringComparison.OrdinalIgnoreCase))
                          ?? names.FirstOrDefault(n => n.Contains("gfx", StringComparison.OrdinalIgnoreCase) ||
                                                       n.Contains("gpu", StringComparison.OrdinalIgnoreCase) ||
                                                       n.Contains("graphics", StringComparison.OrdinalIgnoreCase));
                if (pkg != null)
                {
                    var c = new PerformanceCounter("Energy Meter", "Power", pkg, true);
                    c.NextValue(); // pierwsza wartość bywa zerem
                    _pkg = c;
                }
                if (gfx != null)
                {
                    Log.Write("Energy Meter iGPU: " + gfx);
                    var c = new PerformanceCounter("Energy Meter", "Power", gfx, true);
                    c.NextValue();
                    _gfx = c;
                }
            }
            finally { _meterReady = true; }
        });

        public static double? PackagePower()
        {
            EnsureMeter();
            if (!_meterReady || _pkg is not { } pkg) return null;
            try
            {
                double w = pkg.NextValue() / 1000.0;   // miliwaty
                return w is > 0.05 and < 1000 ? w : null;
            }
            catch (Exception ex)
            {
                Log.Write("Energy Meter", ex);
                pkg.Dispose();
                _pkg = null;
                return null;
            }
        }

        /// <summary>Pobór zintegrowanej grafiki z liczników "Energy Meter" (domena RAPL PP1), jeśli Windows ją podaje.</summary>
        public static double? GraphicsPower()
        {
            EnsureMeter();
            if (!_meterReady || _gfx is not { } gfx) return null;
            try
            {
                double w = gfx.NextValue() / 1000.0;
                return w is >= 0 and < 500 ? w : null;
            }
            catch (Exception ex)
            {
                Log.Write("Energy Meter iGPU", ex);
                gfx.Dispose();
                _gfx = null;
                return null;
            }
        }

        // ------------------------------------------------------------------ taktowanie (licznik Windows)

        private static PerformanceCounter? _perf, _freq;
        private static volatile bool _clockReady;
        private static int _clockStarted;
        private static bool _clockFailed;
        private static double? _lastClock;
        private static DateTime _clockAt = DateTime.MinValue;

        private static void EnsureClock() => InBackground(ref _clockStarted, "CPU clock counter", () =>
        {
            try
            {
                if (!PerformanceCounterCategory.Exists("Processor Information"))
                {
                    Log.Write("CPU clock: brak licznika Processor Information");
                    return;
                }
                var perf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                var freq = new PerformanceCounter("Processor Information", "Processor Frequency", "_Total", true);
                perf.NextValue(); // pierwsza próbka licznika szybkości jest zawsze 0
                _freq = freq;
                _perf = perf;
            }
            finally { _clockReady = true; }
        });

        /// <summary>
        /// Rzeczywiste taktowanie procesora bez sterownika: częstotliwość bazowa × "% Processor Performance"
        /// (licznik może przekraczać 100 % w trybie turbo). To ta sama wartość, co "Szybkość" w Menedżerze zadań.
        /// </summary>
        public static double? ClockMHz()
        {
            if (_clockFailed) return null;
            EnsureClock();
            if (!_clockReady) return null;
            if (_perf is not { } perfCounter || _freq is not { } freqCounter) { _clockFailed = true; return null; }
            if ((DateTime.UtcNow - _clockAt).TotalMilliseconds < 500) return _lastClock;
            _clockAt = DateTime.UtcNow;
            try
            {
                double perf = perfCounter.NextValue();
                double freq = freqCounter.NextValue();
                if (perf <= 0 || freq <= 0) return _lastClock = null;
                double mhz = freq * perf / 100.0;
                return _lastClock = mhz is > 100 and < 9000 ? mhz : null;
            }
            catch (Exception ex)
            {
                _clockFailed = true;
                Log.Write("CPU clock counter", ex);
                return _lastClock = null;
            }
        }

        // ------------------------------------------------------------------ temperatura (ACPI)

        private static DateTime _tempAt = DateTime.MinValue;
        private static double? _lastTemp;
        private static bool _zonesFailed;
        private static PerformanceCounter[]? _zones;
        private static volatile bool _zonesReady;
        private static int _zonesStarted;
        private static double? _firstTemp;
        private static bool _tempMoves;

        private static void EnsureZones() => InBackground(ref _zonesStarted, "Thermal zone counters", () =>
        {
            try
            {
                if (!PerformanceCounterCategory.Exists("Thermal Zone Information")) return;
                var cat = new PerformanceCounterCategory("Thermal Zone Information");
                var names = cat.GetInstanceNames();
                bool precise = cat.CounterExists("High Precision Temperature");
                var zones = names.Select(n => new PerformanceCounter("Thermal Zone Information",
                    precise ? "High Precision Temperature" : "Temperature", n, true)).ToArray();
                if (zones.Length == 0) return;
                Log.Write("Thermal zones: " + string.Join(", ", names));
                _zones = zones;
            }
            finally { _zonesReady = true; }
        });

        /// <summary>
        /// Temperatura ze stref termicznych ACPI (przybliżona - czujnik płyty / okolic procesora, nie sam rdzeń).
        /// Najpierw licznik Windows "Thermal Zone Information" (odświeżany na bieżąco), potem WMI.
        /// Pokazujemy ją dopiero, gdy choć raz się zmieniła - część laptopów podaje tam stałą wartość.
        /// </summary>
        public static double? Temperature()
        {
            if ((DateTime.UtcNow - _tempAt).TotalSeconds < 2) return _lastTemp;
            EnsureZones();
            if (!_zonesReady) return _lastTemp;   // liczniki jeszcze powstają
            _tempAt = DateTime.UtcNow;
            double? best = ZonesFromCounters() ?? ZonesFromWmi();
            if (best == null) return _lastTemp = null;
            if (_firstTemp == null) _firstTemp = best;
            else if (Math.Abs(_firstTemp.Value - best.Value) >= 0.5) _tempMoves = true;
            return _lastTemp = _tempMoves ? best : null;
        }

        private static double? ZonesFromCounters()
        {
            if (_zonesFailed || _zones is not { } zones) return null;
            try
            {
                double? best = null;
                foreach (var z in zones)
                {
                    double raw = z.NextValue();
                    // "High Precision Temperature" w dziesiątych częściach kelwina, "Temperature" w kelwinach
                    double kelvin = z.CounterName.StartsWith("High", StringComparison.Ordinal) ? raw / 10.0 : raw;
                    double c = kelvin - 273.15;
                    if (c is > 5 and < 115 && (best == null || c > best)) best = c;
                }
                return best;
            }
            catch (Exception ex)
            {
                _zonesFailed = true;
                Log.Write("Thermal zone counters", ex);
                return null;
            }
        }

        // WMI jest wolne - zapytanie idzie w tle, a odczyt bierze ostatni gotowy wynik
        private static int _wmiFailures;
        private static double _wmiTemp = double.NaN;
        private static int _wmiBusy;

        private static double? ZonesFromWmi()
        {
            // po kilku nieudanych próbach rezygnujemy
            if (Volatile.Read(ref _wmiFailures) >= 3) return null;
            if (Interlocked.CompareExchange(ref _wmiBusy, 1, 0) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        double? v = QueryWmiTemperature();
                        if (v == null) Interlocked.Increment(ref _wmiFailures);
                        Volatile.Write(ref _wmiTemp, v ?? double.NaN);
                    }
                    catch
                    {
                        // np. brak biblioteki WMI - błąd w wątku z puli zamknąłby cały program
                        Interlocked.Exchange(ref _wmiFailures, 3);
                    }
                    finally { Volatile.Write(ref _wmiBusy, 0); }
                });
            }
            double t = Volatile.Read(ref _wmiTemp);
            return double.IsNaN(t) ? null : t;
        }

        private static double? QueryWmiTemperature()
        {
            try
            {
                double? best = null;
                using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                using var results = searcher.Get();
                foreach (ManagementBaseObject o in results)
                {
                    using (o)
                    {
                        if (o["CurrentTemperature"] is not { } raw) continue;
                        double c = Convert.ToDouble(raw) / 10.0 - 273.15;
                        if (c is > 5 and < 115 && (best == null || c > best)) best = c;
                    }
                }
                return best;
            }
            catch { return null; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    }
}
