using System.Collections.Generic;
using System.Globalization;

namespace Watted.Setup
{
    /// <summary>Teksty instalatora po polsku i angielsku (język Windows, przełączany w pasku tytułu).</summary>
    public static class S
    {
        public static string Lang { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? "pl" : "en";

        public static CultureInfo Culture => Lang == "pl" ? new CultureInfo("pl-PL") : new CultureInfo("en-US");

        public static string T(string key) =>
            Texts.TryGetValue(key, out var t) ? (Lang == "pl" ? t.Pl : t.En) : key;

        public static string F(string key, params object[] args) => string.Format(Culture, T(key), args);

        /// <summary>Rozmiar w czytelnej postaci (1,2 GB / 152 MB / 300 KB).</summary>
        public static string Size(long bytes)
        {
            if (bytes < 0) return "?";
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString(bytes >= 100L << 30 ? "0" : "0.0", Culture) + " GB";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0", Culture) + " MB";
            return System.Math.Max(1, bytes / 1024).ToString("0", Culture) + " KB";
        }

        private static readonly Dictionary<string, (string Pl, string En)> Texts = new Dictionary<string, (string, string)>
        {
            ["Title"] = ("Instalator Watted", "Watted Setup"),
            ["Minimize"] = ("Minimalizuj", "Minimize"),
            ["Close"] = ("Zamknij", "Close"),

            // powitanie
            ["Version"] = ("Wersja {0}", "Version {0}"),
            ["Lead"] = ("Windows dopasowany do Ciebie.", "Windows, tailored to you."),
            ["Start"] = ("Zacznij", "Get started"),
            ["Next"] = ("Dalej", "Next"),
            ["Install"] = ("Zainstaluj", "Install"),
            ["UpgradeTitle"] = ("Aktualizacja Watted", "Watted update"),
            ["UpgradeFromTo"] = ("{0}  →  {1}", "{0}  →  {1}"),
            ["UpgradeLead"] = ("Twoje ustawienia i moduły zostają.", "Your settings and modules stay."),
            ["Update"] = ("Aktualizuj", "Update"),
            ["DowngradeLead"] = ("Zainstalowana jest nowsza wersja ({0}). Ten instalator zastąpi ją wersją {1}.",
                                 "A newer version ({0}) is installed. This setup replaces it with version {1}."),
            ["SameTitle"] = ("Watted {0} jest zainstalowany", "Watted {0} is installed"),
            ["SameLead"] = ("Zmień moduły, napraw instalację albo odinstaluj.", "Change modules, repair or uninstall."),
            ["ChangeModules"] = ("Zmień moduły", "Change modules"),
            ["Repair"] = ("Napraw", "Repair"),
            ["Uninstall"] = ("Odinstaluj", "Uninstall"),
            ["License"] = ("Licencja MIT", "MIT License"),
            ["Offline"] = ("Wszystko jest w tym instalatorze – internet nie jest potrzebny.", "Everything is inside this installer – no internet needed."),

            // wybór
            ["PickTitle"] = ("Wybierz moduły", "Choose modules"),
            ["OptionsTitle"] = ("Ostatnie ustawienia", "Last settings"),
            ["OptionsSub"] = ("Wszystko zmienisz później w Watted.", "You can change all of it later in Watted."),
            ["Launching"] = ("Uruchamianie Watted…", "Starting Watted…"),
            ["LaunchingSlow"] = ("Pierwsze uruchomienie trwa chwilę dłużej - Windows sprawdza nowy program.", "The first start takes a little longer - Windows is checking the new program."),
            ["StepStart"] = ("Start", "Start"),
            ["StepModules"] = ("Moduły", "Modules"),
            ["StepOptions"] = ("Ustawienia", "Settings"),
            ["StepInstall"] = ("Instalacja", "Install"),
            ["StepDone"] = ("Gotowe", "Done"),
            ["CoreTitle"] = ("Watted", "Watted"),
            ["CoreDesc"] = ("Podstawa programu", "The app itself"),
            ["CoreInfo"] = ("Pasek zadań, menu Start, widżety i cały wygląd Windows, a do tego Twój komputer na żywo i zasilanie. Instaluje się zawsze.",
                            "The taskbar, Start menu, widgets and the whole look of Windows, plus your computer live and power settings. Always installed."),
            ["TestsTitle"] = ("Testy", "Tests"),
            ["TestsDesc"] = ("Testy sprzętu i stabilności", "Hardware and stability tests"),
            ["TestsInfo"] = ("Test stabilności, który sam się zatrzyma przy za wysokiej temperaturze, wydajność procesora, pamięci, grafiki i dysków, a do tego monitor, klawiatura, mysz, dźwięk, bateria i raport sprzętu. Potrzebuje sterownika PawnIO.",
                             "A stability test that stops by itself when it gets too hot, CPU, memory, graphics and drive performance, plus monitor, keyboard, mouse, sound, battery and a hardware report. Needs the PawnIO driver."),
            ["ToolsTitle"] = ("Narzędzia", "Tools"),
            ["ToolsDesc"] = ("Sprzątanie i porządek w systemie", "Cleanup and a tidy system"),
            ["ToolsInfo"] = ("Sprzątanie z podglądem, co zajmuje miejsce na dysku, ustawienia prywatności, usuwanie dodatków Windows i sieć (DNS, ping, Wi-Fi).",
                             "Cleanup with a preview, what takes up disk space, privacy settings, removing Windows extras and network tools (DNS, ping, Wi-Fi)."),
            ["PawnTitle"] = ("Sterownik PawnIO", "PawnIO driver"),
            ["PawnDesc"] = ("Dokładny odczyt procesora", "Exact CPU readings"),
            ["PawnInfo"] = ("Bezpłatny, podpisany sterownik do odczytu mocy, temperatury i taktowania procesora oraz wentylatorów. Bez niego część odczytów jest przybliżona.",
                            "A free, signed driver for CPU power, temperature and clock speed and fan readings. Without it some readings are approximate."),
            ["DesktopInfo"] = ("Ikona Watted na pulpicie. Skrót w menu Start jest zawsze.", "A Watted icon on the desktop. The Start menu shortcut is always added."),
            ["AutostartInfo"] = ("Watted włącza się po zalogowaniu i działa w tle, z ikoną przy zegarze.", "Watted starts when you sign in and runs in the background, with an icon next to the clock."),
            ["FolderInfo"] = ("Folder programu. Ustawienia są osobno, w %AppData%\\Watted.", "The app's folder. Settings are kept separately in %AppData%\\Watted."),
            ["ChipAlways"] = ("Zawsze", "Always"),
            ["ChipRecommended"] = ("Zalecany", "Recommended"),
            ["ChipInstalled"] = ("Już zainstalowany", "Already installed"),
            ["ChipNeedsPawn"] = ("Wymaga PawnIO", "Needs PawnIO"),
            ["ChipModule"] = ("Moduł", "Module"),
            ["DepPawn"] = ("Moduł {0} wymaga sterownika PawnIO. Bez niego nie będą pokazywane czujniki procesora.", "The {0} module requires the PawnIO driver. Without it, processor sensors are not shown."),
            ["Folder"] = ("Folder", "Folder"),
            ["Change"] = ("Zmień…", "Change…"),
            ["PickFolder"] = ("Wybierz folder dla Watted", "Choose a folder for Watted"),
            ["DesktopIcon"] = ("Skrót na pulpicie", "Desktop shortcut"),
            ["Autostart"] = ("Uruchamiaj razem z Windows", "Start with Windows"),
            ["Space"] = ("Potrzebne miejsce: {0}  ·  wolne: {1}", "Space needed: {0}  ·  free: {1}"),
            ["NoSpace"] = ("Za mało miejsca na tym dysku – wybierz inny folder.", "Not enough space on this drive – choose another folder."),
            ["Running"] = ("Watted jest uruchomiony – na czas instalacji zostanie zamknięty i włączony ponownie.",
                           "Watted is running – it will close during setup and start again."),
            ["Back"] = ("Wstecz", "Back"),
            ["SaveChanges"] = ("Zapisz zmiany", "Apply changes"),
            ["Cancelled"] = ("Instalacja przerwana – nic nie zostało zmienione.", "Setup cancelled – nothing was changed."),

            // postęp
            ["Installing"] = ("Instalowanie…", "Installing…"),
            ["Updating"] = ("Aktualizowanie…", "Updating…"),
            ["StepClose"] = ("Zamykanie Watted", "Closing Watted"),
            ["StepFiles"] = ("Kopiowanie plików", "Copying files"),
            ["StepDriver"] = ("Sterownik PawnIO", "PawnIO driver"),
            ["StepRegister"] = ("Skróty i rejestracja", "Shortcuts and registration"),
            ["Cancel"] = ("Anuluj", "Cancel"),
            ["CancelAsk"] = ("Przerwać instalację? Nic nie zostanie zmienione.", "Cancel setup? Nothing will be changed."),
            ["Yes"] = ("Przerwij", "Cancel setup"),
            ["No"] = ("Kontynuuj", "Continue"),

            // koniec
            ["DoneTitle"] = ("Gotowe", "Done"),
            ["DoneLead"] = ("Watted {0} jest zainstalowany. Znajdziesz go w menu Start.", "Watted {0} is installed. You'll find it in the Start menu."),
            ["DoneUpdated"] = ("Watted jest zaktualizowany do wersji {0}.", "Watted has been updated to version {0}."),
            ["DriverFailed"] = ("Sterownik PawnIO się nie zainstalował (kod {0}). Możesz go doinstalować w Watted, w Ustawieniach.",
                                "The PawnIO driver didn't install (code {0}). You can add it later in Watted's Settings."),
            ["DriverRestart"] = ("Sterownik PawnIO zacznie działać po ponownym uruchomieniu komputera.", "The PawnIO driver will start working after you restart your computer."),
            ["Launch"] = ("Uruchom Watted", "Start Watted"),
            ["Finish"] = ("Zamknij", "Close"),

            // błąd
            ["ErrTitle"] = ("Błąd instalacji", "Setup error"),
            ["ErrSpace"] = ("Za mało miejsca na dysku. Zwolnij miejsce albo wybierz inny folder.", "Not enough disk space. Free some space or choose another folder."),
            ["ErrInUse"] = ("Nie udało się podmienić plików – któryś jest używany. Zamknij Watted i spróbuj ponownie. Poprzednia wersja została bez zmian.",
                            "Files couldn't be replaced – one of them is in use. Close Watted and try again. The previous version is unchanged."),
            ["ErrAccess"] = ("Brak dostępu do folderu. Wybierz inny folder i spróbuj ponownie.", "Access to the folder was denied. Choose another folder and try again."),
            ["ErrCorrupt"] = ("Plik instalatora jest uszkodzony. Pobierz go ponownie ze strony Watted.", "The setup file is damaged. Download it again from the Watted page."),
            ["ErrGeneric"] = ("Instalacja się nie udała. Poprzednia wersja została bez zmian.", "Setup failed. The previous version is unchanged."),
            ["ErrDetail"] = ("Szczegóły: {0}", "Details: {0}"),
            ["OpenLog"] = ("Otwórz dziennik", "Open log"),
            ["Retry"] = ("Spróbuj ponownie", "Try again"),

            // start
            ["NoPayload"] = ("Ten instalator jest niekompletny (brak plików Watted). Pobierz go ponownie.", "This setup is incomplete (Watted files are missing). Download it again."),
            ["NeedsOs"] = ("Watted wymaga 64-bitowego Windows 10 (wersja 1809) albo nowszego.", "Watted needs 64-bit Windows 10 (version 1809) or newer."),
            ["AlreadyRunning"] = ("Instalator Watted jest już uruchomiony.", "Watted Setup is already running."),
            ["SilentTitle"] = ("Aktualizowanie Watted…", "Updating Watted…"),
            ["SilentLead"] = ("Za chwilę Watted uruchomi się ponownie.", "Watted will start again in a moment."),
        };
    }
}
