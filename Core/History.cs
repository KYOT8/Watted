using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Watted.Core
{
    /// <summary>Jedna minuta historii (średnie z odczytów w tej minucie).</summary>
    public sealed class HistoryRow
    {
        public DateTime Time;
        public double? Total, Cpu, Gpu, Igpu, Rest, CpuTemp, GpuTemp, CpuLoad, GpuLoad, Battery;
        public bool OnBattery;
        public int Samples;
    }

    /// <summary>Stan baterii laptopa z jednego dnia (do wykresu zużycia baterii).</summary>
    public sealed class BatteryDay
    {
        public DateTime Day;
        public double? DesignWh, FullWh, Health;
        public int? Cycles;
    }

    public sealed class HistorySummary
    {
        public DateTime Day;
        public double EnergyWh;
        public double? AvgW, MaxW;
        public int Minutes;
    }

    /// <summary>
    /// Historia poboru - TYLKO gdy użytkownik ją włączy. Co minutę zapisuje średnie do pliku CSV
    /// (%AppData%\Watted\history\RRRR-MM-DD.csv, ok. 100 KB na dzień). Pliki starsze niż
    /// wybrany okres są usuwane.
    /// </summary>
    public sealed class HistoryRecorder
    {
        public static string Folder => Path.Combine(Log.Folder, "history");

        private const string Header = "time,total,cpu,gpu,igpu,rest,cpu_temp,gpu_temp,cpu_load,gpu_load,battery,on_battery,samples";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private DateTime _minute = DateTime.MinValue;
        private readonly Acc _total = new(), _cpu = new(), _gpu = new(), _igpu = new(), _rest = new(),
                             _cpuTemp = new(), _gpuTemp = new(), _cpuLoad = new(), _gpuLoad = new(), _battery = new();
        private bool _onBattery;
        private int _samples;
        private DateTime _lastCleanup = DateTime.MinValue;

        public bool Enabled { get; set; }
        public int KeepDays { get; set; } = 30;

        private sealed class Acc
        {
            private double _sum, _time;
            public void Add(double? v, double seconds) { if (v.HasValue) { _sum += v.Value * seconds; _time += seconds; } }
            public double? Avg => _time > 0 ? _sum / _time : null;
            public void Reset() { _sum = _time = 0; }
        }

        public void Add(Snapshot snap)
        {
            if (!Enabled || snap.Initializing) return;

            var now = DateTime.Now;
            var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
            if (_minute != DateTime.MinValue && minute != _minute) Flush();
            _minute = minute;

            var comps = snap.Components;
            // odczyty bywają co sekundę i co kilkanaście sekund - do średniej liczy się czas, nie liczba
            double sec = Math.Clamp(snap.Elapsed, 0.2, 60);
            _total.Add(snap.TotalWatts, sec);
            _cpu.Add(Sum(comps, c => c.Kind == ComponentKind.Cpu), sec);
            _gpu.Add(Sum(comps, c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu), sec);
            _igpu.Add(Sum(comps, c => c.Kind == ComponentKind.Gpu && c.IsIntegratedGpu), sec);
            _rest.Add(comps.FirstOrDefault(c => c.Kind == ComponentKind.Rest)?.Watts, sec);
            _cpuTemp.Add(Max(comps, c => c.Kind == ComponentKind.Cpu, c => c.TemperatureC), sec);
            _gpuTemp.Add(Max(comps, c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu, c => c.TemperatureC), sec);
            _cpuLoad.Add(Max(comps, c => c.Kind == ComponentKind.Cpu, c => c.LoadPercent), sec);
            _gpuLoad.Add(Max(comps, c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu, c => c.LoadPercent), sec);
            _battery.Add(snap.Battery?.ChargePercent, sec);
            _onBattery |= snap.OnBattery;
            _samples++;
        }

        /// <summary>Zapisuje bieżącą minutę (wywoływane też przy zamykaniu programu).</summary>
        public void Flush()
        {
            if (_samples == 0 || _minute == DateTime.MinValue) return;
            try
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, _minute.ToString("yyyy-MM-dd", Inv) + ".csv");
                var sb = new StringBuilder();
                if (!File.Exists(path)) sb.AppendLine(Header);
                sb.Append(_minute.ToString("yyyy-MM-dd HH:mm", Inv)).Append(',')
                  .Append(N(_total.Avg)).Append(',').Append(N(_cpu.Avg)).Append(',').Append(N(_gpu.Avg)).Append(',')
                  .Append(N(_igpu.Avg)).Append(',').Append(N(_rest.Avg)).Append(',')
                  .Append(N(_cpuTemp.Avg)).Append(',').Append(N(_gpuTemp.Avg)).Append(',')
                  .Append(N(_cpuLoad.Avg)).Append(',').Append(N(_gpuLoad.Avg)).Append(',')
                  .Append(N(_battery.Avg)).Append(',').Append(_onBattery ? '1' : '0').Append(',')
                  .Append(_samples.ToString(Inv)).AppendLine();
                File.AppendAllText(path, sb.ToString());
            }
            catch (Exception ex) { Log.Write("History write", ex); }

            foreach (var a in new[] { _total, _cpu, _gpu, _igpu, _rest, _cpuTemp, _gpuTemp, _cpuLoad, _gpuLoad, _battery }) a.Reset();
            _onBattery = false;
            _samples = 0;

            if ((DateTime.Now - _lastCleanup).TotalHours >= 6) Cleanup();
        }

        // ================================================================== zużycie baterii (raz dziennie)

        private DateTime _batteryDay = DateTime.MinValue;
        private double? _batteryFull;

        /// <summary>
        /// Zapisuje kondycję baterii laptopa (raz dziennie albo gdy zmieni się pojemność).
        /// Tylko przy włączonej historii - bez zgody użytkownika nic nie trafia na dysk.
        /// </summary>
        public void AddBattery(BatteryReading b)
        {
            if (!Enabled || b.HealthPercent == null) return;
            var today = DateTime.Today;
            if (today == _batteryDay && Equals(_batteryFull, Math.Round(b.FullChargeWh ?? 0, 2)) && File.Exists(BatteryFile)) return;
            _batteryDay = today;
            _batteryFull = Math.Round(b.FullChargeWh ?? 0, 2);

            try
            {
                Directory.CreateDirectory(Folder);
                var rows = LoadBattery().Where(r => r.Day != today).ToList();
                rows.Add(new BatteryDay { Day = today, DesignWh = b.DesignWh, FullWh = b.FullChargeWh, Health = b.HealthPercent, Cycles = b.CycleCount });
                var sb = new StringBuilder("day,design_wh,full_wh,health,cycles\n");
                foreach (var r in rows.OrderBy(r => r.Day))
                    sb.Append(r.Day.ToString("yyyy-MM-dd", Inv)).Append(',').Append(N(r.DesignWh)).Append(',').Append(N(r.FullWh))
                      .Append(',').Append(N(r.Health)).Append(',').Append(r.Cycles?.ToString(Inv) ?? "").Append('\n');
                File.WriteAllText(BatteryFile, sb.ToString());
            }
            catch (Exception ex) { Log.Write("Battery history write", ex); }
        }

        private static string BatteryFile => Path.Combine(Folder, "battery.csv");

        public static List<BatteryDay> LoadBattery()
        {
            var list = new List<BatteryDay>();
            if (!File.Exists(BatteryFile)) return list;
            try
            {
                foreach (var line in File.ReadAllLines(BatteryFile))
                {
                    if (line.StartsWith("day")) continue;
                    var p = line.Split(',');
                    if (p.Length < 5 || !DateTime.TryParseExact(p[0], "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d)) continue;
                    list.Add(new BatteryDay
                    {
                        Day = d, DesignWh = P(p[1]), FullWh = P(p[2]), Health = P(p[3]),
                        Cycles = int.TryParse(p[4], NumberStyles.Integer, Inv, out var c) ? c : null,
                    });
                }
            }
            catch (Exception ex) { Log.Write("Battery history read", ex); }
            return list;
        }

        public void Cleanup()
        {
            _lastCleanup = DateTime.Now;
            if (KeepDays <= 0 || !Directory.Exists(Folder)) return;
            var limit = DateTime.Today.AddDays(-KeepDays);
            foreach (var f in Directory.GetFiles(Folder, "*.csv"))
            {
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d) && d < limit)
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }

        private static string N(double? v) => v.HasValue ? Math.Round(v.Value, 2).ToString(Inv) : "";

        private static double? Sum(List<ComponentReading> c, Func<ComponentReading, bool> f)
        {
            double sum = 0; bool any = false;
            foreach (var x in c) if (f(x) && x.Watts.HasValue) { sum += x.Watts.Value; any = true; }
            return any ? sum : null;
        }

        private static double? Max(List<ComponentReading> c, Func<ComponentReading, bool> f, Func<ComponentReading, double?> v)
        {
            double? max = null;
            foreach (var x in c) if (f(x) && v(x) is { } y && (max == null || y > max)) max = y;
            return max;
        }

        // ================================================================== odczyt

        public static List<HistoryRow> LoadDay(DateTime day)
        {
            var list = new List<HistoryRow>();
            var path = Path.Combine(Folder, day.ToString("yyyy-MM-dd", Inv) + ".csv");
            if (!File.Exists(path)) return list;
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                string? line;
                while ((line = sr.ReadLine()) != null)
                {
                    if (line.StartsWith("time")) continue;
                    var p = line.Split(',');
                    if (p.Length < 13) continue;
                    if (!DateTime.TryParseExact(p[0], "yyyy-MM-dd HH:mm", Inv, DateTimeStyles.None, out var t)) continue;
                    list.Add(new HistoryRow
                    {
                        Time = t,
                        Total = P(p[1]), Cpu = P(p[2]), Gpu = P(p[3]), Igpu = P(p[4]), Rest = P(p[5]),
                        CpuTemp = P(p[6]), GpuTemp = P(p[7]), CpuLoad = P(p[8]), GpuLoad = P(p[9]), Battery = P(p[10]),
                        OnBattery = p[11] == "1",
                        Samples = int.TryParse(p[12], NumberStyles.Integer, Inv, out var s) ? s : 0,
                    });
                }
            }
            catch (Exception ex) { Log.Write("History read", ex); }
            return list;
        }

        public static HistorySummary Summarize(DateTime day, List<HistoryRow> rows)
        {
            var totals = rows.Where(r => r.Total.HasValue).Select(r => r.Total!.Value).ToList();
            return new HistorySummary
            {
                Day = day.Date,
                EnergyWh = totals.Sum() / 60.0, // każdy wiersz = 1 minuta
                AvgW = totals.Count > 0 ? totals.Average() : null,
                MaxW = totals.Count > 0 ? totals.Max() : null,
                Minutes = rows.Count,
            };
        }

        public static void DeleteAll()
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.GetFiles(Folder, "*.csv"))
            {
                try { File.Delete(f); } catch (Exception ex) { Log.Write("History delete", ex); }
            }
        }

        /// <summary>Eksport zakresu dni do jednego CSV w formacie dla Excela w danym języku.</summary>
        public static void Export(string path, DateTime from, DateTime to)
        {
            bool pl = Loc.Lang == "pl";
            char sep = pl ? ';' : ',';
            var culture = Loc.Culture;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(sep, pl
                ? new[] { "Czas", "Łącznie [W]", "CPU [W]", "GPU [W]", "iGPU [W]", "Reszta [W]", "CPU [°C]", "GPU [°C]", "CPU [%]", "GPU [%]", "Bateria [%]", "Na baterii" }
                : new[] { "Time", "Total [W]", "CPU [W]", "GPU [W]", "iGPU [W]", "Rest [W]", "CPU [°C]", "GPU [°C]", "CPU [%]", "GPU [%]", "Battery [%]", "On battery" }));

            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            {
                foreach (var r in LoadDay(d))
                {
                    string F(double? v) => v.HasValue ? v.Value.ToString("0.##", culture) : "";
                    sb.AppendLine(string.Join(sep, new[]
                    {
                        r.Time.ToString("yyyy-MM-dd HH:mm", Inv), F(r.Total), F(r.Cpu), F(r.Gpu), F(r.Igpu), F(r.Rest),
                        F(r.CpuTemp), F(r.GpuTemp), F(r.CpuLoad), F(r.GpuLoad), F(r.Battery), r.OnBattery ? "1" : "0",
                    }));
                }
            }
            // BOM, żeby Excel poprawnie pokazał polskie znaki
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static double? P(string s) =>
            double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : null;
    }
}
