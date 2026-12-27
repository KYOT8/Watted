using System;
using System.Management;
using System.Runtime.InteropServices;

namespace Watted.Core
{
    /// <summary>Szybkie akcje: wyłączenie ekranu, blokada, uśpienie, hibernacja.</summary>
    public static class QuickActions
    {
        private const uint WmSysCommand = 0x0112;
        private const int ScMonitorPower = 0xF170;

        /// <summary>Wyłącza monitor (wraca po ruchu myszy albo naciśnięciu klawisza).</summary>
        public static void ScreenOff(IntPtr hwnd)
        {
            try { PostMessage(hwnd, WmSysCommand, (IntPtr)ScMonitorPower, (IntPtr)2); }
            catch (Exception ex) { Log.Write("Screen off", ex); }
        }

        public static bool Lock()
        {
            try { return LockWorkStation(); }
            catch (Exception ex) { Log.Write("Lock", ex); return false; }
        }

        public static bool CanSleep
        {
            get { try { return IsPwrSuspendAllowed(); } catch { return false; } }
        }

        public static bool CanHibernate
        {
            get { try { return IsPwrHibernateAllowed(); } catch { return false; } }
        }

        public static bool Sleep() => Suspend(false);
        public static bool Hibernate() => Suspend(true);

        private static bool Suspend(bool hibernate)
        {
            try
            {
                EnableShutdownPrivilege();
                bool ok = SetSuspendState(hibernate, false, false);
                if (!ok) Log.Write($"SetSuspendState({hibernate}) error {Marshal.GetLastWin32Error()}");
                return ok;
            }
            catch (Exception ex)
            {
                Log.Write("Suspend", ex);
                return false;
            }
        }

        /// <summary>Uśpienie wymaga włączonego uprawnienia SeShutdownPrivilege w tokenie procesu.</summary>
        private static void EnableShutdownPrivilege()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token)) return;
            try
            {
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) return;
                var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = SePrivilegeEnabled };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally { CloseHandle(token); }
        }

        private const uint TokenAdjustPrivileges = 0x20, TokenQuery = 0x8, SePrivilegeEnabled = 2;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Luid { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }

        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();
        [DllImport("powrprof.dll", SetLastError = true)] private static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventsDisabled);
        [DllImport("powrprof.dll")] private static extern bool IsPwrHibernateAllowed();
        [DllImport("powrprof.dll")] private static extern bool IsPwrSuspendAllowed();
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValue(string? system, string name, out Luid luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState, uint length, IntPtr previous, IntPtr returnLength);
    }

    /// <summary>
    /// Jasność wbudowanego ekranu laptopa (WMI, jak suwak w Windows). Zewnętrzne monitory zwykle tego nie obsługują
    /// - wtedy <see cref="Get"/> zwraca null i suwak się nie pokazuje. Wywoływać w tle (WMI potrafi chwilę myśleć).
    /// </summary>
    public static class ScreenBrightness
    {
        private static readonly ManagementScope Scope = new(@"\\.\root\WMI");

        public static int? Get()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, new SelectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"));
                using var results = searcher.Get();
                foreach (ManagementBaseObject o in results)
                {
                    using (o)
                    {
                        if (o["CurrentBrightness"] is { } v) return Convert.ToInt32(v);
                    }
                }
            }
            catch { /* brak obsługi (komputer stacjonarny, zewnętrzny monitor) */ }
            return null;
        }

        public static bool Set(int percent)
        {
            SystemControls.OwnBrightnessAt = Environment.TickCount64;
            try
            {
                using var searcher = new ManagementObjectSearcher(Scope, new SelectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));
                using var results = searcher.Get();
                bool any = false;
                foreach (ManagementBaseObject o in results)
                {
                    using (o)
                    {
                        if (o is ManagementObject mo)
                        {
                            mo.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Clamp(percent, 0, 100) });
                            any = true;
                        }
                    }
                }
                return any;
            }
            catch (Exception ex)
            {
                Log.Write("Brightness set", ex);
                return false;
            }
        }
    }
}
