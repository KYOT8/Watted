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

        /// <summary>Czasy odczytów do dziennika.</summary>
        internal SensorTimes Times { get; } = new();

        /// <summary>Test: każda karta przy każdym odczycie, nawet gdy odpowiada wolno.</summary>
        public bool Eager { get; set; }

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
                    // wentylatory i temperatury płyty (układ Super I/O - przez sterownik PawnIO)
                    IsMotherboardEnabled = true,
                };
                c.Open();
                _computer = c;
                DisableHistoryAll();
            }
            catch (Exception ex)
            {
                InitError = ex.Message;
                Log.Write("LHM Open", ex);
            }
        }

        // ------------------------------------------------------------------ tempo urządzeń
        //
        // Karta graficzna i płyta mają własne tempo: gdy sterownik odpowiada długo (np. budzi uśpioną kartę), pytamy go
        // rzadziej, a między odczytami zostają ostatnie wartości. Procesor jest czytany zawsze.

        private const double SlowMs = 120;

        private sealed class Beat
        {
            public string Label = "";
            public double Last, Ms;
            public bool Known;
            public long NextAt;
        }

        private readonly Dictionary<IHardware, Beat> _beats = new(ReferenceEqualityComparer.Instance);

        private void Refresh(IHardware hw, string? label = null, bool always = false)
        {
            if (!_beats.TryGetValue(hw, out var b)) _beats[hw] = b = new Beat { Label = label ?? ShortGpuName(SafeName(hw)) };
            long now = Environment.TickCount64;
            if (!always && !Eager && now < b.NextAt) return;
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { UpdateRecursive(hw); }
            finally
            {
                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                Times.Add(b.Label, ms);
                b.Ms = b.Known ? Math.Min(b.Last, ms) : 0;   // pojedynczy skok się nie liczy
                b.Last = ms;
                b.Known = true;
                b.NextAt = b.Ms > SlowMs ? now + (long)Math.Min(b.Ms * 12, 10_000) : 0;
            }
        }

        public List<ComponentReading> Read()
        {
            _tick++;
            var result = new List<ComponentReading>(4);
            if (_computer == null) return result;
            // nowe czujniki (np. po wybudzeniu) - bez historii wartości w pamięci
            if (_tick % 30 == 0) DisableHistoryAll();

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
                            Refresh(hw, "procesor", always: true);
                            result.Add(ReadCpu(hw));
                            break;
                        case HardwareType.GpuNvidia:
                        case HardwareType.GpuAmd:
                        case HardwareType.GpuIntel:
                            Refresh(hw);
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

            FillIgpuPower(result);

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

        // Pobór grafiki zintegrowanej podany przez procesor ("CPU Graphics", RAPL) - zapas dla iGPU
        private double? _cpuGfx;
        private bool _cpuGfxSeen;
        private bool _meterGfxSeen;

        /// <summary>
        /// Zintegrowana grafika bez własnego odczytu poboru (częste w nowych Intel Core Ultra i Ryzen):
        /// bierzemy część "grafika" z czujników procesora, a jeśli i jej brak - licznik Windows "Energy Meter".
        /// Wartość pokazujemy dopiero, gdy źródło choć raz podało coś więcej niż zero (stałe 0 = brak danych).
        /// </summary>
        private void FillIgpuPower(List<ComponentReading> result)
        {
            foreach (var g in result)
            {
                if (g.Kind != ComponentKind.Gpu || !g.IsIntegratedGpu) continue;
                if (g.Watts is > 0.05) continue;
                double? w = null;
                if (_cpuGfxSeen && _cpuGfx != null) w = _cpuGfx;
                else if (CpuFallback.GraphicsPower() is { } m)
                {
                    if (m > 0.05) _meterGfxSeen = true;
                    if (_meterGfxSeen) w = m;
                }
                if (w != null) g.Watts = w;
            }
        }

        // ------------------------------------------------------------------ płyta główna: wentylatory i temperatury

        /// <summary>Wentylatory, które choć raz się kręciły (nieużywane złącza pokazują stale 0).</summary>
        private readonly HashSet<string> _fanSeen = new();

        /// <summary>
        /// Wentylatory płyty i kart graficznych oraz temperatury z płyty. Wywoływać po <see cref="Read"/>
        /// (karty graficzne są już odświeżone); płytę odświeża sama.
        /// </summary>
        public (List<FanReading> Fans, List<BoardTempReading> Temps, string Board) ReadBoard()
        {
            var fans = new List<FanReading>();
            var temps = new List<BoardTempReading>();
            string board = "";
            if (_computer == null) return (fans, temps, board);
            IList<IHardware> hardware;
            try { hardware = _computer.Hardware; }
            catch { return (fans, temps, board); }

            foreach (var hw in hardware)
            {
                try
                {
                    bool isGpu = hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
                    if (hw.HardwareType == HardwareType.Motherboard)
                    {
                        Refresh(hw, "płyta");
                        board = SafeName(hw);
                    }
                    else if (!isGpu) continue;

                    var sensors = AllSensors(hw);
                    var controls = sensors.Where(x => x.SensorType == SensorType.Control).ToList();
                    int gpuFanNo = 0;
                    foreach (var sn in sensors)
                    {
                        if (sn.SensorType == SensorType.Fan)
                        {
                            if (sn.Value is not { } v || float.IsNaN(v) || v < 0 || v > 20000) continue;
                            string id = sn.Identifier.ToString();
                            if (v > 50) _fanSeen.Add(id);
                            if (!_fanSeen.Contains(id)) continue;
                            // sterowanie o tym samym numerze ("Fan #2" ↔ "Fan Control #2" / "Fan #2")
                            double? ctl = controls.FirstOrDefault(c => SameIndex(c, sn))?.Value is { } cv && !float.IsNaN(cv) ? cv : null;
                            string name = sn.Name.Trim();
                            if (isGpu)
                            {
                                gpuFanNo++;
                                name = ShortGpuName(SafeName(hw)) + (gpuFanNo > 1 || sensors.Count(x => x.SensorType == SensorType.Fan) > 1 ? " · " + name : "");
                            }
                            fans.Add(new FanReading
                            {
                                Id = id,
                                Name = name,
                                Rpm = Math.Round(v),
                                ControlPercent = ctl,
                                IsGpu = isGpu,
                                IsCpuFan = !isGpu && sn.Name.Contains("CPU", StringComparison.OrdinalIgnoreCase),
                            });
                        }
                        else if (!isGpu && sn.SensorType == SensorType.Temperature)
                        {
                            if (sn.Value is not { } t || float.IsNaN(t)) continue;
                            // odrzucamy puste wejścia: wartości spoza zakresu i stałe "zaślepki"
                            if (t <= 5 || t >= 115) continue;
                            temps.Add(new BoardTempReading(sn.Identifier.ToString(), sn.Name.Trim(), Math.Round(t, 1)));
                        }
                    }
                }
                catch (Exception ex) { Log.Write($"Board {SafeName(hw)}", ex); }
            }

            // najpierw procesor, potem płyta, na końcu karty graficzne
            fans.Sort(static (a, b) =>
            {
                int c = b.IsCpuFan.CompareTo(a.IsCpuFan);
                if (c != 0) return c;
                c = a.IsGpu.CompareTo(b.IsGpu);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            // z płyty tylko kilka najważniejszych temperatur (nazwane, nie "Temperature #5")
            temps = temps
                .OrderBy(t => t.Name.StartsWith("Temperature", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Take(8).ToList();
            return (fans, temps, board);
        }

        private static bool SameIndex(ISensor control, ISensor fan)
        {
            if (control.Index == fan.Index) return true;
            static string? Num(string n) { var m = Regex.Match(n, @"#\s*(\d+)"); return m.Success ? m.Groups[1].Value : null; }
            var a = Num(control.Name);
            return a != null && a == Num(fan.Name);
        }

        private static string ShortGpuName(string name)
        {
            foreach (var p in new[] { "NVIDIA ", "AMD ", "Intel(R) ", "Intel " })
                if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) name = name[p.Length..];
            return name.Replace("GeForce ", "").Replace("Radeon ", "").Trim();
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
                    if (plan.Package == null) return CpuFallback.PackagePower();
                    hw.Update();
                    return ValidNonZero(plan.Package.Raw()) ?? CpuFallback.PackagePower();
                }
            }
            catch (Exception ex) { Log.Write("Fast CPU read", ex); }
            return null;
        }

        // ================================================================== historia wartości w bibliotece
        //
        // LibreHardwareMonitor domyślnie trzyma w pamięci dobę wartości KAŻDEGO czujnika (i co sekundę
        // przesuwa tę listę). Watted tej historii nie używa, a przy pracy w tle całymi dniami kosztowałaby
        // dziesiątki MB pamięci i coraz więcej czasu procesora - wyłączamy ją.

        private void DisableHistoryAll()
        {
            if (_computer == null) return;
            try
            {
                foreach (var hw in _computer.Hardware) DisableHistory(hw);
            }
            catch (Exception ex) { Log.Write("Disable sensor history", ex); }
        }

        private static void DisableHistory(IHardware hw)
        {
            foreach (var s in hw.Sensors)
            {
                try { if (s.ValuesTimeWindow != TimeSpan.Zero) s.ValuesTimeWindow = TimeSpan.Zero; } catch { }
            }
            foreach (var sub in hw.SubHardware) DisableHistory(sub);
        }

        // ================================================================== diagnostyka

        /// <summary>Lista czujników procesora i grafiki z wartościami (do zgłoszenia błędu). Tylko odczyt.</summary>
        public string Describe()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                var c = System.Globalization.CultureInfo.InvariantCulture;
                if (_computer == null) return "LHM: not opened";
                foreach (var hw in _computer.Hardware.ToList())
                {
                    if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)) continue;
                    sb.AppendLine($"[{hw.HardwareType}] {hw.Name}");
                    foreach (var s in AllSensors(hw).Where(s => s.SensorType is SensorType.Power or SensorType.Temperature or SensorType.Load))
                        sb.AppendLine($"  {s.SensorType} | {s.Name} = {(s.Value.HasValue ? s.Value.Value.ToString("0.##", c) : "null")}");
                }
            }
            catch (Exception ex) { sb.AppendLine("Describe error: " + ex.Message); }
            return sb.ToString();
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

        private enum PickMode { First, Sum, Max, Average }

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
                    case PickMode.Average:
                        float total = 0;
                        int count = 0;
                        foreach (var s in _sensors)
                        {
                            var v = Finite(s.Value);
                            if (v is > 0) { total += v.Value; count++; }
                        }
                        return count > 0 ? total / count : null;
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
            public Pick? Package, Cores, Gfx, Temp, Load, Clock;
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
            _cpuGfx = Valid(plan.Gfx?.Raw());
            if (_cpuGfx is > 0.05) _cpuGfxSeen = true;

            // Czego biblioteka nie podała, bierzemy z samego Windows (bez sterownika)
            if (r.Watts == null && CpuFallback.PackagePower() is { } w)
            {
                r.Watts = w;
                r.Note = null;
            }
            if (r.TemperatureC == null)
            {
                r.CpuSensorsLimited = true;
                r.TemperatureC = CpuFallback.Temperature();
                r.TempApprox = r.TemperatureC != null;
            }
            r.LoadPercent ??= CpuFallback.Load();
            // taktowanie bez sterownika: licznik Windows (to samo, co "Szybkość" w Menedżerze zadań)
            r.ClockMHz ??= CpuFallback.ClockMHz();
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

            // taktowanie: średnia z rdzeni ("Core #1", "P-Core #1", "CPU Core #1"); bez zegara magistrali i wartości "efektywnych"
            var clocks = sensors.Where(s => s.SensorType == SensorType.Clock &&
                                            s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) &&
                                            !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase) &&
                                            !s.Name.Contains("Effective", StringComparison.OrdinalIgnoreCase) &&
                                            !s.Name.Contains("Average", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (clocks.Length > 0) plan.Clock = new Pick(clocks, PickMode.Average);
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
            r.ClockMHz = ValidClock(p.Clock?.Raw());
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
            public Pick? Power, Temp, Load, Clock;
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

            var clocks = sensors.Where(s => s.SensorType == SensorType.Clock).ToList();
            plan.Clock = ByNames(clocks, ValidClock, "GPU Core", "Core", "GPU", "Graphics");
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
            ClockMHz = ValidClock(p.Clock?.Raw()),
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

        private static double? ValidClock(float? mhz)
        {
            if (!mhz.HasValue || !float.IsFinite(mhz.Value)) return null;
            if (mhz.Value < 50 || mhz.Value > 9000) return null;
            return mhz.Value;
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
