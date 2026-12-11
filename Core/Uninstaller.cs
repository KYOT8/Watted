using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;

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

        public static int Run(bool quiet)
        {
            if (!quiet && MessageBox.Show(Loc.T("UnAsk"), "Watted", MessageBoxButton.YesNo, MessageBoxImage.Question)
                != MessageBoxResult.Yes)
                return 1;

            string dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);

            // 1. inne uruchomione kopie Watted (np. w zasobniku)
            int self = Environment.ProcessId;
            foreach (var p in Process.GetProcessesByName("Watted"))
            {
                try { if (p.Id != self) { p.Kill(); p.WaitForExit(3000); } }
                catch { }
                finally { p.Dispose(); }
            }

            // 2. autostart, skróty, wpis w "Aplikacjach"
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

            // 3. ustawienia i historia
            try { if (Directory.Exists(Log.Folder)) Directory.Delete(Log.Folder, true); } catch { }

            if (!quiet) MessageBox.Show(Loc.T("UnDone"), "Watted", MessageBoxButton.OK, MessageBoxImage.Information);

            // 4. pliki programu - po zamknięciu tego procesu (Watted.exe i biblioteki są teraz w użyciu).
            //    Usuwamy tylko pliki Watted; cały folder tylko wtedy, gdy nazywa się "Watted".
            ScheduleDelete(dir);
            return 0;
        }

        private static void ScheduleDelete(string dir)
        {
            if (string.IsNullOrEmpty(dir) || dir.Length <= 3 || !File.Exists(Path.Combine(dir, "Watted.exe"))) return;

            var patterns = new[] { "Watted.exe", "Watted.pdb", "unins*.exe", "unins*.dat", "unins*.msg", "*_cor3.dll", "LICENSE.txt", "THIRD-PARTY-NOTICES.md" };
            var files = new List<string>();
            foreach (var pat in patterns)
            {
                try { files.AddRange(Directory.GetFiles(dir, pat, SearchOption.TopDirectoryOnly)); } catch { }
            }

            string q(string s) => "\"" + s + "\"";
            var cmd = "timeout /t 3 /nobreak >nul & " +
                      string.Join(" & ", files.Distinct().Select(f => "del /f /q " + q(f)));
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
