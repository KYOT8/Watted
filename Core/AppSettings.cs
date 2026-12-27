using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Watted.Core
{
    /// <summary>Reguła: gdy działa dany program, Watted włącza wybrany tryb mocy.</summary>
    public sealed class AppRule
    {
        /// <summary>Nazwa procesu bez ".exe", np. "cs2".</summary>
        public string Process { get; set; } = "";
        /// <summary>"eco", "quiet", "balanced" albo "performance".</summary>
        public string Profile { get; set; } = "performance";
    }

    public sealed class AppSettings
    {
        // --- ogólne
        /// <summary>"auto", "pl" albo "en".</summary>
        public string Language { get; set; } = "auto";
        /// <summary>Styl całego programu: "orange", "graphite", "navy", "forest" albo "light" (AppStyles).</summary>
        public string Style { get; set; } = AppStyles.Default;
        /// <summary>Jasny styl, gdy Windows jest jasny; ciemny, gdy ciemny.</summary>
        public bool StyleAuto { get; set; }
        /// <summary>Styl nałożony też na Windows (tryb ciemny i kolor akcentu) i kolory sprzed włączenia.</summary>
        public bool StyleWindows { get; set; }
        public Dictionary<string, string> StyleWindowsBackup { get; set; } = new();
        /// <summary>Ekran wyboru stylu był już pokazany.</summary>
        public bool StyleChosen { get; set; }
        /// <summary>Do wersji 3.8: "system", "dark" albo "light" (zostaje tylko do przeniesienia ustawień).</summary>
        public string Theme { get; set; } = "system";
        public bool AlwaysOnTop { get; set; }
        /// <summary>Kolor akcentu: "style" (ze stylu), orange, amber, blue, green, purple, pink, red, teal albo system.</summary>
        public string Accent { get; set; } = "style";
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
        /// <summary>
        /// "tray" (przy zegarze), "beside" (za ikonami aplikacji) albo "left" (lewa krawędź paska).
        /// </summary>
        public string WidgetAnchor { get; set; } = "tray";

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
        /// <summary>Plany zasilania dodane przez Watted (GUID-y) - deinstalator może je usunąć.</summary>
        public List<string> CreatedPlans { get; set; } = new();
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
        /// <summary>Wentylator płyty, który się kręcił, stanął (procesor albo gorący komputer).</summary>
        public bool NotifyFanStop { get; set; } = true;
        public bool NotifyDriveTemp { get; set; }
        public int NotifyDriveTempC { get; set; } = 70;
        /// <summary>Dysk w gorszym stanie wg SMART (uwaga / zły).</summary>
        public bool NotifyDriveHealth { get; set; } = true;
        public bool NotifyDiskSpace { get; set; } = true;
        public int NotifyDiskSpacePct { get; set; } = 10;

        public bool NotifyPowerSource { get; set; }
        public bool NotifyDailySummary { get; set; }
        public bool NotifyUpdate { get; set; } = true;
        /// <summary>Dzień (rrrr-MM-dd), za który pokazano już podsumowanie.</summary>
        public string LastSummaryDay { get; set; } = "";

        // --- nakładka na ekranie
        public bool OverlayEnabled { get; set; }
        public double? OverlayX { get; set; }
        public double? OverlayY { get; set; }
        public int OverlayOpacity { get; set; } = 85;
        public int OverlayFontSize { get; set; } = 13;
        /// <summary>Zablokowana = nie da się jej przesunąć, a kliknięcia przechodzą do okna pod spodem.</summary>
        public bool OverlayLocked { get; set; }
        public bool OverlayTemps { get; set; } = true;
        public bool OverlayLoads { get; set; }
        public bool OverlayBattery { get; set; } = true;
        /// <summary>Licznik klatek gry (programu na pierwszym planie) w nakładce.</summary>
        public bool OverlayFps { get; set; } = true;

        // --- widżety na pulpicie (3.9)
        public bool DeskEnabled { get; set; }
        /// <summary>Włączone widżety (UI.DesktopWidgets.Kinds).</summary>
        public List<string> DeskItems { get; set; } = new() { "clock", "weather", "hardware" };
        /// <summary>Położenie po przesunięciu myszą: rodzaj → "x;y". Brak wpisu = Watted układa sam.</summary>
        public Dictionary<string, string> DeskPos { get; set; } = new();
        public int DeskScale { get; set; } = 100;
        /// <summary>Krycie tła w procentach (0 = samo pismo).</summary>
        public int DeskOpacity { get; set; } = 90;
        public bool DeskLocked { get; set; }
        /// <summary>Widżet "Przypięte": pliki, foldery i programy w kolejności na widżecie.</summary>
        public List<string> DeskPins { get; set; } = new();
        /// <summary>Widżety z folderami: każdy pokazuje swój folder.</summary>
        public List<string> DeskFolders { get; set; } = new();
        /// <summary>Nazwa widżetu z folderem w <see cref="DeskPos"/>.</summary>
        public static string FolderKey(string folder) => "folder:" + folder;
        /// <summary>Do 4.7.1: "Przypięte" mogły pokazywać folder zamiast własnej listy.</summary>
        public string DeskPinsFolder { get; set; } = "";
        public string DeskNote { get; set; } = "";
        public string DeskCountName { get; set; } = "";
        /// <summary>rrrr-MM-dd albo pusty tekst.</summary>
        public string DeskCountDate { get; set; } = "";
        public string DeskPhoto { get; set; } = "";
        /// <summary>Miejsce do pogody: wpisane miasto albo "moja okolica"; współrzędne zaokrąglone do 0,1 stopnia.</summary>
        public string WeatherCity { get; set; } = "";
        public double? WeatherLat { get; set; }
        public double? WeatherLon { get; set; }

        public const int MaxNote = 4000;

        // --- ochrona ekranu OLED (4.6)
        /// <summary>Pasek, widżety i nakładka co kilka minut o parę punktów dalej.</summary>
        public bool OledCare { get; set; }
        /// <summary>Czarny ekran z zegarem, gdy nikt nie używa komputera.</summary>
        public bool OledScreen { get; set; }
        /// <summary>Po ilu minutach bez ruchu.</summary>
        public int OledMinutes { get; set; } = 5;

        /// <summary>Półka na pliki nad paskiem zadań (4.6).</summary>
        public bool ShelfEnabled { get; set; }

        // --- własny pasek głośności (3.9)
        public bool FlyoutEnabled { get; set; }
        /// <summary>"bottom" albo "top".</summary>
        public string FlyoutPosition { get; set; } = "bottom";
        public bool FlyoutMusic { get; set; } = true;
        /// <summary>Kolor paska: "style" (jak całe Watted) albo klucz koloru akcentu.</summary>
        public string FlyoutColor { get; set; } = "style";
        /// <summary>Gdy coś gra, pasek bierze kolor z okładki.</summary>
        public bool FlyoutCover { get; set; }
        /// <summary>Jak pasek wchodzi i znika: expand (rozwijanie z pigułki), slide (wysuwanie), pop (powiększenie), fade (przenikanie), none.</summary>
        public string FlyoutAnim { get; set; } = "expand";
        /// <summary>Po ilu dziesiątych sekundy bez ruchu pasek znika.</summary>
        public int FlyoutStay { get; set; } = 15;

        // --- menu Start (4.2)
        /// <summary>Menu Start Windows 11 zmienione według <see cref="StartMenuDesign"/> (<see cref="StartMenuStyler"/>).</summary>
        public bool StartMenuStyle { get; set; }
        /// <summary>Układ menu Start z edytora (<see cref="StartDesign"/>).</summary>
        public string StartMenuDesign { get; set; } = "";
        /// <summary>Układ do pokazania; w 4.2 był sam przełącznik stylu - odpowiada mu układ Watted.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string StartMenuLook => StartMenuStyle && StartMenuDesign.Length == 0 ? StartDesign.Presets[1].Design.ToString() : StartMenuDesign;

        // --- skróty klawiszowe i aktualizacje
        public bool HotkeysEnabled { get; set; } = true;
        public bool UpdateCheck { get; set; } = true;
        /// <summary>Wersja, o której użytkownik nie chce już przypomnień.</summary>
        public string UpdateSkip { get; set; } = "";

        // --- reguły aplikacji (tryb eksperta)
        public bool RulesEnabled { get; set; } = true;
        public List<AppRule> Rules { get; set; } = new();

        /// <summary>Części zestawu, których użytkownik nie chce zmieniać (<see cref="LookSets.Parts"/>).</summary>
        public List<string> SetSkip { get; set; } = new();
        /// <summary>Wygląd i tapeta ("ścieżka|styl") sprzed ostatniego zestawu, do cofnięcia.</summary>
        public LookProfile? LookUndo { get; set; }
        public string LookUndoWall { get; set; } = "";
        /// <summary>Wyglądy zapisane przez użytkownika (Wygląd → Zestawy).</summary>
        public List<LookProfile> LookProfiles { get; set; } = new();

        // --- zakładka Testy
        public bool TestCpu { get; set; } = true;
        public bool TestFpu { get; set; } = true;
        public bool TestCache { get; set; }
        public bool TestRam { get; set; }
        public bool TestGpu { get; set; }
        /// <summary>Czas testu stabilności w minutach (0 = bez limitu).</summary>
        public int TestMinutes { get; set; } = 15;
        /// <summary>Temperatura, przy której test stabilności sam się zatrzymuje.</summary>
        public int TestTempLimit { get; set; } = 95;
        /// <summary>Wybrana karta graficzna (nazwa z DirectX).</summary>
        public string TestGpuName { get; set; } = "";
        public int DiskTestMB { get; set; } = 1024;
        public string DiskTestDrive { get; set; } = "";

        // --- historia
        public bool HistoryEnabled { get; set; }
        /// <summary>Ile dni przechowywać: 7, 30, 90 albo 0 = bez limitu.</summary>
        public int HistoryDays { get; set; } = 30;

        // --- wygląd aplikacji (3.0)
        /// <summary>Tło okna: "mica", "acrylic", "tabbed" (Windows 11) albo "solid".</summary>
        public string Backdrop { get; set; } = "solid";
        /// <summary>Zaokrąglenia: "square", "round", "extra".</summary>
        public string Corners { get; set; } = "round";
        /// <summary>Gęstość: "compact", "comfort", "spacious".</summary>
        public string Density { get; set; } = "comfort";
        public bool SidebarCompact { get; set; }
        /// <summary>Skala interfejsu w procentach (90-130).</summary>
        public int UiScale { get; set; } = 100;
        public bool UiAnimations { get; set; } = true;
        /// <summary>Obudowa na pierwszym ekranie: "classic", "aquarium", "compact", "open"; pusty tekst - dobierana sama.</summary>
        public string HomeCase { get; set; } = "";
        /// <summary>Chłodzenie procesora w modelu: "auto" (z czujników), "air" albo "water".</summary>
        public string HomeCooler { get; set; } = "auto";
        /// <summary>Miejsce chłodnicy: "top", "front", "rear" albo "side".</summary>
        public string HomeRadiator { get; set; } = "top";
        /// <summary>Pierwszy ekran: "model" (3D) albo "list" (zwykła specyfikacja).</summary>
        public string HomeView { get; set; } = "model";
        /// <summary>Podzespoły laptopa w modelu: "hover" (klawiatura unosi się po najechaniu), "always" albo "never".</summary>
        public string HomeInside { get; set; } = "hover";
        /// <summary>Pytanie o obudowę i chłodzenie było już pokazane i zamknięte.</summary>
        public bool HomeAsked { get; set; }
        /// <summary>Strona otwierana przy starcie.</summary>
        public string StartPage { get; set; } = "home";

        // --- kształt paska zadań Windows (Personalizacja)
        /// <summary>"default", "floating" (zaokrąglony z odstępem), "pill" (wyspa wokół ikon)
        /// albo "dock" (jeden prostokąt na środku: ikony, a po prawej zegar).</summary>
        public string TbShape { get; set; } = "default";
        public int TbRadius { get; set; } = 12;
        public int TbMargin { get; set; } = 4;
        /// <summary>(3.0.0-3.0.1) zasobnik jako osobna wyspa - zastąpione przez TbTray.</summary>
        public bool TbShowTray { get; set; } = true;
        /// <summary>Tryb wyspy - zegar i zasobnik: "island" (osobna wyspa) albo "hidden".</summary>
        public string TbTray { get; set; } = "";

        // --- zasobnik i zegar
        /// <summary>Zasobnik Watted z edytora (<see cref="TrayDesign"/>). Null - ustawienia sprzed 4.3.2.</summary>
        public string? TrayLook { get; set; }
        /// <summary>To, co wybrał użytkownik; na niektórych paskach obowiązuje dopiero po powrocie do paska Windows.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public TrayDesign TrayChoice => _tray is { } t && t.Text == TrayLook ? t.Design : (_tray = (TrayLook, TrayDesign.Parse(TrayLook))).Value.Design;
        /// <summary>Zasobnik, który naprawdę stoi na pasku (<see cref="TrayDesign.Needed"/>).</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public TrayDesign Tray => TrayDesign.Needed(TbShape) ? TrayChoice with { Own = true, Panels = true } : TrayChoice;
        private (string? Text, TrayDesign Design)? _tray;
        /// <summary>Adres dla pozycji "ping": nazwa, IP albo "router".</summary>
        public string PingHost { get; set; } = NetMeter.DefaultHost;
        /// <summary>Podłączone kalendarze (adresy zaszyfrowane kontem Windows).</summary>
        public List<CalendarLink> Calendars { get; set; } = new();

        /// <summary>Klucze, których już nie ma: przydają się tylko do przeniesienia starych ustawień.</summary>
        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? Old { get; set; }

        /// <summary>Automatyczny tryb ciemny Windows według godzin (Watted przełącza go sam).</summary>
        public bool AutoDark { get; set; }
        public string AutoDarkFrom { get; set; } = "20:00";
        public string AutoDarkTo { get; set; } = "07:00";

        /// <summary>Ekran powitalny przy uruchomieniu (nie przy starcie z Windows).</summary>
        public bool UiSplash { get; set; } = true;
        /// <summary>Ten sam kształt na paskach dodatkowych monitorów.</summary>
        public bool TbAllMonitors { get; set; } = true;
        /// <summary>Wydanie Watted i Windows, przy którym Eksplorator zamykał się z błędem po zmianach na pasku; puste - w porządku.</summary>
        public string BarBlocked { get; set; } = "";

        // --- własna ikona przycisku Start
        /// <summary>"default" (logo Windows) albo: bolt, grid, ring, spark, hex, orbit, letter, custom.</summary>
        public string StartIcon { get; set; } = "default";
        /// <summary>Tło ikony: "match" (kolor paska), "accent", "dark", "light".</summary>
        public string StartIconTile { get; set; } = "match";
        public string StartIconLetter { get; set; } = "";

        /// <summary>Litera na ikonie Start, gdy użytkownik nie wpisał własnej: inicjał nazwy konta Windows.</summary>
        public string StartLetterOrDefault
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(StartIconLetter)) return StartIconLetter.Trim();
                var u = Environment.UserName;
                return string.IsNullOrEmpty(u) ? "W" : char.ToUpper(u[0]).ToString();
            }
        }
        public string StartIconPath { get; set; } = "";

        /// <summary>
        /// Oryginalne wartości ustawień Windows zmienionych w Watted (do przywrócenia).
        /// Klucz: "HKCU\ścieżka|nazwa", wartość: "d:123", "s:tekst" albo "-" (nie istniała).
        /// </summary>
        public Dictionary<string, string> TweakBackup { get; set; } = new();

        public static readonly string[] AllWidgetItems = { "total", "cpu", "gpu", "cpuTemp", "gpuTemp", "cpuLoad", "gpuLoad", "battery", "devices" };

        private static string FilePath => Path.Combine(Log.Folder, "settings.json");

        public static AppSettings Load()
        {
            AppSettings s;
            try
            {
                s = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()
                    : new AppSettings { Theme = "dark" };   // nowy użytkownik wybiera styl na pierwszym ekranie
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
            LookProfiles = (LookProfiles ?? new List<LookProfile>()).Where(p => p != null && p.Name.Length > 0 && p.Values != null).Take(30).ToList();
            CreatedPlans = (CreatedPlans ?? new List<string>()).Where(g => Guid.TryParse(g, out _)).Distinct().ToList();
            if (Language is not ("auto" or "pl" or "en")) Language = "auto";
            if (Theme is not ("system" or "dark" or "light")) Theme = "system";
            if (Accent is not ("style" or "orange" or "amber" or "blue" or "green" or "purple" or "pink" or "red" or "teal" or "system")) Accent = "style";
            if (!AppStyles.IsKnown(Style)) Style = AppStyles.Default;
            StyleWindowsBackup ??= new Dictionary<string, string>();
            if (StyleWindows) StyleAuto = false;
            if (TrayValue is not ("total" or "cpu" or "gpu" or "logo")) TrayValue = "total";
            if (TrayStyle is not ("level" or "accent" or "plain")) TrayStyle = "level";
            if (ChartMinutes is not (1 or 5 or 15)) ChartMinutes = 5;
            if (RefreshSeconds is not (1 or 2 or 5)) RefreshSeconds = 1;

            // do 4.3.2 zegar i ikony systemu dało się włożyć do widżetu; teraz ma je zasobnik Watted
            bool clockInWidget = SettingsVersion >= 3 && WidgetEnabled && WidgetItems != null && (WidgetItems.Contains("clock") || WidgetItems.Contains("quick"));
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
            // do 4.3.2 widżet mógł też stać w wyspie i na środku paska - teraz to jedno miejsce, za ikonami
            WidgetAnchor = WidgetAnchor switch { "left" => "left", "beside" or "island" or "center" => "beside", _ => "tray" };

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
            NotifyDriveTempC = Math.Clamp(NotifyDriveTempC, 40, 90);
            NotifyDiskSpacePct = Math.Clamp(NotifyDiskSpacePct, 2, 30);
            LastSummaryDay ??= "";
            UpdateSkip ??= "";

            OverlayOpacity = Math.Clamp(OverlayOpacity, 20, 100);
            OverlayFontSize = Math.Clamp(OverlayFontSize, 9, 28);
            if (OverlayX is { } ox && (double.IsNaN(ox) || double.IsInfinity(ox))) OverlayX = null;
            if (OverlayY is { } oy && (double.IsNaN(oy) || double.IsInfinity(oy))) OverlayY = null;

            DeskItems ??= new List<string>();
            DeskPos ??= new Dictionary<string, string>();
            DeskFolders = Core.DeskPins.Add(Array.Empty<string>(), DeskFolders ?? new List<string>()).Where(f => f.IndexOf('|') < 0).Take(Core.DeskPins.MaxFolders).ToList();
            if (DeskPinsFolder is { Length: > 0 } old)
            {
                // folder zamiast przypiętych to teraz osobny widżet, w tym samym miejscu
                if (DeskItems.Remove("pins"))
                {
                    if (!DeskFolders.Contains(old, StringComparer.OrdinalIgnoreCase)) DeskFolders.Add(old);
                    DeskItems.Add("folders");
                    if (DeskPos.Remove("pins", out var at)) DeskPos[FolderKey(old)] = at;
                    if (DeskPins is { Count: > 0 }) DeskItems.Add("pins");
                }
            }
            DeskPinsFolder = "";
            var kinds = new[] { "clock", "calendar", "weather", "hardware", "battery", "shelf", "folders", "pins", "note", "countdown", "photo" };
            DeskItems = DeskItems.Where(kinds.Contains).Distinct().ToList();
            if (DeskFolders.Count == 0) DeskItems.Remove("folders");
            DeskPos = DeskPos.Where(p => (kinds.Contains(p.Key) || DeskFolders.Any(f => FolderKey(f) == p.Key)) && p.Value != null).ToDictionary(p => p.Key, p => p.Value);
            DeskScale = Math.Clamp(DeskScale, 70, 160);
            DeskOpacity = Math.Clamp(DeskOpacity, 0, 100);
            DeskPins = Core.DeskPins.Add(Array.Empty<string>(), DeskPins ?? new List<string>());
            DeskNote ??= "";
            if (DeskNote.Length > MaxNote) DeskNote = DeskNote[..MaxNote];
            DeskCountName ??= "";
            if (Countdown.Parse(DeskCountDate) == null) DeskCountDate = "";
            DeskPhoto ??= "";
            WeatherCity ??= "";
            // w 4.6.0 czarny ekran należał do jednego przełącznika z przesuwaniem, a 0 minut znaczyło "nigdy"
            if (SettingsVersion < 6) OledScreen |= OledCare && OledMinutes > 0;
            if (!Core.OledCare.Minutes.Contains(OledMinutes)) OledMinutes = 5;
            if (WeatherLat is not (>= -90 and <= 90) || WeatherLon is not (>= -180 and <= 180)) WeatherLat = WeatherLon = null;
            if (FlyoutPosition is not ("bottom" or "top")) FlyoutPosition = "bottom";
            if (FlyoutAnim is not ("expand" or "slide" or "pop" or "fade" or "none")) FlyoutAnim = "expand";
            FlyoutStay = Math.Clamp(FlyoutStay, 5, 100);
            if (FlyoutColor is not ("style" or "orange" or "amber" or "red" or "pink" or "purple" or "blue" or "teal" or "green" or "system")) FlyoutColor = "style";

            if (TestMinutes is not (0 or 1 or 5 or 15 or 30 or 60)) TestMinutes = 15;
            TestTempLimit = Math.Clamp(TestTempLimit, 70, 105);
            TestGpuName ??= "";
            if (DiskTestMB is not (256 or 1024 or 4096)) DiskTestMB = 1024;
            DiskTestDrive ??= "";

            if (Backdrop is not ("mica" or "acrylic" or "tabbed" or "solid")) Backdrop = "solid";
            if (Corners is not ("square" or "round" or "extra")) Corners = "round";
            if (Density is not ("compact" or "comfort" or "spacious")) Density = "comfort";
            UiScale = Math.Clamp(UiScale, 80, 140);
            if (StartPage == "taskbar") StartPage = "personalize";   // do 3.9.0 widżety miały osobną stronę
            if (HomeCase is not ("" or "classic" or "aquarium" or "compact" or "open")) HomeCase = "";
            if (HomeCooler is not ("auto" or "air" or "water")) HomeCooler = "auto";
            if (HomeRadiator is not ("top" or "front" or "rear" or "side")) HomeRadiator = "top";
            if (HomeView is not ("model" or "list")) HomeView = "model";
            if (HomeInside is not ("hover" or "always" or "never")) HomeInside = "hover";
            if (StartPage is not ("home" or "power" or "personalize" or "history")) StartPage = "home";
            if (TbShape is not ("default" or "floating" or "pill" or "dock")) TbShape = "default";
            if (TrayLook == null)
            {
                // zmienione opcje zasobnika doku przechodzą, nietknięte dostają nowy wygląd z pudełka
                var none = new Dictionary<string, JsonElement>();
                var was = TrayDesign.FromDock(Old ?? none);
                TrayLook = TbShape == "dock" || was != TrayDesign.FromDock(none) ? was.ToString() : "";
            }
            Old = null;
            PingHost = PingHost == NetMeter.Router ? PingHost : NetMeter.CleanHost(PingHost) ?? NetMeter.DefaultHost;
            Calendars = (Calendars ?? new List<CalendarLink>()).Where(c => c is { Hidden.Length: > 0 }).DistinctBy(c => c.Hidden).Take(Agenda.MaxLinks).ToList();
            if (!DarkSchedule.TryParse(AutoDarkFrom, out _)) AutoDarkFrom = "20:00";
            if (!DarkSchedule.TryParse(AutoDarkTo, out _)) AutoDarkTo = "07:00";
            TbRadius = Math.Clamp(TbRadius, 0, 40);
            TbMargin = Math.Clamp(TbMargin, 0, 24);
            if (TbTray is not ("island" or "hidden")) TbTray = TbShowTray ? "island" : "hidden";
            if (clockInWidget && TbShape != "dock")
            {
                TrayLook = (TrayChoice with { Own = true }).ToString();
                TbTray = "island";
            }
            if (SettingsVersion < 3) SettingsVersion = 3;
            // 3.9: jeden styl zamiast motywu i akcentu osobno; pełne, neutralne tło zamiast Miki
            if (SettingsVersion < 4)
            {
                (Style, StyleAuto) = FromTheme(Theme);
                if (Accent == "amber") Accent = "style";
                Backdrop = "solid";
                SettingsVersion = 4;
            }
            // 4.4: dok ma prawdziwy zasobnik, do wyboru jak na każdym pasku - kto miał dok, zostaje przy zegarze Watted.
            // Nietknięte zaokrąglenie 24 robiło z paska owal, nowe 12 daje prostokąt z zaokrąglonymi rogami
            if (SettingsVersion < 5)
            {
                if (TbRadius == 24) TbRadius = 12;
                if (TbShape == "dock") TrayLook = (TrayChoice with { Own = true }).ToString();
                SettingsVersion = 5;
            }
            if (SettingsVersion < 6) SettingsVersion = 6;
            if (StartIcon is not ("default" or "bolt" or "grid" or "ring" or "spark" or "hex" or "orbit" or "letter" or "custom")) StartIcon = "default";
            if (StartIconTile is not ("match" or "accent" or "dark" or "light")) StartIconTile = "match";
            StartIconLetter = (StartIconLetter ?? "").Trim();
            if (StartIconLetter.Length > 2) StartIconLetter = StartIconLetter[..2];
            StartIconPath ??= "";
            BarBlocked ??= "";
            TweakBackup ??= new Dictionary<string, string>();

            SetSkip = (SetSkip ?? new List<string>()).Where(k => LookSets.Parts.Any(p => p.Key == k)).Distinct().ToList();
            LookUndoWall ??= "";

            // reguły: bez pustych nazw, bez ".exe", bez powtórzeń, tylko znane tryby
            var rules = new List<AppRule>();
            foreach (var r in Rules ?? new List<AppRule>())
            {
                if (r == null) continue;
                var name = NormalizeProcessName(r.Process);
                if (name.Length == 0 || rules.Any(x => x.Process.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                if (r.Profile is not ("eco" or "quiet" or "balanced" or "performance")) continue;
                rules.Add(new AppRule { Process = name, Profile = r.Profile });
            }
            Rules = rules;
        }

        /// <summary>Styl odpowiadający motywowi sprzed 3.9 (także w starych profilach wyglądu).</summary>
        public static (string Style, bool Auto) FromTheme(string theme) =>
            theme == "light" ? ("light", false) : (AppStyles.Default, theme == "system");

        /// <summary>"Game.EXE " → "Game" (porównania bez rozróżniania wielkości liter).</summary>
        public static string NormalizeProcessName(string? name)
        {
            var n = (name ?? "").Trim().Trim('"');
            int slash = Math.Max(n.LastIndexOf('\\'), n.LastIndexOf('/'));
            if (slash >= 0) n = n[(slash + 1)..];
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
            return n.Trim();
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
