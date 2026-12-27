# Jak działa Watted

[Strona projektu](../README.pl.md) · [English](how-it-works.md)

Watted to natywna aplikacja Windows napisana w **C# / .NET 8 (WPF)**. Najważniejsze elementy:

| Obszar | Rozwiązanie |
|---|---|
| Moc, temperatura i obciążenie CPU / GPU | [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) – czujniki RAPL (Intel), SMU (AMD) i sterowniki kart graficznych |
| Dostęp do rejestrów procesora | Sterownik [PawnIO](https://pawnio.eu) (nowoczesny, podpisany następca WinRing0) |
| Bateria laptopa | `IOCTL_BATTERY_*` przez SetupAPI, awaryjnie WMI `root\wmi`, plus `GetSystemPowerStatus` |
| Baterie urządzeń Bluetooth | Właściwości urządzeń PnP (`DEVPKEY` poziomu baterii i stanu połączenia), odczyt co 5 s |
| Tryby i plany zasilania | `powrprof.dll`: `PowerSetActiveScheme`, `PowerRead/WriteAC/DCValueIndex`, `PowerSetUserConfiguredAC/DCPowerMode` (tryb zasilania Windows 11), `PowerSetActiveOverlayScheme` (starsze wersje) |
| Pasek zadań w Windows 11 | Ta sama mała biblioteka co dla menu Start, wczytywana przez Windows do Eksploratora przez udokumentowaną diagnostykę XAML (`InitializeXamlDiagnosticsEx`); przesuwa elementy paska i pokazuje obrazy narysowane przez Watted, z pamięci wspólnej. Oddaje pasek, gdy tylko Watted się skończy, także po awarii |
| Ikona przy zegarze i powiadomienia | `NotifyIcon` (Windows Forms) z rysowaną ikoną, własne okienko powiadomień WPF |
| Autostart | Zadanie w Harmonogramie zadań (start z uprawnieniami bez pytania UAC, także na baterii) |
| Specyfikacja komputera | WMI (`Win32_*`, `MSFT_PhysicalDisk`, `WmiMonitorID`), rejestr i API ekranów – odczyt raz, w tle |
| Model komputera | Własne rysowanie wielokątów w WPF, bez silnika 3D i tekstur; układ części liczony z listy sprzętu, obraz odświeżany tylko przy zmianach |
| Zapasowy odczyt procesora | Liczniki „Energy Meter” Windows (RAPL), `GetSystemTimes` i strefa termiczna ACPI – bez sterownika |
| Pasek zadań w Windows 10 | Region okna (`SetWindowRgn`) dla kształtu pływającego i małe okno WPF dla widżetu |
| Ustawienia Windows | Ustawienia użytkownika w rejestrze z `WM_SETTINGCHANGE`, `SystemParametersInfo`, `SHAppBarMessage`; oryginalne wartości są zapisywane do przywrócenia jednym kliknięciem |
| Widżety na pulpicie | Okna WPF należące do okna pulpitu, zawsze pod innymi oknami; bez odświeżania, gdy są zasłonięte |
| Widżety z plikami i półka | Osobny, mały program w C++ bez uprawnień administratora (`native/shelf`), bo Windows nie przepuszcza przeciągania plików między Eksploratorem a oknami administratora. Używa przeciągania OLE, a upuszczenie do folderu zostawia kodowi Eksploratora. Działa tylko wtedy, gdy coś z tego jest włączone, i kończy się razem z Watted |
| Pasek głośności i jasności | `RegisterHotKey` na klawiszach głośności, powiadomienia zasilania i `SetWinEventHook` dla jasności (pasek Windows jest chowany tylko wtedy, gdy wywołała go jasność albo głośność), Core Audio do poziomu, sterowanie multimediami Windows (`GlobalSystemMediaTransportControls`) do muzyki |
| Autostart i menu pod prawym przyciskiem | Te same przełączniki w rejestrze, których używa Menedżer zadań i Windows (`StartupApproved`, `Shell Extensions\Blocked`); wpływ na start z raportów, które zapisuje sam Windows |
| Tło okna | Systemowe tło DWM (Mica / Akryl) w Windows 11 22H2+ |
| Statystyki | Lokalne pliki CSV w `%AppData%\Watted\history` |
| Instalator | Własny: WPF na .NET Framework 4.7.2 (jest w każdym Windows 10/11, więc startuje od razu), pliki spakowane LZMS z Windows Compression API i sprawdzane sumą SHA-256, podmieniane w całości z wycofaniem przy błędzie; zależności części (Testy → PawnIO), PawnIO instalowany tylko, gdy go nie ma; deinstalację wykonuje sam Watted (`Watted.exe --uninstall`) |
| Budowanie i wydania | PowerShell (`scripts/build.ps1`) i GitHub Actions – tag `v*` buduje instalator, wersję przenośną i wydanie |

Program jest kompilowany jako jeden plik `Watted.exe` (self-contained, bez instalowania .NET), bez kompresji
pliku – dzięki temu startuje szybko, a rozmiar pobierania zmniejsza kompresja instalatora (LZMS).

## Dokładność pomiarów

- Moc CPU i GPU pochodzi z czujników samych układów. To pomiar mocy układu, nie gniazdka – zasilacz, płyta główna,
  RAM, dyski i wentylatory nie są wliczane.
- Na komputerze stacjonarnym „Łącznie” to suma CPU + GPU. Na laptopie zasilanym z baterii – rzeczywisty pobór
  całego komputera z baterii.
- Część baterii aktualizuje odczyt co kilka–kilkanaście sekund, więc „reszta systemu” bywa opóźniona.
