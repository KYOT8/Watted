using System.Security.Principal;
using Microsoft.Win32;

namespace Watted.Core
{
    public static class SystemChecks
    {
        public static bool IsAdministrator()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        /// <summary>
        /// LibreHardwareMonitor 0.9.5+ czyta MSR/SMU (moc i temperatura CPU) przez sterownik PawnIO,
        /// który instaluje się osobno. Bez niego GPU działa, ale CPU zwykle pokaże "brak danych".
        /// </summary>
        private static bool? _pawnIo;

        /// <summary>Wynik zapamiętany - bez czytania rejestru co sekundę.</summary>
        public static bool PawnIoInstalledCached => _pawnIo ??= IsPawnIoInstalled();

        public static void RefreshPawnIo() => _pawnIo = IsPawnIoInstalled();

        /// <summary>
        /// PawnIO jest zainstalowany, gdy ma swój wpis w "Aplikacjach" - tak samo sprawdza to biblioteka czujników.
        /// Klucz usługi się do tego nie nadaje: Windows zostawia go po odinstalowaniu sterownika.
        /// </summary>
        public static bool IsPawnIoInstalled()
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                    using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
                    if (key?.GetValue("DisplayVersion") is string { Length: > 0 }) return true;
                }
                catch { }
            }
            return false;
        }
    }
}
