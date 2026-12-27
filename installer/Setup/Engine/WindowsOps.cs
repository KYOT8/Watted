using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Watted.Setup.Engine
{
    /// <summary>Prawdziwe operacje w Windows.</summary>
    public sealed class WindowsOps : ISystemOps
    {
        /// <summary>Ten sam klucz co w Inno Setup - aktualizacja nie robi drugiego wpisu w "Aplikacjach".</summary>
        public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6E1B8C2A-4F7D-4C1E-9A3B-57D2E0B9F1A4}_is1";
        public const string Publisher = "Maciej Adamczyk (KYOTO)";
        public const string Url = "https://github.com/KYOT8/Watted";

        public static RegistryKey Hklm64() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

        // ------------------------------------------------------------------ odczyt stanu

        public static ExistingInstall? FindExisting()
        {
            try
            {
                using (var hive = Hklm64())
                using (var key = hive.OpenSubKey(UninstallKey))
                {
                    if (key?.GetValue("InstallLocation") is string loc && loc.Trim().Length > 0)
                    {
                        var e = new ExistingInstall { Dir = loc.Trim().Trim('"').TrimEnd('\\'), Version = key.GetValue("DisplayVersion") as string };
                        // własny zapis albo wybór z Inno Setup (3.5.0 z Inno)
                        string? comps = key.GetValue("WattedComponents") as string ?? key.GetValue("Inno Setup: Selected Components") as string;
                        if (comps != null)
                            e.Components = new HashSet<string>(comps.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim().ToLowerInvariant()));
                        return e;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>Wpis w "Aplikacjach", tak jak w Watted (Core\SystemChecks.cs). Klucz usługi zostaje w Windows także po odinstalowaniu sterownika.</summary>
        public bool IsPawnIoInstalled()
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO"))
                        if (key?.GetValue("DisplayVersion") is string v && v.Length > 0) return true;
                }
                catch { }
            }
            return false;
        }

        public static bool IsAutostartEnabled()
        {
            try { return new WindowsOps().Run(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), "/query /tn Watted", 10_000) == 0; }
            catch { return false; }
        }

        public static bool DesktopShortcutExists() =>
            File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "Watted.lnk")) ||
            File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Watted.lnk"));

        /// <summary>Uruchomiony Watted z tego folderu (żeby uprzedzić, że zostanie zamknięty).</summary>
        public static bool IsRunning(string dir)
        {
            foreach (var p in Process.GetProcessesByName("Watted"))
            {
                try
                {
                    string? path = p.MainModule?.FileName;
                    if (path != null && Installer.SameDir(Path.GetDirectoryName(path) ?? "", dir)) return true;
                }
                catch { /* proces innego użytkownika albo zamknięty */ }
                finally { p.Dispose(); }
            }
            return false;
        }

        public long FreeSpace(string dir)
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace; }
            catch { return -1; }
        }

        // ------------------------------------------------------------------ zamykanie Watted

        public void CloseRunning(string exePath, SetupLog log)
        {
            if (!File.Exists(exePath)) return;
            // 1. Menedżer ponownego uruchamiania: Watted dostaje to samo co przy wylogowaniu i sam sprząta (pasek zadań itd.)
            try
            {
                if (RmStartSession(out uint session, 0, Guid.NewGuid().ToString()) == 0)
                {
                    try
                    {
                        if (RmRegisterResources(session, 1, new[] { exePath }, 0, null, 0, null) == 0)
                        {
                            uint needed = 0, count = 0, reasons = 0;
                            int r = RmGetList(session, out needed, ref count, null, ref reasons);
                            if (needed > 0)
                            {
                                log.Write($"Watted running ({needed}) - closing");
                                r = RmShutdown(session, 0, IntPtr.Zero);
                                log.Write("RmShutdown " + r);
                            }
                        }
                    }
                    finally { RmEndSession(session); }
                }
            }
            catch (Exception ex) { log.Write("Restart Manager: " + ex.Message); }

            // 2. co zostało (np. zawieszony proces) - zamknięcie siłą
            for (int i = 0; i < 20 && Running(exePath).Any(); i++) Thread.Sleep(250);
            foreach (var p in Running(exePath))
            {
                try { log.Write("Kill " + p.Id); p.Kill(); p.WaitForExit(5000); }
                catch (Exception ex) { log.Write("Kill: " + ex.Message); }
                finally { p.Dispose(); }
            }
        }

        private static IEnumerable<Process> Running(string exePath)
        {
            var list = new List<Process>();
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)))
            {
                try
                {
                    if (string.Equals(p.MainModule?.FileName, exePath, StringComparison.OrdinalIgnoreCase)) { list.Add(p); continue; }
                }
                catch { }
                p.Dispose();
            }
            return list;
        }

        // ------------------------------------------------------------------ procesy

        public int Run(string exe, string args, int timeoutMs)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Path.GetTempPath(),
            };
            using (var p = Process.Start(psi)!)
            {
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    return -1;
                }
                return p.ExitCode;
            }
        }

        // ------------------------------------------------------------------ wpis w "Aplikacjach"

        public void WriteUninstallEntry(string dir, string version, long sizeBytes, IEnumerable<string> components)
        {
            string exe = Path.Combine(dir, Installer.ExeName);
            using (var hive = Hklm64())
            {
                // klucz od nowa: bez starych wartości Inno Setup
                try { hive.DeleteSubKeyTree(UninstallKey, false); } catch { }
                using (var key = hive.CreateSubKey(UninstallKey)!)
                {
                    key.SetValue("DisplayName", "Watted");
                    key.SetValue("DisplayVersion", version);
                    key.SetValue("Publisher", Publisher);
                    key.SetValue("DisplayIcon", exe);
                    key.SetValue("InstallLocation", dir.TrimEnd('\\') + "\\");
                    key.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                    key.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
                    key.SetValue("URLInfoAbout", Url);
                    key.SetValue("HelpLink", Url + "/issues");
                    key.SetValue("URLUpdateInfo", Url + "/releases");
                    key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                    key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeBytes / 1024), RegistryValueKind.DWord);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    key.SetValue("WattedComponents", string.Join(",", components));
                    var v = TryParseVersion(version);
                    if (v != null)
                    {
                        key.SetValue("VersionMajor", v.Major, RegistryValueKind.DWord);
                        key.SetValue("VersionMinor", v.Minor, RegistryValueKind.DWord);
                    }
                }
            }
        }

        private static Version? TryParseVersion(string s)
        {
            Version? v;
            return Version.TryParse(s, out v) ? v : null;
        }

        // ------------------------------------------------------------------ skróty

        public void Shortcut(bool desktop, string? target)
        {
            var folders = desktop
                ? new[] { Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory }
                : new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs };
            // jeden skrót: wspólny dla wszystkich użytkowników; ewentualny osobisty duplikat znika
            string main = Path.Combine(Environment.GetFolderPath(folders[0]), "Watted.lnk");
            string personal = Path.Combine(Environment.GetFolderPath(folders[1]), "Watted.lnk");
            try { if (File.Exists(personal)) File.Delete(personal); } catch { }
            if (target == null)
            {
                try { if (File.Exists(main)) File.Delete(main); } catch { }
                return;
            }
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(target);
                link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
                link.SetIconLocation(target, 0);
                link.SetDescription("Watted");
                ((IPersistFile)link).Save(main, true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        // ------------------------------------------------------------------ Restart Manager

        [StructLayout(LayoutKind.Sequential)]
        private struct RM_UNIQUE_PROCESS
        {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint pSessionHandle);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames, uint nApplications,
            [In] RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
            [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);
        [DllImport("rstrtmgr.dll")]
        private static extern int RmShutdown(uint dwSessionHandle, uint lActionFlags, IntPtr fnStatus);
    }
}
