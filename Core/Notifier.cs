using System;
using System.Collections.Generic;
using System.Linq;

namespace Watted.Core
{
    public sealed record Notification(string Title, string Text);

    /// <summary>
    /// Decyduje, kiedy pokazać powiadomienie. Każde pojawia się RAZ po przekroczeniu progu
    /// i "uzbraja się" ponownie dopiero, gdy wartość wyraźnie wróci (histereza), więc nie spamuje.
    /// Wszystkie rodzaje i progi ustawia użytkownik; domyślnie powiadomienia są wyłączone.
    /// </summary>
    public sealed class Notifier
    {
        private readonly HashSet<string> _devicesLow = new();
        private bool _batteryLow, _batteryFull, _cpuHot, _gpuHot, _powerHigh;
        private DateTime _cpuHotAt = DateTime.MinValue, _gpuHotAt = DateTime.MinValue, _powerAt = DateTime.MinValue;
        private int _powerSamples, _powerSeconds;
        // wentylator stoi od... (id → czas pierwszego odczytu 0 obr/min)
        private readonly Dictionary<string, DateTime> _fanZeroSince = new();
        private readonly HashSet<string> _fanAlerted = new();
        private readonly HashSet<int> _driveHot = new();
        private readonly Dictionary<int, DriveState> _driveState = new();
        private readonly HashSet<string> _spaceLow = new(StringComparer.OrdinalIgnoreCase);
        private bool _primed;
        private bool? _lastAc;

        public List<Notification> Check(Snapshot snap, AppSettings s, int refreshSeconds)
        {
            var list = new List<Notification>();
            if (snap.Initializing) return list;

            // zasilacz / bateria - stan śledzony zawsze, żeby po włączeniu powiadomień nie było fałszywego alarmu
            bool? acNow = snap.Battery?.OnAcPower;
            bool acChanged = acNow != null && _lastAc != null && acNow != _lastAc;
            if (acNow != null) _lastAc = acNow;

            if (!s.NotifyEnabled) return list;

            // Pierwszy odczyt tylko ustawia stan - bez zasypania powiadomieniami zaraz po starcie
            // o rzeczach, które użytkownik już widzi (np. bateria myszy od dawna na 10%)
            bool silent = !_primed;
            _primed = true;

            // --- urządzenia Bluetooth
            if (s.NotifyDeviceLow)
            {
                foreach (var d in snap.Peripherals)
                {
                    if (d.Percent <= s.NotifyDeviceLowPct)
                    {
                        if (_devicesLow.Add(d.Id) && !silent)
                            list.Add(new(Loc.F("NtDeviceLowTitle", d.Name), Loc.F("NtDeviceLowText", d.Percent)));
                    }
                    else if (d.Percent >= s.NotifyDeviceLowPct + 5)
                    {
                        _devicesLow.Remove(d.Id);
                    }
                }
            }

            // --- bateria laptopa
            var b = snap.Battery;
            if (b?.ChargePercent is { } pct)
            {
                if (s.NotifyBatteryLow)
                {
                    if (b.IsDischarging && pct <= s.NotifyBatteryLowPct)
                    {
                        if (!_batteryLow && !silent) list.Add(new(Loc.T("NtBatteryLowTitle"), Loc.F("NtBatteryLowText", pct)));
                        _batteryLow = true;
                    }
                    else if (!b.IsDischarging || pct >= s.NotifyBatteryLowPct + 5)
                    {
                        _batteryLow = false;
                    }
                }

                if (s.NotifyBatteryFull)
                {
                    if (b.OnAcPower && pct >= s.NotifyBatteryFullPct)
                    {
                        if (!_batteryFull && !silent) list.Add(new(Loc.T("NtBatteryFullTitle"), Loc.F("NtBatteryFullText", pct)));
                        _batteryFull = true;
                    }
                    else if (!b.OnAcPower || pct <= s.NotifyBatteryFullPct - 5)
                    {
                        _batteryFull = false;
                    }
                }
            }

            // --- zasilacz podłączony / odłączony
            if (s.NotifyPowerSource && acChanged && !silent && snap.Battery is { } bat)
            {
                string pctText = bat.ChargePercent is { } p ? p.ToString("0", Loc.Culture) : "—";
                list.Add(acNow == true
                    ? new(Loc.T("NtAcTitle"), Loc.F("NtAcText", pctText))
                    : new(Loc.T("NtDcTitle"), Loc.F("NtDcText", pctText)));
            }

            // --- temperatury (dodatkowo najwyżej raz na 10 minut)
            var cpuTemp = snap.Components.Where(c => c.Kind == ComponentKind.Cpu).Select(c => c.TemperatureC).Max();
            var gpuTemp = snap.Components.Where(c => c.Kind == ComponentKind.Gpu && !c.IsIntegratedGpu).Select(c => c.TemperatureC).Max();

            if (s.NotifyCpuTemp && cpuTemp is { } ct)
                Hot(ct, s.NotifyCpuTempC, ref _cpuHot, ref _cpuHotAt, silent, list, "NtCpuHotTitle");
            if (s.NotifyGpuTemp && gpuTemp is { } gt)
                Hot(gt, s.NotifyGpuTempC, ref _gpuHot, ref _gpuHotAt, silent, list, "NtGpuHotTitle");

            // --- pobór: musi trwać min. 10 s, żeby chwilowy skok nie wywołał powiadomienia
            if (s.NotifyPower && snap.TotalWatts is { } w)
            {
                if (w >= s.NotifyPowerW) { _powerSamples++; _powerSeconds += Math.Max(1, refreshSeconds); }
                else _powerSamples = _powerSeconds = 0;

                if (_powerSamples >= 2 && _powerSeconds >= 10)
                {
                    if (!_powerHigh && (DateTime.Now - _powerAt).TotalMinutes >= 10 && !silent)
                    {
                        list.Add(new(Loc.T("NtPowerTitle"), Loc.F("NtPowerText", Math.Round(w), s.NotifyPowerW)));
                        _powerAt = DateTime.Now;
                    }
                    _powerHigh = true;
                }
                else if (w < s.NotifyPowerW * 0.9)
                {
                    _powerHigh = false;
                }
            }

            // --- wentylator płyty stanął: wentylator procesora zawsze, inne gdy procesor jest gorący;
            //     karty graficzne pomijamy (przy małym obciążeniu ich wentylatory celowo stoją)
            if (s.NotifyFanStop)
            {
                var now = DateTime.Now;
                foreach (var f in snap.Fans)
                {
                    if (f.IsGpu) continue;
                    // stoi, bo tak ustawiono (tryb półpasywny / "fan stop": sterowanie bliskie 0 %) - to nie awaria
                    if (f.Rpm >= 1 || f.IsIntentionalStop)
                    {
                        _fanZeroSince.Remove(f.Id);
                        _fanAlerted.Remove(f.Id);
                        continue;
                    }
                    if (!_fanZeroSince.TryGetValue(f.Id, out var since)) _fanZeroSince[f.Id] = since = now;
                    bool relevant = f.IsCpuFan || cpuTemp is >= 70;
                    if (relevant && (now - since).TotalSeconds >= 20 && _fanAlerted.Add(f.Id) && !silent)
                        list.Add(new(Loc.T("NtFanTitle"), Loc.F("NtFanText", f.Name)));
                }
            }

            return list;
        }

        /// <summary>Dyski: temperatura i pogorszenie stanu (odczyt co kilka minut w tle).</summary>
        public List<Notification> CheckDrives(IReadOnlyList<DriveHealthInfo> drives, AppSettings s)
        {
            var list = new List<Notification>();
            bool first = _driveState.Count == 0;
            foreach (var d in drives)
            {
                // stan zapamiętujemy zawsze - po włączeniu powiadomień nie będzie alarmu o starym problemie
                var before = _driveState.TryGetValue(d.Number, out var b) ? b : DriveState.Unknown;
                _driveState[d.Number] = d.State;
                if (!s.NotifyEnabled) continue;

                if (s.NotifyDriveHealth && !first && d.State is DriveState.Warning or DriveState.Bad && d.State > before && before != DriveState.Unknown)
                {
                    string why = string.Join(", ", d.Problems.Select(Loc.T));
                    list.Add(new(Loc.F(d.State == DriveState.Bad ? "NtDriveBadTitle" : "NtDriveWarnTitle", d.Name),
                                 why.Length > 0 ? why : Loc.T("NtDriveText")));
                }

                if (s.NotifyDriveTemp && d.TempC is { } t)
                {
                    if (t >= s.NotifyDriveTempC)
                    {
                        if (_driveHot.Add(d.Number))
                            list.Add(new(Loc.F("NtDriveHotTitle", d.Name), Loc.F("NtHotText", Math.Round(t), s.NotifyDriveTempC)));
                    }
                    else if (t <= s.NotifyDriveTempC - 5) _driveHot.Remove(d.Number);
                }
            }
            return list;
        }

        /// <summary>Mało miejsca na dyskach lokalnych (procent wolnego miejsca i mniej niż 20 GB).</summary>
        public List<Notification> CheckSpace(AppSettings s)
        {
            var list = new List<Notification>();
            if (!s.NotifyEnabled || !s.NotifyDiskSpace) return list;
            foreach (var di in System.IO.DriveInfo.GetDrives())
            {
                try
                {
                    if (di.DriveType != System.IO.DriveType.Fixed || !di.IsReady || di.TotalSize < 8L << 30) continue;
                    double pct = di.AvailableFreeSpace * 100.0 / di.TotalSize;
                    bool low = pct < s.NotifyDiskSpacePct && di.AvailableFreeSpace < 20L << 30;
                    string name = di.Name.TrimEnd('\\');
                    if (low)
                    {
                        if (_spaceLow.Add(name))
                            list.Add(new(Loc.F("NtSpaceTitle", name), Loc.F("NtSpaceText", SpecFmt.DiskSize((ulong)di.AvailableFreeSpace), Math.Round(pct))));
                    }
                    else if (pct >= s.NotifyDiskSpacePct + 3) _spaceLow.Remove(name);
                }
                catch { /* napęd odłączony w trakcie */ }
            }
            return list;
        }

        private static void Hot(double temp, int limit, ref bool flag, ref DateTime at, bool silent, List<Notification> list, string titleKey)
        {
            if (temp >= limit)
            {
                if (!flag && (DateTime.Now - at).TotalMinutes >= 10 && !silent)
                {
                    list.Add(new(Loc.T(titleKey), Loc.F("NtHotText", Math.Round(temp), limit)));
                    at = DateTime.Now;
                }
                flag = true;
            }
            else if (temp <= limit - 5)
            {
                flag = false;
            }
        }
    }
}
