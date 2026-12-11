<p align="center"><a href="README.md">English</a> · <b>Polski</b></p>

<p align="center"><img src="Assets/icon.png" width="104" alt="Watted"></p>

<h1 align="center">Watted</h1>

<p align="center">
  <b>Ile watów pobiera Twój komputer – na żywo, komponent po komponencie.</b><br>
  Procesor, każda karta graficzna, bateria laptopa i urządzenia Bluetooth w jednym, prostym oknie.
</p>

<p align="center">
  <a href="https://github.com/KYOT8/Watted/releases/latest"><img src="https://img.shields.io/github/v/release/KYOT8/Watted?label=wersja&color=2ea043" alt="Wersja"></a>
  <a href="https://github.com/KYOT8/Watted/releases"><img src="https://img.shields.io/github/downloads/KYOT8/Watted/total?label=pobrania" alt="Pobrania"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet" alt=".NET 8">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licencja-MIT-blue" alt="Licencja MIT"></a>
</p>

<p align="center">
  <img src="docs/screenshots/pl-readings.png" width="49%" alt="Odczyty – pobór mocy procesora, grafiki i reszty systemu na żywo">
  <img src="docs/screenshots/pl-power.png" width="49%" alt="Tryby mocy – Eko, Cichy, Zrównoważony, Wydajny">
</p>

---

## Spis treści

- [Najważniejsze funkcje](#najważniejsze-funkcje)
- [Pobieranie i instalacja](#pobieranie-i-instalacja)
- [Tryb prosty i tryb eksperta](#tryb-prosty-i-tryb-eksperta)
- [Jak to działa](#jak-to-działa)
- [Dokładność pomiarów](#dokładność-pomiarów)
- [Prywatność](#prywatność)
- [Budowanie ze źródeł](#budowanie-ze-źródeł)
- [Autor i licencja](#autor)

## Najważniejsze funkcje

### Odczyty
- **Procesor** – pobór całego układu (a gdy czujnik jest dostępny także rdzeni i zintegrowanej grafiki), temperatura i obciążenie
- **Każda karta graficzna osobno** – NVIDIA, AMD Radeon, Intel Arc i grafiki zintegrowane, także kilka naraz (np. laptop z iGPU + GeForce)
- **Reszta systemu** (ekran, dysk, Wi-Fi…) – na laptopie zasilanym z baterii, jako szacunek: pobór z baterii minus CPU i GPU
- **Łączny pobór** w dużej liczbie na górze okna
- **Bateria laptopa** – kondycja w % i Wh, liczba cykli, naładowanie, moc ładowania/rozładowania i szacowany czas
- **Baterie urządzeń Bluetooth** – mysz, klawiatura, słuchawki, pady; znikają po rozłączeniu urządzenia

Wszystko jest wykrywane automatycznie, bez listy obsługiwanych modeli. Gdy czujnika nie da się odczytać,
Watted pokazuje „brak danych” zamiast zer, a na komputerze stacjonarnym w ogóle nie ma sekcji baterii.

### Tryby mocy
- **Eko / Cichy / Zrównoważony / Wydajny** – jedno kliknięcie ustawia Windows: tryb zasilania (widoczny też w Ustawieniach Windows), maksymalną wydajność procesora i turbo. Działa także na laptopach, na których Windows ma tylko jeden plan zasilania
- **Automatyczna zmiana trybu** po podłączeniu i odłączeniu zasilacza (laptop)
- **Ekran i uśpienie** – po jakim czasie wyłączać ekran i usypiać komputer
- **Limit mocy procesora w watach** (tryb eksperta) – np. „nie więcej niż 25 W”; Watted pilnuje go co 250 ms
- **Plany zasilania Windows** (tryb eksperta) – przełączanie, dodawanie ukrytych planów wbudowanych i usuwanie własnych

### Pasek zadań
- **Widżet obok zegara** – wybrane wartości (łącznie, CPU, GPU, temperatury, obciążenie, bateria, urządzenia Bluetooth z ikoną) w ustalonej przez Ciebie kolejności; stała szerokość, więc nic nie skacze przy zmianie liczb. Kolor, rozmiar, pogrubienie, podpisy, separator, tło, pozycja, przesuwanie myszą i ukrywanie w grach na pełnym ekranie
- **Ikona przy zegarze** – kafelek z liczbą watów w kolorze obciążenia, z podpowiedzią po najechaniu

### Statystyki (opcjonalnie, domyślnie wyłączone)
- Zapis średnich z każdej minuty, wykresy dnia, tygodnia i miesiąca, zużycie w kWh
- Na laptopie: **kondycja baterii w kolejnych dniach** (wykres jej zużycia)
- Eksport do CSV dopasowany do Excela, okres przechowywania 7 / 30 / 90 dni lub bez limitu

### Powiadomienia (opcjonalnie)
- Słaba bateria urządzeń Bluetooth, słaba lub naładowana bateria laptopa, wysoka temperatura CPU i GPU, wysoki łączny pobór
- Każdy rodzaj włączasz osobno i sam ustawiasz próg; powiadomienie pojawia się raz po przekroczeniu progu
- Własne okienko Watted w rogu ekranu albo zwykłe powiadomienie Windows

### Wygoda
- Język polski i angielski, motyw jasny / ciemny / systemowy
- Autostart z Windows, praca w tle przy zegarze, okno zawsze na wierzchu
- Szybki start i znikome obciążenie – odczyt czujników trwa zwykle kilkanaście milisekund, ok. 0,5% CPU

## Pobieranie i instalacja

1. Pobierz **`Watted-Setup-x.y.z.exe`** z zakładki [Releases](https://github.com/KYOT8/Watted/releases/latest).
2. Uruchom i klikaj „Dalej”.

To wszystko – instalator zawiera program (bez potrzeby instalowania .NET) i sterownik **PawnIO**, potrzebny do
odczytu mocy i temperatury procesora. Domyślna ścieżka to `C:\Program Files\Watted`; powstaje skrót na pulpicie
i w menu Start, a program można normalnie odinstalować w *Ustawienia → Aplikacje*.

**Wersja przenośna:** `Watted-x.y.z-portable.zip` – rozpakuj i uruchom `Watted.exe`. Jeśli brakuje sterownika,
w aplikacji pojawi się przycisk „Zainstaluj automatycznie”.

**Wymagania:** Windows 10 (1809) lub Windows 11, 64-bit. Program prosi o uprawnienia administratora – bez nich
Windows nie pozwala czytać czujników procesora ani zmieniać ustawień zasilania.

> [!NOTE]
> Pliki nie są jeszcze podpisane cyfrowo, więc Windows SmartScreen może pokazać ostrzeżenie
> („Więcej informacji” → „Uruchom mimo to”). Na komputerach z włączoną Inteligentną kontrolą aplikacji
> instalator może zostać zablokowany. Podpis jest w przygotowaniu – zasady: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Tryb prosty i tryb eksperta

Przełącznik **Prosty / Ekspert** znajduje się w prawym górnym rogu, pod przyciskiem ustawień.

| | Prosty | Ekspert |
|---|---|---|
| Odczyty, bateria, urządzenia | ✓ | ✓ |
| Wykres z ostatnich minut | – | ✓ |
| Tryby Eko / Cichy / Zrównoważony / Wydajny | ✓ | ✓ |
| Maks. wydajność procesora, turbo wł./wył. | ✓ | ✓ |
| Limit mocy procesora w watach | – | ✓ |
| Min. wydajność procesora, warianty turbo, preferencja energii (EPP) | – | ✓ |
| Lista planów zasilania Windows | – | ✓ |

**Jak działa limit w watach?** Windows nie ma ustawienia „maksymalnie X W”, więc Watted co 250 ms porównuje pobór
procesora z limitem i na bieżąco dopasowuje jego maksymalną wydajność (regulator proporcjonalny). Zakres
dopasowuje się do sprzętu: od 10 W na laptopie i 30 W na PC, do co najmniej 150 / 400 W, a przy mocniejszych
procesorach wyżej. Limit działa, dopóki Watted jest uruchomiony – po zamknięciu programu ustawienia wracają do
poprzednich. Ograniczenie w BIOS-ie (PL1/PPT, tryb ECO) jest dokładniejsze; Watted wygrywa tym, że zmieniasz je od
ręki, bez restartu.

## Jak to działa

Watted to natywna aplikacja Windows napisana w **C# / .NET 8 (WPF)**. Najważniejsze elementy:

| Obszar | Rozwiązanie |
|---|---|
| Moc, temperatura i obciążenie CPU / GPU | [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) – czujniki RAPL (Intel), SMU (AMD) i sterowniki kart graficznych |
| Dostęp do rejestrów procesora | Sterownik [PawnIO](https://pawnio.eu) (nowoczesny, podpisany następca WinRing0) |
| Bateria laptopa | `IOCTL_BATTERY_*` przez SetupAPI, awaryjnie WMI `root\wmi`, plus `GetSystemPowerStatus` |
| Baterie urządzeń Bluetooth | Właściwości urządzeń PnP (`DEVPKEY` poziomu baterii i stanu połączenia), odczyt co 5 s |
| Tryby i plany zasilania | `powrprof.dll`: `PowerSetActiveScheme`, `PowerRead/WriteAC/DCValueIndex`, `PowerSetUserConfiguredAC/DCPowerMode` (tryb zasilania Windows 11), `PowerSetActiveOverlayScheme` (starsze wersje) |
| Widżet na pasku zadań | Przezroczyste okno WPF przypięte do paska (`Shell_TrayWnd`), `SHAppBarMessage`, wykrywanie gier na pełnym ekranie (`SetWinEventHook`) |
| Ikona przy zegarze i powiadomienia | `NotifyIcon` (Windows Forms) z rysowaną ikoną, własne okienko powiadomień WPF |
| Autostart | Zadanie w Harmonogramie zadań (start z uprawnieniami bez pytania UAC, także na baterii) |
| Statystyki | Lokalne pliki CSV w `%AppData%\Watted\history` |
| Instalator | [Inno Setup 6](https://jrsoftware.org/isinfo.php) – instaluje też PawnIO; deinstalację wykonuje sam Watted (`Watted.exe --uninstall`), bo deinstalator Inno bywa blokowany przez Inteligentną kontrolę aplikacji |
| Budowanie i wydania | PowerShell (`scripts/build.ps1`) i GitHub Actions – tag `v*` buduje instalator, wersję przenośną i wydanie |

Program jest kompilowany jako jeden plik `Watted.exe` (self-contained, bez instalowania .NET), bez kompresji
pliku – dzięki temu startuje szybko, a rozmiar pobierania zmniejsza kompresja instalatora (LZMA2).

## Dokładność pomiarów

- Moc CPU i GPU pochodzi z czujników samych układów. To pomiar mocy układu, nie gniazdka – zasilacz, płyta główna,
  RAM, dyski i wentylatory nie są wliczane.
- Na komputerze stacjonarnym „Łącznie” to suma CPU + GPU. Na laptopie zasilanym z baterii – rzeczywisty pobór
  całego komputera z baterii.
- Część baterii aktualizuje odczyt co kilka–kilkanaście sekund, więc „reszta systemu” bywa opóźniona.

## Prywatność

Watted nie zbiera i nie wysyła żadnych danych, nie ma reklam ani telemetrii. Z internetem łączy się tylko wtedy,
gdy klikniesz „Zainstaluj automatycznie” przy sterowniku PawnIO. Ustawienia i statystyki zostają na Twoim dysku
w `%AppData%\Watted`.

## Budowanie ze źródeł

Wystarczy Windows 10/11 i PowerShell – skrypt sam doinstaluje .NET 8 SDK i Inno Setup, jeśli ich brakuje:

```powershell
git clone https://github.com/KYOT8/Watted.git
cd Watted
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

Wynik trafia do folderu `dist\`: instalator `Watted-Setup-x.y.z.exe` i wersja przenośna `.zip`.
Sama aplikacja, bez instalatora: `build.bat`.

**Nowe wydanie:** zmień `<Version>` w `Watted.csproj`, a potem `git tag v1.9.3 && git push --tags` –
GitHub Actions zbuduje wszystko i opublikuje pliki w zakładce Releases.

### Struktura projektu

```
Core/        czujniki (LibreHardwareMonitor), bateria, urządzenia Bluetooth, plany zasilania,
             statystyki, powiadomienia, autostart, PawnIO, deinstalacja, teksty PL/EN
UI/          modele widoku, wykresy, widżet na pasku zadań, ikona przy zegarze, tryby mocy, motywy
installer/   skrypt Inno Setup
scripts/     build.ps1 – pełne budowanie (exe, zip, instalator, opcjonalny podpis)
.github/     GitHub Actions i szablon zgłoszeń
```

### Podpis cyfrowy

`scripts\build.ps1` podpisuje `Watted.exe`, instalator i deinstalator, jeśli podasz certyfikat
(`-SignThumbprint` albo `-SignPfx` + `-SignPassword`). W GitHub Actions służą do tego sekrety repozytorium;
przygotowany jest też krok dla darmowego podpisu [SignPath Foundation](https://signpath.org) dla projektów
open source. Szczegóły: [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Zgłaszanie błędów

Coś nie działa albo masz pomysł? Otwórz [zgłoszenie](https://github.com/KYOT8/Watted/issues/new/choose).
Przy błędach przydaje się plik `%AppData%\Watted\watted.log` oraz model procesora, karty graficznej i laptopa.

## Autor

**Maciej Adamczyk (KYOTO)** – pomysł, projekt i rozwój.

## Podziękowania

Watted korzysta z pracy innych projektów open source – przede wszystkim LibreHardwareMonitor i sterownika PawnIO.
Pełna lista komponentów i ich licencji: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Licencja

MIT © 2026 Maciej Adamczyk (KYOTO) – patrz [LICENSE](LICENSE).
