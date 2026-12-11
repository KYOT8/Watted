# Code signing policy / Polityka podpisu cyfrowego

## English

Official Windows releases of Watted (`Watted-Setup-x.y.z.exe`, `Watted-x.y.z-portable.zip`) are built
automatically by GitHub Actions (`.github/workflows/build.yml`) from tagged commits of this public
repository. Nothing is built or signed on a developer's personal machine for public releases.

- **Signing:** Free code signing provided by [SignPath.io](https://signpath.io), certificate by
  [SignPath Foundation](https://signpath.org) *(once the project is accepted into the program)*.
  Until then, releases may be signed with the maintainer's own certificate or remain unsigned.
- **What is signed:** `Watted.exe`, the installer and the uninstaller. Third-party components are not
  re-signed: `PawnIO_setup.exe` is shipped unmodified with its original signature by namazso.
- **Roles:**
  - Author and maintainer: Maciej Adamczyk (KYOTO) (sole committer)
  - Reviewers: the author reviews every change (including any pull requests) before merging
  - Approvers: the author approves each release signing request
- **Privacy:** Watted does not collect or send any data. It makes a network connection only when the
  user clicks "Install automatically" for the PawnIO driver (download from github.com/namazso).
  Optional power history is stored locally in `%AppData%\Watted\history` and never leaves the computer.

## Polski

Oficjalne wydania Watted dla Windows są budowane automatycznie przez GitHub Actions z oznaczonych
tagiem commitów tego publicznego repozytorium.

- **Podpis:** darmowy podpis od [SignPath.io](https://signpath.io), certyfikat
  [SignPath Foundation](https://signpath.org) *(po przyjęciu projektu do programu)*. Do tego czasu
  wydania mogą być podpisane własnym certyfikatem autora albo niepodpisane.
- **Co jest podpisywane:** `Watted.exe`, instalator i deinstalator. `PawnIO_setup.exe` jest dołączany
  bez zmian, z oryginalnym podpisem autora (namazso).
- **Prywatność:** Watted nie zbiera ani nie wysyła żadnych danych. Łączy się z internetem tylko wtedy,
  gdy użytkownik kliknie „Zainstaluj automatycznie” przy sterowniku PawnIO. Opcjonalna historia poboru
  jest zapisywana lokalnie w `%AppData%\Watted\history` i nigdy nie opuszcza komputera.
