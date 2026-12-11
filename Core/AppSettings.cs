using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Watted.Core
{
    public sealed class AppSettings
    {
        // --- ogólne
        /// <summary>"auto", "pl" albo "en".</summary>
        public string Language { get; set; } = "auto";
        /// <summary>"system", "dark" albo "light".</summary>
        public string Theme { get; set; } = "system";
        public bool AlwaysOnTop { get; set; }
        public bool ShowChart { get; set; } = true;
        /// <summary>Zakres wykresu w minutach: 1, 5 lub 15.</summary>
        public int ChartMinutes { get; set; } = 5;
        /// <summary>Odświeżanie w sekundach: 1, 2 lub 5.</summary>
        public int RefreshSeconds { get; set; } = 1;
        public bool StartWithWindows { get; set; }
        /// <summary>Wersja pliku ustawień - do jednorazowych zmian domyślnych przy aktualizacji.</summary>
        public int SettingsVersion { get; set; }

        public bool MinimizeToTray { get; set; }
        public bool CloseToTray { get; set; }

        // --- ikona przy zegarze
        public bool TrayAlwaysVisible { get; set; }
        /// <summary>"total", "cpu", "gpu" albo "logo".</summary>
        public string TrayValue { get; set; } = "total";
        /// <summary>"level", "accent" albo "plain".</summary>
        public string TrayStyle { get; set; } = "level";

        // --- widżet na pasku zadań
        public bool WidgetEnabled { get; set; }
        /// <summary>Włączone wartości: total, cpu, gpu, cpuTemp, gpuTemp, cpuLoad, gpuLoad, battery, devices.</summary>
        public List<string> WidgetItems { get; set; } = new() { "total", "cpu", "gpu" };
        /// <summary>Kolejność wszystkich wartości ustawiona przez użytkownika.</summary>
        public List<string> WidgetOrder { get; set; } = new(AllWidgetItems);
        /// <summary>"line" (jedna linia) albo "stack" (dwie linie).</summary>
        public string WidgetLayout { get; set; } = "line";
        public int WidgetFontSize { get; set; } = 12;
        public bool WidgetBold { get; set; } = true;
        /// <summary>"auto", "white", "black", "accent" albo "level".</summary>
        public string WidgetColor { get; set; } = "auto";
        /// <summary>"full", "short" albo "none".</summary>
        public string WidgetLabels { get; set; } = "full";
        /// <summary>"dot", "bar" albo "space".</summary>
        public string WidgetSeparator { get; set; } = "dot";
        /// <summary>"none" albo "tile".</summary>
        public string WidgetBackground { get; set; } = "none";
        public int WidgetOpacity { get; set; } = 60;
        /// <summary>"tray" (przy zegarze) albo "left" (lewa krawędź paska).</summary>
        public string WidgetAnchor { get; set; } = "tray";
        /// <summary>Przesunięcie od punktu zaczepienia w pikselach (dodatnie = w głąb paska).</summary>
        public int WidgetOffset { get; set; }
        public bool WidgetHideFullscreen { get; set; } = true;

        // --- powiadomienia (wszystkie domyślnie wyłączone - użytkownik sam wybiera)
        public bool NotifyEnabled { get; set; }
        /// <summary>"watted" = własne okienko w rogu ekranu, "windows" = powiadomienie systemowe.</summary>
        public string NotifyStyle { get; set; } = "watted";

        // --- zakładka Zasilanie: automatyczne przełączanie planu (zasilacz / bateria)
        public bool PowerAuto { get; set; }

        /// <summary>Tryb eksperta: wykres na stronie głównej, limit mocy procesora i dodatkowe ustawienia.</summary>
        public bool ExpertMode { get; set; }
        /// <summary>Programowy limit mocy procesora (W) - Watted reguluje maks. wydajność procesora.</summary>
        public bool PowerLimitEnabled { get; set; }
        public int PowerLimitW { get; set; } = 25;
        /// <summary>Czy użytkownik sam ustawił limit (jeśli nie, przy pierwszym włączeniu dobieramy rozsądną wartość).</summary>
        public bool PowerLimitChosen { get; set; }
        /// <summary>Najwyższy zmierzony pobór procesora (W) - od niego zależy zakres suwaka limitu.</summary>
        public int CpuPeakW { get; set; }
        /// <summary>Maks. wydajność procesora sprzed włączenia limitu (do przywrócenia); 0 = brak.</summary>
        public int PowerLimitBaseAc { get; set; }
        public int PowerLimitBaseDc { get; set; }
        public string PowerAutoAc { get; set; } = "";
        public string PowerAutoDc { get; set; } = "";
        public bool NotifyDeviceLow { get; set; } = true;
        public int NotifyDeviceLowPct { get; set; } = 15;
        public bool NotifyBatteryLow { get; set; } = true;
        public int NotifyBatteryLowPct { get; set; } = 20;
        public bool NotifyBatteryFull { get; set; }
        public int NotifyBatteryFullPct { get; set; } = 80;
        public bool NotifyCpuTemp { get; set; }
        public int NotifyCpuTempC { get; set; } = 90;
        public bool NotifyGpuTemp { get; set; }
        public int NotifyGpuTempC { get; set; } = 85;
        public bool NotifyPower { get; set; }
        public int NotifyPowerW { get; set; } = 250;

        // --- historia
        public bool HistoryEnabled { get; set; }
        /// <summary>Ile dni przechowywać: 7, 30, 90 albo 0 = bez limitu.</summary>
        public int HistoryDays { get; set; } = 30;

        public static readonly string[] AllWidgetItems = { "total", "cpu", "gpu", "cpuTemp", "gpuTemp", "cpuLoad", "gpuLoad", "battery", "devices" };

        private static string FilePath => Path.Combine(Log.Folder, "settings.json");

        public static AppSettings Load()
        {
            AppSettings s;
            try
            {
                s = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()
                    : new AppSettings();
            }
            catch (Exception ex)
            {
                Log.Write("Settings load", ex);
                s = new AppSettings();
            }
            s.Normalize();
            return s;
        }

        /// <summary>Poprawia wartości spoza dozwolonego zakresu (np. ręcznie edytowany plik).</summary>
        public void Normalize()
        {
            if (Language is not ("auto" or "pl" or "en")) Language = "auto";
            if (Theme is not ("system" or "dark" or "light")) Theme = "system";
            if (TrayValue is not ("total" or "cpu" or "gpu" or "logo")) TrayValue = "total";
            if (TrayStyle is not ("level" or "accent" or "plain")) TrayStyle = "level";
            if (ChartMinutes is not (1 or 5 or 15)) ChartMinutes = 5;
            if (RefreshSeconds is not (1 or 2 or 5)) RefreshSeconds = 1;

            WidgetItems = (WidgetItems ?? new List<string>()).Where(i => AllWidgetItems.Contains(i)).Distinct().ToList();
            // kolejność: znane pozycje bez duplikatów + brakujące (np. nowe w aktualizacji) na końcu
            var order = (WidgetOrder ?? new List<string>()).Where(i => AllWidgetItems.Contains(i)).Distinct().ToList();
            order.AddRange(AllWidgetItems.Where(i => !order.Contains(i)));
            WidgetOrder = order;
            if (WidgetLayout is not ("line" or "stack")) WidgetLayout = "line";
            WidgetFontSize = Math.Clamp(WidgetFontSize, 8, 20);
            if (WidgetColor is not ("auto" or "white" or "black" or "accent" or "level")) WidgetColor = "auto";
            if (WidgetLabels is not ("full" or "short" or "none")) WidgetLabels = "full";
            if (WidgetSeparator is not ("dot" or "bar" or "space")) WidgetSeparator = "dot";
            if (WidgetBackground is not ("none" or "tile")) WidgetBackground = "none";
            WidgetOpacity = Math.Clamp(WidgetOpacity, 10, 100);
            if (WidgetAnchor is not ("tray" or "left")) WidgetAnchor = "tray";
            WidgetOffset = Math.Clamp(WidgetOffset, -4000, 4000);

            if (HistoryDays is not (7 or 30 or 90 or 0)) HistoryDays = 30;

            // 1.5.0: chowanie do zasobnika tylko na wyraźne życzenie użytkownika
            if (SettingsVersion < 2)
            {
                MinimizeToTray = false;
                CloseToTray = false;
                SettingsVersion = 2;
            }

            if (NotifyStyle is not ("watted" or "windows")) NotifyStyle = "watted";
            PowerLimitW = Math.Clamp(PowerLimitW, 10, 600);
            CpuPeakW = Math.Clamp(CpuPeakW, 0, 1000);
            // 1.7: auto-przełączanie wybiera tryby Watted (wcześniej plany Windows)
            static bool IsProfile(string? k) => k is "eco" or "quiet" or "balanced" or "performance";
            if (!IsProfile(PowerAutoAc) || !IsProfile(PowerAutoDc))
            {
                PowerAuto = false;
                PowerAutoAc = IsProfile(PowerAutoAc) ? PowerAutoAc : "";
                PowerAutoDc = IsProfile(PowerAutoDc) ? PowerAutoDc : "";
            }
            NotifyDeviceLowPct = Math.Clamp(NotifyDeviceLowPct, 5, 50);
            NotifyBatteryLowPct = Math.Clamp(NotifyBatteryLowPct, 5, 50);
            NotifyBatteryFullPct = Math.Clamp(NotifyBatteryFullPct, 50, 100);
            NotifyCpuTempC = Math.Clamp(NotifyCpuTempC, 50, 105);
            NotifyGpuTempC = Math.Clamp(NotifyGpuTempC, 50, 105);
            NotifyPowerW = Math.Clamp(NotifyPowerW, 10, 2000);
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Log.Folder);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Write("Settings save", ex); }
        }
    }
}
