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
        private int _powerSamples;
        private bool _primed;

        public List<Notification> Check(Snapshot snap, AppSettings s, int refreshSeconds)
        {
            var list = new List<Notification>();
            if (!s.NotifyEnabled || snap.Initializing) return list;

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
                if (w >= s.NotifyPowerW) _powerSamples++;
                else _powerSamples = 0;

                if (_powerSamples * Math.Max(1, refreshSeconds) >= 10)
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
