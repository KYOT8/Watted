using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace Watted.Core
{
    /// <summary>
    /// Odczyt CPU i GPU przez LibreHardwareMonitorLib.
    /// Wszystkie metody wywoływać z JEDNEGO wątku (wątku czujników).
    ///
    /// Nazwy czujników różnią się między producentami i wersjami biblioteki, więc są dopasowywane
    /// heurystycznie. Dopasowanie liczymy raz i zapamiętujemy ("plan") - co sekundę odczytujemy tylko
    /// wartości wybranych czujników. Plan jest odświeżany co 30 s albo szybciej, gdy czujnik zniknie.
    /// </summary>
    public sealed class HardwareService : IDisposable
    {
        private Computer? _computer;
        private readonly Dictionary<string, object> _plans = new();
        private int _tick;

        public string? InitError { get; private set; }
        public bool IsOpen => _computer != null;

        public void Open()
        {
            try
            {
                var c = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                };
                c.Open();
                _computer = c;
            }
            catch (Exception ex)
            {
                InitError = ex.Message;
                Log.Write("LHM Open", ex);
            }
        }

        public List<ComponentReading> Read()
        {
            _tick++;
            var result = new List<ComponentReading>(4);
            if (_computer == null) return result;

            IList<IHardware> hardware;
            try { hardware = _computer.Hardware; }
            catch (Exception ex) { Log.Write("LHM Hardware", ex); return result; }

            foreach (var hw in hardware)
            {
                try
                {
                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            UpdateRecursive(hw);
                            result.Add(ReadCpu(hw));
                            break;
                        case HardwareType.GpuNvidia:
                        case HardwareType.GpuAmd:
                        case HardwareType.GpuIntel:
                            UpdateRecursive(hw);
                            result.Add(ReadGpu(hw));
                            break;
                    }
                }
                catch (Exception ex)
                {
                    // Jeden wadliwy czujnik nie może wyłożyć całej aplikacji
                    Log.Write($"Read {SafeName(hw)}", ex);
                }
            }

            // CPU na górze, potem dedykowane GPU, na końcu zintegrowane
            result.Sort(static (a, b) =>
            {
                int c = a.Kind.CompareTo(b.Kind);
                if (c != 0) return c;
                c = a.IsIntegratedGpu.CompareTo(b.IsIntegratedGpu);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        /// <summary>
        /// Szybki odczyt samego poboru procesora (do limitu mocy, kilka razy na sekundę).
        /// Odświeża tylko procesor, bez GPU - trwa ułamek milisekundy.
        /// </summary>
        public double? ReadCpuPowerFast()
        {
            if (_computer == null) return null;
            try
            {
                foreach (var hw in _computer.Hardware)
                {
                    if (hw.HardwareType != HardwareType.Cpu) continue;
                    if (!_plans.TryGetValue(hw.Identifier.ToString(), out var o) || o is not CpuPlan plan) return null;
                    hw.Update();
                    return ValidNonZero(plan.Package?.Raw());
                }
            }
            catch (Exception ex) { Log.Write("Fast CPU read", ex); }
            return null;
        }

        private static void UpdateRecursive(IHardware hw)
        {
            hw.Update();
            foreach (var sub in hw.SubHardware)
            {
                try { UpdateRecursive(sub); } catch { /* ignoruj */ }
            }
        }

        private static List<ISensor> AllSensors(IHardware hw)
        {
            var list = new List<ISensor>(hw.Sensors);
            foreach (var sub in hw.SubHardware) list.AddRange(AllSensors(sub));
            return list;
        }

        private bool NeedsRebuild(int builtAt, bool anyMissing) =>
            _tick - builtAt >= 30 || (anyMissing && _tick - builtAt >= 5);

        // ================================================================== wybór czujników

        private enum PickMode { First, Sum, Max }

        /// <summary>Zapamiętany wybór jednego lub kilku czujników.</summary>
        private sealed class Pick
        {
            private readonly ISensor[] _sensors;
            private readonly PickMode _mode;

            public Pick(ISensor[] sensors, PickMode mode) { _sensors = sensors; _mode = mode; }

            public float? Raw()
            {
                switch (_mode)
                {
                    case PickMode.First:
                        return Finite(_sensors[0].Value);
                    case PickMode.Sum:
                        float sum = 0;
                        foreach (var s in _sensors)
                        {
                            var v = Finite(s.Value);
                            if (v == null) return null;
                            sum += v.Value;
                        }
                        return sum;
                    default:
                        float? max = null;
                        foreach (var s in _sensors)
                        {
                            var v = Finite(s.Value);
                            if (v != null && (max == null || v > max)) max = v;
                        }
                        return max;
                }
            }

            private static float? Finite(float? v) => v.HasValue && float.IsFinite(v.Value) ? v : null;
        }

        /// <summary>Pierwszy czujnik o jednej z nazw (w podanej kolejności), który teraz daje poprawną wartość.</summary>
        private static Pick? ByNames(List<ISensor> sensors, Func<float?, double?> validate, params string[] names)
        {
            foreach (var n in names)
                foreach (var s in sensors)
                    if (s.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && validate(s.Value) != null)
                        return new Pick(new[] { s }, PickMode.First);
            return null;
        }

        private static Pick? ByContains(List<ISensor> sensors, Func<float?, double?> validate, string part)
        {
            foreach (var s in sensors)
                if (s.Name.Contains(part, StringComparison.OrdinalIgnoreCase) && validate(s.Value) != null)
                    return new Pick(new[] { s }, PickMode.First);
            return null;
        }

        private static Pick? MaxOf(IEnumerable<ISensor> sensors)
        {
            var arr = sensors.ToArray();
            return arr.Length > 0 ? new Pick(arr, PickMode.Max) : null;
        }

        // ================================================================== CPU

        private static readonly Regex AmdCoreRegex = new(@"^Core\s*#\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private sealed class CpuPlan
        {
            public string Name = "";
            public int BuiltAt;
            public Pick? Package, Cores, Gfx, Temp, Load;
        }

        private ComponentReading ReadCpu(IHardware hw)
        {
            string id = hw.Identifier.ToString();
            var plan = _plans.TryGetValue(id, out var o) ? (CpuPlan)o : null;
            if (plan == null) { plan = BuildCpuPlan(hw); _plans[id] = plan; }

            var r = EvaluateCpu(id, plan);
            bool missing = r.Watts == null || r.TemperatureC == null || r.LoadPercent == null;
            if (NeedsRebuild(plan.BuiltAt, missing))
            {
                plan = BuildCpuPlan(hw);
                _plans[id] = plan;
                r = EvaluateCpu(id, plan);
            }
            return r;
        }

        private CpuPlan BuildCpuPlan(IHardware hw)
        {
            var sensors = AllSensors(hw);
            var power = sensors.Where(s => s.SensorType == SensorType.Power).ToList();
            var plan = new CpuPlan { Name = CleanName(hw.Name), BuiltAt = _tick };

            // Pobór całego układu: "CPU Package" (Intel), "Package" (AMD)
            plan.Package = ByNames(power, ValidNonZero, "CPU Package", "Package") ?? ByContains(power, ValidNonZero, "Package");

            // Rdzenie: Intel podaje "CPU Cores", AMD - każdy rdzeń osobno ("Core #1"...)
            plan.Cores = ByNames(power, ValidNonZero, "CPU Cores", "Cores", "IA Cores");
            if (plan.Cores == null)
            {
                var perCore = power.Where(s => AmdCoreRegex.IsMatch(s.Name)).ToArray();
                if (perCore.Length > 0) plan.Cores = new Pick(perCore, PickMode.Sum);
            }

            // Zintegrowana grafika w obrębie CPU: "CPU Graphics" (Intel), czasem "GPU"/"Graphics"
            var gfx = power.FirstOrDefault(s =>
                s.Name.Contains("Graphics", StringComparison.OrdinalIgnoreCase) ||
                s.Name.Equals("GPU", StringComparison.OrdinalIgnoreCase) ||
                s.Name.Equals("CPU GT", StringComparison.OrdinalIgnoreCase));
            if (gfx != null) plan.Gfx = new Pick(new[] { gfx }, PickMode.First);

            var temps = sensors.Where(s => s.SensorType == SensorType.Temperature &&
                                           !s.Name.Contains("Distance", StringComparison.OrdinalIgnoreCase) &&
                                           !s.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase)).ToList();
            plan.Temp = ByNames(temps, ValidTemp, "CPU Package", "Package", "Core (Tctl/Tdie)", "Tctl/Tdie",
                                "Core (Tctl)", "Tctl", "Tdie", "Core Max", "Core Average")
                        ?? MaxOf(temps.Where(s => s.Name.Contains("CCD", StringComparison.OrdinalIgnoreCase)))
                        ?? MaxOf(temps);

            var loads = sensors.Where(s => s.SensorType == SensorType.Load).ToList();
            plan.Load = ByNames(loads, ValidLoad, "CPU Total", "Total") ?? ByContains(loads, ValidLoad, "Total");
            return plan;
        }

        private static ComponentReading EvaluateCpu(string id, CpuPlan p)
        {
            var r = new ComponentReading
            {
                Id = id,
                Kind = ComponentKind.Cpu,
                TypeLabel = Loc.T("TypeCpu"),
                Name = p.Name,
                CountsToTotal = true,
            };

            // Bez dostępu do MSR (brak PawnIO) biblioteka zwraca 0 zamiast null.
            // Działający procesor nigdy nie pobiera 0 W, więc 0 traktujemy jako brak danych.
            r.Watts = ValidNonZero(p.Package?.Raw());

            var cores = ValidNonZero(p.Cores?.Raw());
            if (cores != null) r.Details.Add(new DetailReading(Loc.T("DetCores"), cores));
            if (p.Gfx != null && r.Watts != null) r.Details.Add(new DetailReading(Loc.T("DetIgpu"), Valid(p.Gfx.Raw())));

            if (r.Watts == null)
                r.Note = SystemChecks.PawnIoInstalledCached
                    ? Loc.T("NoteCpuNoSensor")
                    : Loc.T("NoteCpuNeedsPawn");

            r.TemperatureC = ValidTemp(p.Temp?.Raw());
            r.LoadPercent = ValidLoad(p.Load?.Raw());
            return r;
        }

        // ================================================================== GPU

        // Dedykowane Intel Arc: A310/A380/A580/A750/A770, A370M..., B570/B580, Pro A60...
        // Zintegrowane Core Ultra nazywają się np. "Intel(R) Arc(TM) Graphics" lub "Arc 140V GPU".
        private static readonly Regex IntelDiscreteRegex =
            new(@"Arc.*\b(Pro\s+)?[AB]\d{2,3}[A-Z]?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex AmdDiscreteRegex =
            new(@"\bRX\s*\d|\bRX\s*Vega|Radeon\s+(Pro|PRO)\b|Radeon\s+VII|FirePro|Instinct|\bR[579]\s+\d{3}|\bHD\s*\d{4}",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsIntegratedGpu(HardwareType type, string name)
        {
            switch (type)
            {
                case HardwareType.GpuNvidia:
                    return false;
                case HardwareType.GpuIntel:
                    return !IntelDiscreteRegex.IsMatch(name);
                case HardwareType.GpuAmd:
                    // "AMD Radeon(TM) Graphics", "Radeon 780M", "Radeon Vega 8 Graphics", "Radeon 8060S"...
                    // APU Ryzen 2000/3000 nazywały się "Radeon RX Vega 11 Graphics" - to nadal iGPU
                    if (name.Contains("Vega", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("Graphics", StringComparison.OrdinalIgnoreCase))
                        return true;
                    return !AmdDiscreteRegex.IsMatch(name);
                default:
                    return false;
            }
        }

        private sealed class GpuPlan
        {
            public string Name = "";
            public bool Integrated;
            public int BuiltAt;
            public Pick? Power, Temp, Load;
        }

        private ComponentReading ReadGpu(IHardware hw)
        {
            string id = hw.Identifier.ToString();
            var plan = _plans.TryGetValue(id, out var o) ? (GpuPlan)o : null;
            if (plan == null) { plan = BuildGpuPlan(hw); _plans[id] = plan; }

            var r = EvaluateGpu(id, plan);
            bool missing = r.Watts == null || r.TemperatureC == null || r.LoadPercent == null;
            if (NeedsRebuild(plan.BuiltAt, missing))
            {
                plan = BuildGpuPlan(hw);
                _plans[id] = plan;
                r = EvaluateGpu(id, plan);
            }
            return r;
        }

        private GpuPlan BuildGpuPlan(IHardware hw)
        {
            var sensors = AllSensors(hw);
            var name = CleanName(hw.Name);
            var plan = new GpuPlan
            {
                Name = name,
                Integrated = IsIntegratedGpu(hw.HardwareType, name),
                BuiltAt = _tick,
            };

            var power = sensors.Where(s => s.SensorType == SensorType.Power).ToList();
            plan.Power = ByNames(power, Valid, "GPU Package", "GPU Power", "GPU Board Power", "GPU Total", "Package",
                                 "Total", "Board Power", "GPU PPT", "PPT")
                         ?? MaxOf(power.Where(s => !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase)))
                         ?? MaxOf(power);

            var temps = sensors.Where(s => s.SensorType == SensorType.Temperature).ToList();
            plan.Temp = ByNames(temps, ValidTemp, "GPU Core", "Core", "GPU", "GPU Edge", "Edge")
                        ?? MaxOf(temps.Where(s => !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
                                                  !s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase)))
                        ?? MaxOf(temps);

            var loads = sensors.Where(s => s.SensorType == SensorType.Load).ToList();
            plan.Load = ByNames(loads, ValidLoad, "GPU Core", "Core", "GPU", "D3D 3D", "GPU 3D")
                        ?? MaxOf(loads.Where(s => s.Name.StartsWith("D3D", StringComparison.OrdinalIgnoreCase) &&
                                                  !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase)))
                        ?? MaxOf(loads.Where(s => !s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase) &&
                                                  !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase)));
            return plan;
        }

        private static ComponentReading EvaluateGpu(string id, GpuPlan p) => new()
        {
            Id = id,
            Kind = ComponentKind.Gpu,
            TypeLabel = p.Integrated ? Loc.T("TypeIgpu") : Loc.T("TypeGpu"),
            Name = p.Name,
            IsIntegratedGpu = p.Integrated,
            // Pobór iGPU jest już zawarty w poborze całego procesora
            CountsToTotal = !p.Integrated,
            Note = p.Integrated ? Loc.T("NoteIgpu") : null,
            Watts = Valid(p.Power?.Raw()),
            TemperatureC = ValidTemp(p.Temp?.Raw()),
            LoadPercent = ValidLoad(p.Load?.Raw()),
        };

        // ================================================================== walidacja

        /// <summary>Odrzuca wartości bez sensu (NaN, ujemne, absurdalnie duże).</summary>
        private static double? Valid(float? w)
        {
            if (!w.HasValue || !float.IsFinite(w.Value)) return null;
            if (w.Value < 0 || w.Value > 2000) return null;
            return w.Value;
        }

        private static double? ValidNonZero(float? w)
        {
            var v = Valid(w);
            return v is > 0.05 ? v : null;
        }

        private static double? ValidTemp(float? t)
        {
            if (!t.HasValue || !float.IsFinite(t.Value)) return null;
            if (t.Value <= 0 || t.Value > 150) return null;
            return t.Value;
        }

        private static double? ValidLoad(float? l)
        {
            if (!l.HasValue || !float.IsFinite(l.Value)) return null;
            if (l.Value < 0 || l.Value > 100.5) return null;
            return Math.Min(100, l.Value);
        }

        private static string CleanName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Loc.T("UnknownComponent");
            var n = name.Replace("(R)", "").Replace("(TM)", "").Replace("(tm)", "").Replace("®", "").Replace("™", "");
            n = Regex.Replace(n, @"\s+", " ").Trim();
            return n;
        }

        private static string SafeName(IHardware hw)
        {
            try { return hw.Name; } catch { return "?"; }
        }

        public void Dispose()
        {
            try { _computer?.Close(); }
            catch (Exception ex) { Log.Write("LHM Close", ex); }
            _computer = null;
        }
    }
}
