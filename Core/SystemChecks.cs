using System;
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

        public static bool IsPawnIoInstalled()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
                return key != null;
            }
            catch { return false; }
        }
    }
}
