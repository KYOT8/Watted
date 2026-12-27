using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Watted.UI;

namespace Watted.Core
{
    /// <summary>
    /// Własna deinstalacja (Watted.exe --uninstall). Zastępuje deinstalator Inno Setup, który
    /// kopiuje się do %TEMP% jako niepodpisany plik .tmp - Inteligentna kontrola aplikacji
    /// w Windows 11 potrafi go zablokować. Wpis w "Aplikacjach" wskazuje na tę funkcję.
    /// </summary>
    public static class Uninstaller
    {
        private const string UninstallKey =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6E1B8C2A-4F7D-4C1E-9A3B-57D2E0B9F1A4}_is1";

        /// <summary>Wynik usuwania sterownika: usunięty, zniknie po ponownym uruchomieniu komputera albo został.</summary>
        internal enum DriverState { Ok, Restart, Failed }

        internal sealed record Choice(bool Data, bool Plans, bool Driver, bool Tweaks);

        public static int Run(bool quiet, bool removeDriver = false)
        {
            var settings = AppSettings.Load();
            var planIds = ExistingCreatedPlans(settings);
            bool driverPresent = SystemChecks.IsPawnIoInstalled();
            string dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

            if (quiet)
            {
                // cichy tryb: bez pytań
                Remove(new Choice(true, true, removeDriver && driverPresent, true), settings, planIds, _ => { });
                ScheduleDelete(dir);
                return 0;
            }

            // okno w wyglądzie Watted (motyw i akcent z ustawień), usuwanie w tle z paskiem, na końcu opcjonalna opinia
            try
            {
                ThemeManager.SetLook(settings.Corners, settings.Density, false);
                ThemeManager.Apply(settings.Style, settings.StyleAuto, settings.Accent);
            }
            catch (Exception ex) { Log.Write("Uninstall theme", ex); }
            Anim.Enabled = settings.UiAnimations;
            var win = new UninstallWindow(planIds.Count, driverPresent, settings.TweakBackup.Count > 0 || PrivacyBackup.Exists,
                (choice, step) => Remove(choice, settings, planIds, step));
            win.ShowDialog();
            if (!win.Removed) return 1;

            // pliki programu - po zamknięciu tego procesu (Watted.exe i biblioteki są teraz w użyciu).
            // Usuwamy tylko pliki Watted; cały folder tylko wtedy, gdy nazywa się "Watted".
            ScheduleDelete(dir);
            return 0;
        }

        /// <summary>Właściwe usuwanie (w tle). Zwraca, co stało się ze sterownikiem.</summary>
        private static DriverState Remove(Choice choice, AppSettings settings, List<Guid> planIds, Action<string> step)
        {
            // 0. limit mocy procesora nie może zostać w planie zasilania po usunięciu programu
            step("UnStepClose");
            RestoreCpuLimit(settings);

            // 1. inne uruchomione kopie Watted (np. w zasobniku)
            int self = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("Watted").Concat(Process.GetProcessesByName("Watted.Shelf")))
            {
                try { if (p.Id != self) { p.Kill(); p.WaitForExit(3000); } }
                catch { }
                finally { p.Dispose(); }
            }

            // 1b. kształt paska zadań wraca do normy zawsze; ustawienia Windows - na życzenie.
            //     Potem restart Eksploratora, żeby pasek, menu Start i Eksplorator wczytały wszystko od nowa
            //     (bez resztek po Watted, np. ikony na przycisku Start czy wyspy).
            step("UnStepWindows");
            try { TaskbarRegion.RestoreDefault(); } catch { }
            if (choice.Tweaks && settings.TweakBackup.Count > 0)
            {
                try { WinTweaks.RestoreAll(settings); } catch (Exception ex) { Log.Write("Uninstall tweaks", ex); }
            }
            // ustawienia prywatności zmienione w Narzędziach
            if (choice.Tweaks && PrivacyBackup.Exists)
            {
                try { PrivacyBackup.RestoreAll(); } catch (Exception ex) { Log.Write("Uninstall privacy", ex); }
            }
            try { WinTweaks.RestartExplorer(); } catch (Exception ex) { Log.Write("Uninstall explorer restart", ex); }
            // dopiero teraz: biblioteki używał też Eksplorator
            try { StartMenuHost.RestoreDefault(); } catch (Exception ex) { Log.Write("Uninstall start menu", ex); }

            // 2. autostart, skróty, wpis w "Aplikacjach"
            step("UnStepShortcuts");
            try { Autostart.Disable(); } catch { }
            foreach (var f in new[]
            {
                Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs,
            })
            {
                try
                {
                    var lnk = Path.Combine(Environment.GetFolderPath(f), "Watted.lnk");
                    if (File.Exists(lnk)) File.Delete(lnk);
                }
                catch { }
            }
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using var root = RegistryKey.OpenBaseKey(hive, view);
                        root.DeleteSubKeyTree(UninstallKey, false);
                    }
                    catch { }
                }

            // 3. plany zasilania dodane w Watted (na życzenie)
            if (choice.Plans)
            {
                step("UnStepPlans");
                RemoveCreatedPlans(planIds);
            }

            // 4. sterownik PawnIO (na życzenie) - inne programy też mogą go używać, więc domyślnie zostaje
            var driver = DriverState.Ok;
            if (choice.Driver)
            {
                step("UnStepDriver");
                driver = RemovePawnIo();
            }

            // 5. ustawienia, historia i dziennik (na życzenie) - na końcu, potem już nic nie zapisujemy do dziennika
            if (choice.Data)
            {
                step("UnStepData");
                try { if (Directory.Exists(Log.Folder)) Directory.Delete(Log.Folder, true); } catch { }
            }
            return driver;
        }

        // ------------------------------------------------------------------ elementy usuwane na życzenie

        /// <summary>Plany zapisane jako dodane przez Watted, które nadal istnieją w Windows.</summary>
        private static List<Guid> ExistingCreatedPlans(AppSettings s)
        {
            var result = new List<Guid>();
            try
            {
                var existing = PowerPlans.List().Select(p => p.Id).ToHashSet();
                foreach (var g in s.CreatedPlans)
                    if (Guid.TryParse(g, out var id) && !PowerPlans.BuiltIn.Contains(id) && existing.Contains(id))
                        result.Add(id);
            }
            catch (Exception ex) { Log.Write("Uninstall plans", ex); }
            return result;
        }

        private static void RemoveCreatedPlans(List<Guid> ids)
        {
            try
            {
                if (PowerPlans.Active() is { } active && ids.Contains(active)) PowerPlans.SetActive(PowerPlans.Balanced);
                foreach (var id in ids) PowerPlans.Delete(id);
            }
            catch (Exception ex) { Log.Write("Uninstall plans delete", ex); }
        }

        /// <summary>Jeśli limit mocy procesora był aktywny, przywraca poprzednie maks. obciążenie procesora w planie.</summary>
        private static void RestoreCpuLimit(AppSettings s)
        {
            try
            {
                if (s.PowerLimitBaseAc > 0 && PowerPlans.Active() is { } plan)
                {
                    PowerPlans.Write(plan, PowerPlans.SubProcessor, PowerPlans.ProcMax, true, (uint)s.PowerLimitBaseAc);
                    PowerPlans.Write(plan, PowerPlans.SubProcessor, PowerPlans.ProcMax, false, (uint)Math.Max(5, s.PowerLimitBaseDc));
                }
            }
            catch (Exception ex) { Log.Write("Uninstall CPU limit restore", ex); }
        }

        /// <summary>Usuwa sterownik PawnIO jego własnym, oficjalnym odinstalowaniem (-uninstall -silent).</summary>
        private static DriverState RemovePawnIo()
        {
            try
            {
                string? exe = null;
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                    if (key?.GetValue("UninstallString") is string us && !string.IsNullOrWhiteSpace(us))
                    {
                        us = us.Trim();
                        const string suffix = " -uninstall";
                        if (us.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) us = us[..^suffix.Length].Trim();
                        exe = us.Trim('"');
                        break;
                    }
                }

                // zapasowo: kopia instalatora obok Watted.exe (wersja przenośna)
                if (exe == null || !File.Exists(exe))
                {
                    var local = Path.Combine(AppContext.BaseDirectory, "PawnIO_setup.exe");
                    exe = File.Exists(local) ? local : null;
                }
                if (exe == null) { Log.Write("PawnIO uninstall: brak programu odinstalowującego"); return DriverState.Failed; }

                var psi = new ProcessStartInfo(exe, "-uninstall -silent") { UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi);
                if (p == null || !p.WaitForExit(120000)) return DriverState.Failed;
                Log.Write($"PawnIO uninstall exit code: {p.ExitCode}");
                if (SystemChecks.IsPawnIoInstalled()) return DriverState.Failed;
                return p.ExitCode == PawnIoInstaller.RestartNeeded ? DriverState.Restart : DriverState.Ok;
            }
            catch (Exception ex)
            {
                Log.Write("PawnIO uninstall", ex);
                return DriverState.Failed;
            }
        }

        private static void ScheduleDelete(string dir)
        {
            if (string.IsNullOrEmpty(dir) || dir.Length <= 3 || !File.Exists(Path.Combine(dir, "Watted.exe"))) return;

            // ta sama lista co w instalatorze (installer\Setup\Engine\Installer.cs, OwnFiles)
            var patterns = new[] { "Watted.exe", "Watted.Shelf.exe", "Watted.pdb", "*_cor3.dll", "*MonoPosixHelper.dll", "LICENSE.txt", "THIRD-PARTY-NOTICES.md",
                                   "unins*.exe", "unins*.dat", "unins*.msg" };
            var files = new List<string>();
            foreach (var pat in patterns)
            {
                try { files.AddRange(Directory.GetFiles(dir, pat, SearchOption.TopDirectoryOnly)); } catch { }
            }

            string q(string s) => "\"" + s + "\"";
            var cmd = "timeout /t 3 /nobreak >nul & " +
                      string.Join(" & ", files.Distinct().Select(f => "del /f /q " + q(f)));
            // moduły (Testy, Narzędzia) i resztki przerwanej instalacji - foldery należą tylko do Watted
            foreach (var sub in new[] { "modules", ".watted-setup" })
            {
                string path = Path.Combine(dir, sub);
                if (Directory.Exists(path)) cmd += " & rmdir /s /q " + q(path);
            }
            cmd += string.Equals(Path.GetFileName(dir), "Watted", StringComparison.OrdinalIgnoreCase)
                ? " & rmdir /s /q " + q(dir)
                : " & rmdir " + q(dir);

            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmd)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath(),
                });
            }
            catch { }
        }
    }
}
