using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Watted.Core
{
    /// <summary>
    /// Kopia wartości rejestru zmienionych w Narzędziach → Prywatność (%AppData%\Watted\privacy-backup.json).
    /// Moduł Narzędzia ją zapisuje; tu jest tylko przywracanie przy odinstalowaniu (działa także bez modułu).
    /// </summary>
    public static class PrivacyBackup
    {
        private static string FilePath => Path.Combine(Log.Folder, "privacy-backup.json");

        public static bool Exists
        {
            get
            {
                try { return File.Exists(FilePath) && new FileInfo(FilePath).Length > 2; }
                catch { return false; }
            }
        }

        /// <summary>Przywraca wszystkie zapisane wartości ("-" = wartości nie było) i usuwa kopię.</summary>
        public static void RestoreAll()
        {
            Dictionary<string, string>? saved;
            try { saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)); }
            catch (Exception ex)
            {
                Log.Write("Privacy restore read", ex);
                return;
            }
            if (saved == null) return;
            foreach (var (key, value) in saved)
            {
                try
                {
                    bool machine = key.StartsWith("HKLM\\", StringComparison.Ordinal);
                    if (!machine && !key.StartsWith("HKCU\\", StringComparison.Ordinal)) continue;
                    int bar = key.LastIndexOf('|');
                    if (bar < 6) continue;
                    string path = key[5..bar], name = key[(bar + 1)..];
                    using var hive = RegistryKey.OpenBaseKey(machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, RegistryView.Registry64);
                    if (value == "-")
                    {
                        using var k = hive.OpenSubKey(path, true);
                        k?.DeleteValue(name, false);
                    }
                    else if (value.StartsWith("d:", StringComparison.Ordinal) && int.TryParse(value[2..], out int v))
                    {
                        using var k = hive.CreateSubKey(path, true);
                        k.SetValue(name, v, RegistryValueKind.DWord);
                    }
                }
                catch (Exception ex) { Log.Write("Privacy restore " + key, ex); }
            }
            try { File.Delete(FilePath); } catch { }
        }
    }
}
