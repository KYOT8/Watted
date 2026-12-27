# Prywatność

[Strona projektu](../README.pl.md) · [English](privacy.md)

Watted nie zbiera i nie wysyła żadnych danych, nie ma też telemetrii. Z internetem łączy się tylko po to,
żeby zapytać GitHuba o najnowsze wydanie (co kilka godzin, można to wyłączyć w *Ustawienia → Aktualizacje Watted*;
nic o Twoim komputerze nie jest wysyłane), gdy klikniesz „Zainstaluj automatycznie” przy sterowniku PawnIO, „Pobierz moduł”
albo „Zainstaluj” przy aktualizacji (pliki z wydania na GitHubie, sprawdzane sumą SHA-256), oraz gdy sam uruchomisz ping, pomiar DNS albo test szybkości internetu w Narzędziach (test korzysta z serwerów speed.cloudflare.com).
Widżet pogody pyta [Open-Meteo](https://open-meteo.com) o prognozę dopiero wtedy, gdy wpiszesz miasto albo klikniesz „Wykryj”, a położenie jest zaokrąglane do około 10 km.
Opcjonalny ping na pasku zadań wysyła jeden pakiet co pięć sekund pod wybrany adres. Podłączone kalendarze są czytane prosto z ich serwera; ich adresy leżą na dysku zaszyfrowane kontem Windows, a wydarzenia nie są zapisywane.
Aktualizacje programów korzystają z winget wbudowanego w Windows.
Ustawienia i statystyki zostają na Twoim dysku w `%AppData%\Watted`.
