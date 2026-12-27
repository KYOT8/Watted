using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;

namespace Watted.Core
{
    /// <summary>
    /// Stan systemu dla zasobnika Watted (głośność, sieć) oraz otwieranie szybkich ustawień i centrum powiadomień Windows.
    /// Wszystko przez API Windows (Core Audio, NetworkInterface, SendInput) - bez dodatkowych bibliotek.
    /// </summary>
    public static class SystemControls
    {
        // ================================================================== głośność (Core Audio)

        private static readonly DefaultDevice<IAudioEndpointVolume> Speaker = new(() =>
            Output() is { } dev && dev.GetId(out string id) == 0 ? (id, () => Activate<IAudioEndpointVolume>(dev)) : null);

        /// <summary>Wyjście dźwięku, którego Windows używa teraz.</summary>
        private static AudioDevices.IMMDevice? Output()
        {
            var com = new AudioDevices.MMDeviceEnumeratorCom();
            try { return ((AudioDevices.IMMDeviceEnumerator)com).GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out var dev) == 0 ? dev : null; }
            finally { AudioDevices.Release(com); }
        }

        private static T? Activate<T>(AudioDevices.IMMDevice device) where T : class
        {
            var iid = typeof(T).GUID;
            return device.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out var obj) == 0 ? obj as T : null;
        }

        /// <summary>Watted właśnie zmienił domyślne wyjście dźwięku - następna zmiana głośności idzie już na nowe.</summary>
        public static void ResetEndpoint() => Speaker.Drop();

        /// <summary>Głośność 0-100 i wyciszenie domyślnego głośnika, albo null (brak urządzenia).</summary>
        public static (int Level, bool Muted)? Volume()
        {
            float level = 0;
            bool muted = false;
            bool ok = Speaker.Use(v => v.GetMasterVolumeLevelScalar(out level) is var hr && hr < 0 ? hr : v.GetMute(out muted));
            return ok ? ((int)Math.Round(level * 100), muted) : null;
        }

        /// <summary>
        /// Chwilowa siła dźwięku na wyjściu (miernik Core Audio, bez nagrywania). Do animacji paska, gdy coś gra;
        /// tworzony przy pokazaniu paska i zwalniany razem z nim.
        /// </summary>
        public sealed class PeakMeter : IDisposable
        {
            private IAudioMeterInformation? _meter;

            public PeakMeter()
            {
                try { if (Output() is { } dev) _meter = Activate<IAudioMeterInformation>(dev); }
                catch { _meter = null; }
            }

            /// <summary>0-1 albo -1, gdy miernika nie ma.</summary>
            public double Peak()
            {
                if (_meter == null) return -1;
                try { return _meter.GetPeakValue(out float p) == 0 ? p : -1; }
                catch { _meter = null; return -1; }
            }

            public void Dispose()
            {
                if (_meter != null) try { Marshal.ReleaseComObject(_meter); } catch { }
                _meter = null;
            }
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        /// <summary>Głośność zmieniona przez Watted.</summary>
        internal static event Action? VolumeSet;

        /// <summary>Kiedy Watted sam ostatnio zmienił jasność (Environment.TickCount64) - żeby nie wziąć tego za klawisz.</summary>
        internal static long OwnBrightnessAt = -100000;

        /// <summary>Zmiana głośności o krok (kółko myszy nad ikoną).</summary>
        public static void ChangeVolume(int deltaPercent)
        {
            Speaker.Use(v => v.GetMasterVolumeLevelScalar(out float level) is var hr && hr < 0 ? hr : Apply(v, level + deltaPercent / 100f));
            VolumeSet?.Invoke();
        }

        /// <summary>Ustawia głośność (0-100); powyżej zera zdejmuje wyciszenie.</summary>
        public static void SetVolume(int percent)
        {
            Speaker.Use(v => Apply(v, percent / 100f));
            VolumeSet?.Invoke();
        }

        private static int Apply(IAudioEndpointVolume v, float level)
        {
            level = Math.Clamp(level, 0f, 1f);
            var ctx = Guid.Empty;
            int hr = v.SetMasterVolumeLevelScalar(level, ref ctx);
            return hr < 0 || level == 0 ? hr : v.SetMute(false, ref ctx);
        }

        public static void ToggleMute()
        {
            var ctx = Guid.Empty;
            Speaker.Use(v => v.GetMute(out bool muted) is var hr && hr < 0 ? hr : v.SetMute(!muted, ref ctx));
            VolumeSet?.Invoke();
        }

        public static string VolumeGlyph((int Level, bool Muted)? v)
        {
            if (v == null) return "";
            if (v.Value.Muted || v.Value.Level == 0) return "";
            return v.Value.Level < 34 ? "" : v.Value.Level < 67 ? "" : "";
        }

        // ================================================================== sieć

        private static string _netGlyph = "";
        private static bool _netHooked;

        /// <summary>Ikona połączenia (Wi-Fi, kabel) i czy jest połączenie - odświeżane tylko przy zmianie sieci.</summary>
        public static (string Glyph, bool Online) Network()
        {
            var g = NetworkGlyph();
            return g == Offline ? ("\uE701", false) : (g, true);
        }

        private const string Offline = "-";

        private static string NetworkGlyph()
        {
            if (!_netHooked)
            {
                _netHooked = true;
                try
                {
                    NetworkChange.NetworkAddressChanged += (_, _) => _netGlyph = "";
                    NetworkChange.NetworkAvailabilityChanged += (_, _) => _netGlyph = "";
                }
                catch { }
            }
            if (_netGlyph.Length > 0) return _netGlyph;
            string g = Offline; // brak sieci
            try
            {
                var up = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown) &&
                                !n.Description.Contains("virtual", StringComparison.OrdinalIgnoreCase) &&
                                !n.Description.Contains("hyper-v", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet)) g = "";
                else if (up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)) g = "";
                else if (up.Count > 0) g = "";
            }
            catch { }
            _netGlyph = g;
            return g;
        }

        public static string BatteryGlyph(double percent, bool charging)
        {
            int step = (int)Math.Clamp(Math.Round(percent / 10.0), 0, 10);
            return ((char)((charging ? 0xEBAB : 0xEBA0) + step)).ToString();
        }

        // ================================================================== połączenie (do panelu nad zasobnikiem)

        /// <summary>Karta z wyjściem do internetu (kabel przed Wi-Fi) albo null.</summary>
        public static NetworkInterface? ActiveAdapter()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) &&
                                n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any)))
                    .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0)
                    .FirstOrDefault();
            }
            catch (NetworkInformationException) { return null; }
        }

        /// <summary>Aktywne połączenie: nazwa (sieć Wi-Fi albo karta), czy to Wi-Fi, czy jest połączenie. Wołać w tle.</summary>
        public static (string Name, bool Wifi, bool Online) Connection()
        {
            try
            {
                var nic = ActiveAdapter();
                if (nic == null) return ("", false, false);
                bool wifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                string name = wifi ? NetworkName.Of(nic.Id) ?? nic.Name : nic.Name;
                return (name, wifi, true);
            }
            catch { return ("", false, false); }
        }

        // ================================================================== jasność ekranu (laptop, WMI)

        /// <summary>Jasność wbudowanego ekranu 0-100 albo null (monitor zewnętrzny / brak obsługi).</summary>
        public static int? Brightness()
        {
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
                using var r = s.Get();
                foreach (System.Management.ManagementBaseObject o in r)
                    using (o) return Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch { }
            return null;
        }

        public static void SetBrightness(int percent)
        {
            OwnBrightnessAt = Environment.TickCount64;
            try
            {
                using var s = new System.Management.ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
                using var r = s.Get();
                foreach (System.Management.ManagementObject o in r)
                    using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Clamp(percent, 0, 100) });
            }
            catch (Exception ex) { Log.Write("Brightness", ex); }
        }

        /// <summary>Strona Ustawień Windows (np. "ms-settings:dateandtime").</summary>
        public static void OpenSettings(string uri)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Open settings", ex); }
        }

        // ================================================================== panele Windows

        /// <summary>Szybkie ustawienia (Win+A): Wi-Fi, Bluetooth, głośność, jasność.</summary>
        public static void OpenQuickSettings() => WinCombo(0x41 /*A*/);

        /// <summary>Centrum powiadomień z kalendarzem (Win+N).</summary>
        public static void OpenCalendar() => WinCombo(0x4E /*N*/);

        /// <summary>Otwiera menu Start, tak jak klawisz Windows.</summary>
        public static void OpenStart() => Press(0x5B /*VK_LWIN*/);

        /// <summary>Zamyka otwarte menu Start - tym samym klawiszem, bo innego sposobu Windows nie daje.</summary>
        public static void CloseStart() => Press(0x5B /*VK_LWIN*/);

        /// <summary>Czy menu Start jest teraz otwarte.</summary>
        public static bool IsStartOpen()
        {
            object? com = null;
            try
            {
                com = new AppVisibilityCom();
                return ((IAppVisibility)com).IsLauncherVisible(out bool open) == 0 && open;
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) { return false; }
            finally { if (com != null) Marshal.ReleaseComObject(com); }
        }

        [ComImport, Guid("7E5FE3D9-985F-4908-91F9-EE19F9FD1514")] private class AppVisibilityCom { }

        [ComImport, Guid("2246EA2D-CAEA-4444-A3C4-6DE827E44313"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAppVisibility
        {
            [PreserveSig] int GetAppVisibilityOnMonitor(IntPtr monitor, out int mode);
            [PreserveSig] int IsLauncherVisible([MarshalAs(UnmanagedType.Bool)] out bool visible);
        }

        private static void Press(ushort vk)
        {
            var inputs = new[] { Key(vk, false), Key(vk, true) };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        private static void WinCombo(ushort vk)
        {
            var inputs = new[]
            {
                Key(0x5B /*VK_LWIN*/, false), Key(vk, false), Key(vk, true), Key(0x5B, true),
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        private static INPUT Key(ushort vk, bool up) => new()
        {
            type = 1,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = up ? 2u : 0u } },
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion u; }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, INPUT[] inputs, int size);

        // ------------------------------------------------------------------ Core Audio (COM)

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }
    }
}
