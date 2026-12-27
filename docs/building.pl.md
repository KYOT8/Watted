# Budowanie Watted

[Strona projektu](../README.pl.md) · [English](building.md)

Wystarczy Windows 10/11 i PowerShell – skrypt sam doinstaluje .NET 8 SDK, jeśli go brakuje:

```powershell
git clone https://github.com/KYOT8/Watted.git
cd Watted
powershell -ExecutionPolicy Bypass -File scripts\build.ps1
```

Wynik trafia do folderu `dist\`: instalator `Watted-Setup-x.y.z.exe`, wersja przenośna `.zip` oraz moduły
(`Watted.Module.*.dll` + `modules.json`) – te trzeba dodać do wydania na GitHubie, żeby działało pobieranie modułów z programu.
Sama aplikacja, bez instalatora: `build.bat`.

**Nowe wydanie:** zmień `<Version>` w czterech plikach `.csproj`, a potem `git tag vX.Y.Z && git push --tags` –
GitHub Actions zbuduje wszystko i opublikuje pliki w zakładce Releases.

Części w C++ są już zbudowane w `Assets`, więc skrypt nie potrzebuje kompilatora C++. Aby zbudować je od nowa, uruchom `build.sh` w ich folderach (potrzebny jest tylko Zig: `pip install ziglang==0.17.1`).

## Struktura projektu

```
Core/        czujniki (LibreHardwareMonitor + zapasowy odczyt z Windows), bateria, urządzenia Bluetooth,
             plany zasilania, specyfikacja komputera, kształt paska zadań, ustawienia Windows, statystyki,
             powiadomienia, autostart, PawnIO, szybkie akcje, aktualizacje, deinstalacja, teksty PL/EN
Core/Modules/ system modułów: wczytywanie, pobieranie z wydania (SHA-256), usuwanie
UI/          modele widoku, wykresy, widżet na pasku zadań, nakładka na ekranie, ikona przy zegarze,
             tryby mocy, personalizacja, specyfikacja, motywy i wygląd aplikacji
modules/Tests/ moduł Testy: stabilność, procesor, RAM, grafika DirectX 11 (osobny proces), dysk, monitor,
             klawiatura i mysz, dźwięk, bateria, raport sprzętu
modules/Tools/ moduł Narzędzia: autostart, menu pod prawym przyciskiem, prywatność, sprzątanie, miejsce na dysku,
             duplikaty, aplikacje, aktualizacje programów, internet, DNS, połączenie
native/start/ biblioteka, która układa menu Start i pasek zadań (C++); zbudowana w Assets/Watted.Start.dll
native/shelf/ półka i widżety z plikami (C++); zbudowane w Assets/Watted.Shelf.exe
installer/Setup/ instalator: ekrany z animacjami, wybór części z zależnościami, instalacja z wycofaniem
scripts/     build.ps1 – pełne budowanie (exe, zip, instalator, opcjonalny podpis); pack/ – pakowanie plików do instalatora
.github/     GitHub Actions i szablon zgłoszeń
```

## Podpis cyfrowy

`scripts\build.ps1` podpisuje `Watted.exe`, instalator i deinstalator, jeśli podasz certyfikat
(`-SignThumbprint` albo `-SignPfx` + `-SignPassword`). W GitHub Actions służą do tego sekrety repozytorium;
przygotowany jest też krok dla darmowego podpisu [SignPath Foundation](https://signpath.org) dla projektów
open source. Szczegóły: [CODE_SIGNING_POLICY.md](../CODE_SIGNING_POLICY.md).
