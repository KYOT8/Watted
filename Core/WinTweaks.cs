using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Watted.Core
{
    /// <summary>
    /// Ustawienia wyglądu i zachowania Windows (rejestr bieżącego użytkownika i API systemu).
    /// Przed pierwszą zmianą każdej wartości zapamiętuje oryginał w ustawieniach Watted,
    /// więc wszystko można cofnąć jednym przyciskiem (także przy odinstalowaniu).
    /// </summary>
    public static class WinTweaks
    {
        public const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        public const string DevSettings = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings";
        public const string ExplorerKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
        public const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        public const string Search = @"Software\Microsoft\Windows\CurrentVersion\Search";
        public const string Dwm = @"Software\Microsoft\Windows\DWM";
        public const string Desktop = @"Control Panel\Desktop";
        public const string ClassicMenuKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

        private const string NoValue = "-";
        private static readonly object Gate = new();

        /// <summary>Ustawienia, w których trzymana jest kopia oryginałów.</summary>
        public static AppSettings? Settings { get; set; }

        public static bool IsWindows11 => Environment.OSVersion.Version.Build >= 22000;

        /// <summary>Sekundy w zegarze: to samo ustawienie dla zegara Windows i zegara Watted.</summary>
        public static bool ClockSeconds => GetDword(Advanced, "ShowSecondsInSystemClock") == 1;

        // ================================================================== odczyt / zapis rejestru

        public static int? GetDword(string path, string name)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(path);
                return k?.GetValue(name) switch
                {
                    int i => i,
                    string s when int.TryParse(s, out var v) => v,
                    _ => null,
                };
            }
            catch { return null; }
        }

        public static string? GetString(string path, string name)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(path);
                return k?.GetValue(name)?.ToString();
            }
            catch { return null; }
        }

        /// <summary>Zapisuje liczbę (DWORD). Zwraca false, gdy Windows nie pozwolił (np. blokada UCPD).</summary>
        public static bool SetDword(string path, string name, int value)
        {
            try
            {
                Backup(path, name);
                using var k = Registry.CurrentUser.CreateSubKey(path, true);
                k.SetValue(name, value, RegistryValueKind.DWord);
                return GetDword(path, name) == value;
            }
            catch (Exception ex)
            {
                Log.Write($"Tweak {name}", ex);
                return false;
            }
        }

        public static bool SetString(string path, string name, string value)
        {
            try
            {
                Backup(path, name);
                using var k = Registry.CurrentUser.CreateSubKey(path, true);
                k.SetValue(name, value, RegistryValueKind.String);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"Tweak {name}", ex);
                return false;
            }
        }

        private static void Backup(string path, string name)
        {
            var s = Settings;
            if (s == null) return;
            string key = "HKCU\\" + path + "|" + name;
            lock (Gate)
            {
                if (s.TweakBackup.ContainsKey(key)) return;
                string stored = NoValue;
                // wartość zmieniona wcześniej przez styl Windows: oryginał jest w kopii stylu
                if (s.StyleWindowsBackup.TryGetValue(path + "|" + name, out var before) && !before.StartsWith("b:", StringComparison.Ordinal)) stored = before;
                else try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(path);
                    var v = k?.GetValue(name);
                    if (v != null)
                    {
                        stored = k!.GetValueKind(name) == RegistryValueKind.DWord ? "d:" + Convert.ToInt32(v) : "s:" + v;
                    }
                }
                catch { }
                s.TweakBackup[key] = stored;
                s.Save();
            }
        }

        private static void BackupSpecial(string key, string value)
        {
            var s = Settings;
            if (s == null) return;
            lock (Gate)
            {
                if (s.TweakBackup.ContainsKey(key)) return;
                s.TweakBackup[key] = value;
                s.Save();
            }
        }

        public static bool HasBackup => Settings?.TweakBackup.Count > 0;

        /// <summary>Przywraca wszystkie wartości sprzed zmian w Watted.</summary>
        public static void RestoreAll(AppSettings settings)
        {
            WindowsStyle.Restore(settings);
            settings.StyleWindows = false;
            var saved = settings.TweakBackup.ToList();
            foreach (var (key, value) in saved)
            {
                try
                {
                    if (key.StartsWith("HKCU\\", StringComparison.Ordinal))
                    {
                        int bar = key.LastIndexOf('|');
                        string path = key[5..bar], name = key[(bar + 1)..];
                        if (path == ClassicMenuKey)
                        {
                            if (value == NoValue) Registry.CurrentUser.DeleteSubKeyTree(ClassicMenuKey, false);
                            continue;
                        }
                        using var k = Registry.CurrentUser.CreateSubKey(path, true);
                        if (value == NoValue) k.DeleteValue(name, false);
                        else if (value.StartsWith("d:", StringComparison.Ordinal)) k.SetValue(name, int.Parse(value[2..]), RegistryValueKind.DWord);
                        else k.SetValue(name, value.Length >= 2 ? value[2..] : "", RegistryValueKind.String);
                    }
                    else if (key == "appbar|autohide") SetAutoHideRaw(value == "d:1");
                    else if (key == "spi|anim") SetSpi(SPI_SETCLIENTAREAANIMATION, value == "d:1");
                    else if (key == "desk|icons") SetDesktopIconsRaw(value == "d:1");
                    else if (key == "spi|wallpaper") SetWallpaperRaw(value.Length >= 2 ? value[2..] : "");
                }
                catch (Exception ex) { Log.Write("Restore " + key, ex); }
            }
            settings.TweakBackup.Clear();
            settings.Save();
            NotifyShell();
            NotifyColors();
        }

        // ================================================================== powiadomienia powłoki
        //
        // Rozgłoszenie WM_SETTINGCHANGE idzie do każdego okna w systemie po kolei i potrafi trwać sekundy.
        // Dlatego robimy to w tle, łącząc kilka szybkich zmian w jedno powiadomienie - przełączniki
        // w Watted reagują od razu.

        private const int NTray = 1, NColors = 2, NExplorer = 4;
        private static int _pending;
        private static bool _notifying;
        private static readonly object NotifyGate = new();

        /// <summary>Pasek zadań wczytuje nowe ustawienia (w tle).</summary>
        public static void NotifyShell() => Queue(NTray);

        /// <summary>Kolory i motyw (w tle).</summary>
        public static void NotifyColors() => Queue(NColors);

        /// <summary>Eksplorator plików (w tle).</summary>
        public static void NotifyExplorer() => Queue(NExplorer);

        private static void Queue(int what)
        {
            lock (NotifyGate)
            {
                _pending |= what;
                if (_notifying) return;
                _notifying = true;
            }
            System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(120);
                while (true)
                {
                    int p;
                    lock (NotifyGate)
                    {
                        p = _pending;
                        _pending = 0;
                        if (p == 0) { _notifying = false; return; }
                    }
                    try
                    {
                        if ((p & NTray) != 0)
                        {
                            // najpierw prosto do paska (szybko), potem do reszty
                            foreach (var bar in new[] { FindWindow("Shell_TrayWnd", null) })
                                if (bar != IntPtr.Zero) SendMessageTimeout(bar, 0x001A, IntPtr.Zero, "TraySettings", 0x0002, 1000, out _);
                            Broadcast("TraySettings");
                        }
                        if ((p & NColors) != 0) Broadcast("ImmersiveColorSet");
                        if ((p & NExplorer) != 0) Broadcast(null);
                    }
                    catch (Exception ex) { Log.Write("Notify shell", ex); }
                }
            });
        }

        private static void Broadcast(string? area)
        {
            try
            {
                SendMessageTimeout(new IntPtr(0xFFFF), 0x001A /*WM_SETTINGCHANGE*/, IntPtr.Zero, area,
                    0x0002 /*SMTO_ABORTIFHUNG*/, 150, out _);
            }
            catch { }
        }

        /// <summary>
        /// Uruchamia ponownie Eksploratora (pasek zadań, pulpit). Windows sam włącza go z powrotem;
        /// gdyby to nie nastąpiło w kilka sekund, Watted uruchamia go ręcznie.
        /// </summary>
        public static void RestartExplorer()
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                try { if (p.SessionId == session) p.Kill(); }
                catch (Exception ex) { Log.Write("Explorer kill", ex); }
                finally { p.Dispose(); }
            }
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(200);
                if (FindWindow("Shell_TrayWnd", null) != IntPtr.Zero) return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                {
                    UseShellExecute = true,
                });
            }
            catch (Exception ex) { Log.Write("Explorer start", ex); }
        }

        // ================================================================== automatyczne ukrywanie paska

        public static bool GetAutoHide()
        {
            var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
            return ((long)SHAppBarMessage(4 /*ABM_GETSTATE*/, ref d) & 1) != 0;
        }

        public static void SetAutoHide(bool on)
        {
            BackupSpecial("appbar|autohide", GetAutoHide() ? "d:1" : "d:0");
            SetAutoHideRaw(on);
        }

        private static void SetAutoHideRaw(bool on)
        {
            var d = new APPBARDATA
            {
                cbSize = Marshal.SizeOf<APPBARDATA>(),
                hWnd = FindWindow("Shell_TrayWnd", null),
                lParam = on ? (IntPtr)1 : (IntPtr)2, // ABS_AUTOHIDE / ABS_ALWAYSONTOP
            };
            SHAppBarMessage(10 /*ABM_SETSTATE*/, ref d);
        }

        // ================================================================== animacje

        private const uint SPI_GETCLIENTAREAANIMATION = 0x1042, SPI_SETCLIENTAREAANIMATION = 0x1043;

        public static bool GetAnimations()
        {
            bool on = true;
            try { SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, ref on, 0); } catch { }
            return on;
        }

        public static void SetAnimations(bool on)
        {
            BackupSpecial("spi|anim", GetAnimations() ? "d:1" : "d:0");
            SetSpi(SPI_SETCLIENTAREAANIMATION, on);
        }

        private static void SetSpi(uint action, bool on)
        {
            try { SystemParametersInfo(action, 0, (IntPtr)(on ? 1 : 0), 0x01 | 0x02); } catch { }
        }

        // ================================================================== ikony pulpitu

        private static IntPtr DesktopView()
        {
            IntPtr view = IntPtr.Zero;
            var progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero) view = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (view == IntPtr.Zero)
            {
                // po zmianie tapety widok bywa w jednym z okien WorkerW
                IntPtr w = IntPtr.Zero;
                while ((w = FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
                {
                    view = FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (view != IntPtr.Zero) break;
                }
            }
            return view;
        }

        public static bool GetDesktopIcons()
        {
            var view = DesktopView();
            if (view == IntPtr.Zero) return GetDword(Advanced, "HideIcons") != 1;
            var list = FindWindowEx(view, IntPtr.Zero, "SysListView32", null);
            return list == IntPtr.Zero || IsWindowVisible(list);
        }

        public static void SetDesktopIcons(bool visible)
        {
            BackupSpecial("desk|icons", GetDesktopIcons() ? "d:1" : "d:0");
            SetDesktopIconsRaw(visible);
        }

        private static void SetDesktopIconsRaw(bool visible)
        {
            if (GetDesktopIcons() == visible) return;
            var view = DesktopView();
            if (view != IntPtr.Zero) SendMessage(view, 0x0111 /*WM_COMMAND*/, (IntPtr)0x7402, IntPtr.Zero);
        }

        // ================================================================== tapeta

        public static string GetWallpaper()
        {
            var sb = new StringBuilder(520);
            try { SystemParametersInfo(0x0073 /*SPI_GETDESKWALLPAPER*/, (uint)sb.Capacity, sb, 0); } catch { }
            return sb.ToString();
        }

        /// <summary>Styl: "fill", "fit", "stretch", "center", "tile", "span".</summary>
        public static bool SetWallpaper(string path, string style)
        {
            if (!File.Exists(path)) return false;
            BackupSpecial("spi|wallpaper", "s:" + GetWallpaper());
            var (ws, tile) = style switch
            {
                "fit" => ("6", "0"),
                "stretch" => ("2", "0"),
                "center" => ("0", "0"),
                "tile" => ("0", "1"),
                "span" => ("22", "0"),
                _ => ("10", "0"),
            };
            SetString(Desktop, "WallpaperStyle", ws);
            SetString(Desktop, "TileWallpaper", tile);
            return SetWallpaperRaw(path);
        }

        /// <summary>Tapeta sprzed pierwszej zmiany w Watted; pusty tekst, gdy żadnej nie było albo pliku już nie ma.</summary>
        public static string OriginalWallpaper
        {
            get
            {
                string? v = null;
                Settings?.TweakBackup.TryGetValue("spi|wallpaper", out v);
                return v is { Length: > 2 } && File.Exists(v[2..]) ? v[2..] : "";
            }
        }

        /// <summary>Pulpit bez tapety, w samym kolorze.</summary>
        public static void ClearWallpaper() => SetWallpaperRaw("");

        public static string GetWallpaperStyle()
        {
            string ws = GetString(Desktop, "WallpaperStyle") ?? "10";
            string tile = GetString(Desktop, "TileWallpaper") ?? "0";
            if (tile == "1") return "tile";
            return ws switch { "6" => "fit", "2" => "stretch", "0" => "center", "22" => "span", _ => "fill" };
        }

        private static bool SetWallpaperRaw(string path)
        {
            try { return SystemParametersInfo(0x0014 /*SPI_SETDESKWALLPAPER*/, 0, path, 0x01 | 0x02); }
            catch { return false; }
        }

        // ================================================================== klasyczne menu kontekstowe (Windows 11)

        public static bool GetClassicMenu()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(ClassicMenuKey + @"\InprocServer32");
                return k != null;
            }
            catch { return false; }
        }

        public static bool SetClassicMenu(bool on)
        {
            try
            {
                if (Settings != null)
                {
                    lock (Gate)
                    {
                        string key = "HKCU\\" + ClassicMenuKey + "|(key)";
                        if (!Settings.TweakBackup.ContainsKey(key))
                        {
                            Settings.TweakBackup[key] = GetClassicMenu() ? "s:1" : NoValue;
                            Settings.Save();
                        }
                    }
                }
                if (on)
                {
                    using var k = Registry.CurrentUser.CreateSubKey(ClassicMenuKey + @"\InprocServer32", true);
                    k.SetValue("", "", RegistryValueKind.String);
                }
                else Registry.CurrentUser.DeleteSubKeyTree(ClassicMenuKey, false);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("Classic menu", ex);
                return false;
            }
        }

        // ================================================================== Win32

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
        [DllImport("shell32.dll")] private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? name);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, string? l, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIni);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfo(uint action, uint param, StringBuilder value, uint winIni);
    }
}
