using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;

namespace Watted.Core
{
    /// <summary>
    /// Bateria. Źródło podstawowe: bezpośrednio sterownik baterii (IOCTL, prawie zerowy koszt).
    /// Zapas: WMI root\wmi (BatteryStatus, BatteryStaticData, BatteryFullChargedCapacity, BatteryCycleCount),
    /// gdyby sterownik nie odpowiadał. Obsługuje laptopy z 2 bateriami. Jednostki: mWh i mW.
    /// </summary>
    public sealed class BatteryService : IDisposable
    {
        private const string Scope = @"root\wmi";

        // Dane rzadko zmienne odświeżamy co 60 s
        private DateTime _staticReadAt = DateTime.MinValue;
        private double? _designMWh;
        private double? _fullMWh;
        private int? _cycles;
        private string? _name;
        private bool _relative;

        private NativeBattery? _native;
        private bool _nativeTried;
        private bool? _wmiAvailable;
        private DateTime _lastRescan = DateTime.MinValue;

        public string Source { get; private set; } = "-";

        /// <summary>Przy następnym odczycie otwiera sterownik baterii od nowa (po wybudzeniu komputera).</summary>
        public void Reopen() => _reopen = true;
        private volatile bool _reopen;

        /// <summary>Zwraca null, jeśli komputer nie ma baterii.</summary>
        public BatteryReading? Read()
        {
            var ps = PowerStatus.Get();
            bool noBattery = ps.BatteryFlag == 128 || ps.BatteryFlag == 255;

            EnsureNative(noBattery);
            bool useNative = _native is { Count: > 0 };

            List<StatusRow> status = useNative ? NativeStatus() : (noBattery ? new List<StatusRow>() : QueryStatus());
            if (status.Count == 0 && noBattery) return null;

            if ((DateTime.Now - _staticReadAt).TotalSeconds > 60)
            {
                if (useNative) ReadStaticNative(); else ReadStatic();
                _staticReadAt = DateTime.Now;
            }
            Source = useNative ? "IOCTL" : "WMI";

            bool acOnline = ps.ACLineStatus == 1;
            var b = new BatteryReading
            {
                Name = _name,
                OnAcPower = acOnline,
                CycleCount = _cycles,
            };

            if (!_relative)
            {
                if (_designMWh is > 0) b.DesignWh = _designMWh / 1000.0;
                if (_fullMWh is > 0) b.FullChargeWh = _fullMWh / 1000.0;
            }
            if (_designMWh is > 0 && _fullMWh is > 0)
                b.HealthPercent = _fullMWh / _designMWh * 100.0;

            int? estimatedSeconds = null;
            if (status.Count > 0)
            {
                double remaining = 0, discharge = 0, charge = 0;
                bool anyRemaining = false, anyDischarge = false, anyCharge = false;
                bool powerOnline = false, charging = false, discharging = false;

                foreach (var s in status)
                {
                    if (s.RemainingMWh is { } rem) { remaining += rem; anyRemaining = true; }
                    if (s.DischargeMW is { } d) { discharge += d; anyDischarge = true; }
                    if (s.ChargeMW is { } c) { charge += c; anyCharge = true; }
                    if (s.EstimatedSeconds is { } es) estimatedSeconds = es;
                    powerOnline |= s.PowerOnline;
                    charging |= s.Charging;
                    discharging |= s.Discharging;
                }

                b.OnAcPower = powerOnline || acOnline;
                b.IsCharging = charging;
                b.IsDischarging = discharging && !b.OnAcPower;

                if (anyRemaining && !_relative) b.RemainingWh = remaining / 1000.0;
                if (b.IsDischarging && anyDischarge && discharge > 0 && !_relative) b.DischargeW = discharge / 1000.0;
                if (b.IsCharging && anyCharge && charge > 0 && !_relative) b.ChargeW = charge / 1000.0;

                if (_relative && anyRemaining && _fullMWh is > 0)
                    b.ChargePercent = Math.Clamp(remaining / _fullMWh.Value * 100.0, 0, 100);
            }
            else
            {
                b.IsDischarging = ps.ACLineStatus == 0;
                b.IsCharging = (ps.BatteryFlag & 8) != 0;
            }

            // Poziom naładowania
            if (b.ChargePercent == null)
            {
                if (b.RemainingWh is { } r && b.FullChargeWh is > 0)
                    b.ChargePercent = Math.Clamp(r / b.FullChargeWh.Value * 100.0, 0, 100);
                else if (ps.BatteryLifePercent <= 100)
                    b.ChargePercent = ps.BatteryLifePercent;
            }

            // Szacowany czas
            if (b.IsDischarging)
            {
                b.TimeLabel = Loc.T("BatTimeLeft");
                if (b.RemainingWh is > 0 && b.DischargeW is > 0.5)
                    b.TimeEstimate = TimeSpan.FromHours(b.RemainingWh.Value / b.DischargeW.Value);
                else if (estimatedSeconds is > 0)
                    b.TimeEstimate = TimeSpan.FromSeconds(estimatedSeconds.Value);
                else if (ps.BatteryLifeTime > 0)
                    b.TimeEstimate = TimeSpan.FromSeconds(ps.BatteryLifeTime);
            }
            else if (b.IsCharging)
            {
                b.TimeLabel = Loc.T("BatTimeFull");
                if (b.FullChargeWh is > 0 && b.RemainingWh is { } rem2 && b.ChargeW is > 0.5)
                {
                    var missing = Math.Max(0, b.FullChargeWh.Value - rem2);
                    b.TimeEstimate = TimeSpan.FromHours(missing / b.ChargeW.Value);
                }
            }
            else
            {
                b.TimeLabel = Loc.T("BatTimeEst");
            }

            if (b.TimeEstimate is { } t && (t.TotalHours > 48 || t.TotalSeconds < 0))
                b.TimeEstimate = null;

            return b;
        }

        // ------------------------------------------------------------------ sterownik (IOCTL)

        private void EnsureNative(bool systemSaysNoBattery)
        {
            // Pierwsza próba od razu; potem ponowne skanowanie co 30 s, jeśli system widzi baterię a my nie
            bool needScan = !_nativeTried || _reopen ||
                            (_native is { Count: 0 } && !systemSaysNoBattery && (DateTime.Now - _lastRescan).TotalSeconds > 30);
            if (!needScan) return;
            _nativeTried = true;
            _reopen = false;
            _lastRescan = DateTime.Now;
            try
            {
                _native ??= new NativeBattery();
                if (!_native.Open()) Log.Write("NativeBattery: SetupDi niedostępne");
                _staticReadAt = DateTime.MinValue;
            }
            catch (Exception ex)
            {
                Log.Write("NativeBattery open", ex);
            }
        }

        private List<StatusRow> NativeStatus()
        {
            var rows = new List<StatusRow>();
            try
            {
                foreach (var s in _native!.ReadStatus())
                {
                    var row = new StatusRow
                    {
                        PowerOnline = (s.PowerState & NativeBattery.PowerOnLine) != 0,
                        Charging = (s.PowerState & NativeBattery.Charging) != 0,
                        Discharging = (s.PowerState & NativeBattery.Discharging) != 0,
                        RemainingMWh = s.CapacityMWh is > 0 and < 500_000 ? s.CapacityMWh : null,
                        EstimatedSeconds = s.EstimatedSeconds is > 0 and < 48 * 3600 ? (int)s.EstimatedSeconds : null,
                    };
                    if (s.RateKnown && Math.Abs((long)s.RateMW) < 1_000_000)
                    {
                        if (s.RateMW < 0) row.DischargeMW = -s.RateMW;
                        else if (s.RateMW > 0) row.ChargeMW = s.RateMW;
                    }
                    rows.Add(row);
                }
            }
            catch (Exception ex) { Log.Write("NativeBattery status", ex); }
            return rows;
        }

        private void ReadStaticNative()
        {
            try
            {
                var list = _native!.ReadStatic();
                double design = 0, full = 0, cycles = 0;
                bool relative = false;
                string? name = null;
                foreach (var st in list)
                {
                    relative |= st.Relative;
                    if (st.DesignedMWh is > 0 and < 500_000) design += st.DesignedMWh;
                    if (st.FullChargedMWh is > 0 and < 500_000) full += st.FullChargedMWh;
                    if (st.CycleCount is > 0 and < 100_000) cycles = Math.Max(cycles, st.CycleCount);
                    if (name == null)
                    {
                        var n = string.Join(" ", new[] { CleanText(st.ManufactureName), CleanText(st.DeviceName) }
                                                  .Where(x => !string.IsNullOrWhiteSpace(x)));
                        if (!string.IsNullOrWhiteSpace(n)) name = n;
                    }
                }
                _relative = relative;
                _designMWh = design > 0 ? design : null;
                _fullMWh = full > 0 ? full : null;
                _cycles = cycles > 0 ? (int)cycles : null;
                _name = name;

                // Niektóre sterowniki nie podają liczby cykli przez IOCTL, a WMI tak - dopytaj raz na minutę
                if (_cycles == null)
                {
                    var c = SumProperty("BatteryCycleCount", "CycleCount", 100_000);
                    _cycles = c is > 0 ? (int)c.Value : null;
                }
            }
            catch (Exception ex) { Log.Write("NativeBattery static", ex); }
        }

        public void Dispose() => _native?.Dispose();

        // ------------------------------------------------------------------ WMI

        private sealed class StatusRow
        {
            public double? RemainingMWh;
            public double? DischargeMW;
            public double? ChargeMW;
            public int? EstimatedSeconds;
            public bool PowerOnline, Charging, Discharging;
        }

        private List<StatusRow> QueryStatus()
        {
            var list = new List<StatusRow>();
            if (_wmiAvailable == false) return list;
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope,
                    "SELECT RemainingCapacity, DischargeRate, ChargeRate, PowerOnline, Charging, Discharging, Active FROM BatteryStatus");
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo)
                    {
                        list.Add(new StatusRow
                        {
                            RemainingMWh = ValidMilli(mo["RemainingCapacity"], 500_000),
                            DischargeMW = ValidMilli(mo["DischargeRate"], 1_000_000, allowNegativeAsAbs: true),
                            ChargeMW = ValidMilli(mo["ChargeRate"], 1_000_000, allowNegativeAsAbs: true),
                            PowerOnline = AsBool(mo["PowerOnline"]),
                            Charging = AsBool(mo["Charging"]),
                            Discharging = AsBool(mo["Discharging"]),
                        });
                    }
                }
                _wmiAvailable = true;
            }
            catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidClass ||
                                                 ex.ErrorCode == ManagementStatus.InvalidNamespace)
            {
                _wmiAvailable = false; // brak klasy = brak sterownika baterii ACPI
            }
            catch (Exception ex)
            {
                Log.Write("WMI BatteryStatus", ex);
            }
            return list;
        }

        private void ReadStatic()
        {
            _designMWh = SumProperty("BatteryStaticData", "DesignedCapacity", 500_000);
            _fullMWh = SumProperty("BatteryFullChargedCapacity", "FullChargedCapacity", 500_000);

            var cycles = SumProperty("BatteryCycleCount", "CycleCount", 100_000);
            _cycles = cycles is > 0 ? (int)cycles.Value : null; // 0 = producent nie raportuje

            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, "SELECT DeviceName, ManufactureName FROM BatteryStaticData");
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo)
                    {
                        var dev = CleanText(mo["DeviceName"] as string);
                        var man = CleanText(mo["ManufactureName"] as string);
                        var n = string.Join(" ", new[] { man, dev }.Where(x => !string.IsNullOrWhiteSpace(x)));
                        if (!string.IsNullOrWhiteSpace(n)) { _name = n; break; }
                    }
                }
            }
            catch { /* nazwa jest opcjonalna */ }
        }

        /// <summary>Część firmware wpisuje w nazwy śmieci typu "COM 0x35,0x32,...". Takie odrzucamy.</summary>
        private static string? CleanText(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim().Trim('\0').Trim();
            if (s.Length < 4 || s.Contains("0x", StringComparison.OrdinalIgnoreCase)) return null;
            foreach (var ch in s)
                if (char.IsControl(ch) || ch > 0x7E) return null;
            if (!s.Any(char.IsLetter)) return null;
            return s;
        }

        private static double? SumProperty(string wmiClass, string prop, double max)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, $"SELECT {prop} FROM {wmiClass}");
                double sum = 0;
                bool any = false;
                foreach (ManagementObject mo in searcher.Get())
                {
                    using (mo)
                    {
                        var v = ValidMilli(mo[prop], max);
                        if (v is > 0) { sum += v.Value; any = true; }
                    }
                }
                return any ? sum : null;
            }
            catch (Exception ex)
            {
                Log.Write($"WMI {wmiClass}.{prop}", ex);
                return null;
            }
        }

        /// <summary>
        /// Konwersja wartości WMI. Część firmware zwraca 0xFFFFFFFF albo wartości
        /// ze znakiem jako uint32 - takie odrzucamy.
        /// </summary>
        private static double? ValidMilli(object? raw, double max, bool allowNegativeAsAbs = false)
        {
            if (raw == null) return null;
            double v;
            try
            {
                switch (raw)
                {
                    case uint u:
                        v = u > int.MaxValue ? (allowNegativeAsAbs ? Math.Abs((double)unchecked((int)u)) : double.NaN) : u;
                        break;
                    case int i:
                        v = allowNegativeAsAbs ? Math.Abs((double)i) : i;
                        break;
                    default:
                        v = Convert.ToDouble(raw);
                        if (allowNegativeAsAbs) v = Math.Abs(v);
                        break;
                }
            }
            catch { return null; }

            if (double.IsNaN(v) || v < 0 || v > max) return null;
            return v;
        }

        private static bool AsBool(object? raw)
        {
            try { return raw != null && Convert.ToBoolean(raw); } catch { return false; }
        }
    }
}
