using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Watted.Core
{
    public sealed class WifiNetwork
    {
        public string Ssid { get; init; } = "";
        public byte[] SsidBytes { get; init; } = Array.Empty<byte>();
        /// <summary>Siła sygnału 0-100.</summary>
        public int Signal { get; init; }
        public bool Secured { get; init; }
        public bool Connected { get; init; }
        /// <summary>Zapisany profil Windows (sieć znana) albo null.</summary>
        public string? Profile { get; init; }
        public int Auth { get; init; }
        public int Cipher { get; init; }
        /// <summary>"open", "psk" (hasło), "owe" (otwarta szyfrowana) albo "unsupported" (firmowa / WEP - przez Windows).</summary>
        public string Security { get; init; } = "open";
        public bool NeedsPassword => Security == "psk" && Profile == null;
    }

    public enum WifiStatus { Ok, NoAdapter, Off, AccessDenied, Error }

    /// <summary>
    /// Sieci Wi-Fi w zasięgu i łączenie z nimi (Native Wifi API - to samo, z którego korzysta Windows).
    /// Nowa sieć z hasłem dostaje profil Windows (jak przy łączeniu z listy Windows); gdy połączenie się nie uda,
    /// świeżo dodany profil jest usuwany, żeby złe hasło nie zostało zapamiętane. Wszystko blokuje - wołać w tle.
    /// </summary>
    public static class WifiControl
    {
        private const int ERROR_ACCESS_DENIED = 5;

        public static bool HasAdapter() => With((_, _) => true, false);

        /// <summary>Lista sieci (połączona pierwsza, dalej wg siły sygnału).</summary>
        public static (WifiStatus Status, List<WifiNetwork> Networks) Networks()
        {
            var empty = new List<WifiNetwork>();
            return With((h, g) =>
            {
                int rc = WlanGetAvailableNetworkList(h, ref g, 0, IntPtr.Zero, out var list);
                if (rc == ERROR_ACCESS_DENIED) return (WifiStatus.AccessDenied, empty);
                if (rc != 0 || list == IntPtr.Zero) return (RadioState(h, g) == false ? WifiStatus.Off : WifiStatus.Error, empty);
                var byKey = new Dictionary<string, WifiNetwork>();
                try
                {
                    int n = Marshal.ReadInt32(list);
                    for (int i = 0; i < n && i < 512; i++)
                    {
                        IntPtr it = list + 8 + i * 628; // WLAN_AVAILABLE_NETWORK
                        if (Marshal.ReadInt32(it + 548) != 1) continue; // tylko sieci z punktem dostępu (nie ad hoc)
                        int len = Marshal.ReadInt32(it + 512);
                        if (len is <= 0 or > 32) continue; // ukryta sieć bez nazwy
                        var ssid = new byte[len];
                        Marshal.Copy(it + 516, ssid, 0, len);
                        string profile = Marshal.PtrToStringUni(it) ?? "";
                        int flags = Marshal.ReadInt32(it + 620);
                        int auth = Marshal.ReadInt32(it + 612), cipher = Marshal.ReadInt32(it + 616);
                        var net = new WifiNetwork
                        {
                            Ssid = SsidText(ssid),
                            SsidBytes = ssid,
                            Signal = Math.Clamp(Marshal.ReadInt32(it + 604), 0, 100),
                            Secured = Marshal.ReadInt32(it + 608) != 0,
                            Connected = (flags & 1) != 0,
                            Profile = (flags & 2) != 0 && profile.Length > 0 ? profile : null,
                            Auth = auth,
                            Cipher = cipher,
                            Security = SecurityOf(auth, cipher),
                        };
                        // ta sama sieć bywa kilka razy (z profilem i bez) - zostaje połączona / znana / najsilniejsza
                        string key = Convert.ToHexString(ssid);
                        if (!byKey.TryGetValue(key, out var old) || Better(net, old))
                            byKey[key] = MergeSignal(net, old);
                        else byKey[key] = MergeSignal(old, net);
                    }
                }
                finally { WlanFreeMemory(list); }
                var res = byKey.Values.OrderByDescending(x => x.Connected).ThenByDescending(x => x.Signal).ToList();
                if (res.Count == 0 && RadioState(h, g) == false) return (WifiStatus.Off, res);
                return (WifiStatus.Ok, res);
            }, (WifiStatus.NoAdapter, empty));
        }

        private static bool Better(WifiNetwork a, WifiNetwork b) =>
            a.Connected != b.Connected ? a.Connected : (a.Profile != null) != (b.Profile != null) ? a.Profile != null : a.Signal > b.Signal;

        private static WifiNetwork MergeSignal(WifiNetwork keep, WifiNetwork? other) =>
            other == null || other.Signal <= keep.Signal ? keep : new WifiNetwork
            {
                Ssid = keep.Ssid, SsidBytes = keep.SsidBytes, Signal = other.Signal, Secured = keep.Secured, Connected = keep.Connected,
                Profile = keep.Profile, Auth = keep.Auth, Cipher = keep.Cipher, Security = keep.Security,
            };

        private static string SsidText(byte[] ssid)
        {
            string s;
            try { s = new UTF8Encoding(false, true).GetString(ssid); }
            catch { s = Encoding.Latin1.GetString(ssid); }
            // znaki sterujące nie nadają się do wyświetlenia ani do pliku profilu
            return new string(s.Where(c => !char.IsControl(c)).ToArray());
        }

        private static string SecurityOf(int auth, int cipher) => auth switch
        {
            1 when cipher == 0 => "open",       // otwarta
            10 => "owe",                         // otwarta z szyfrowaniem (Enhanced Open)
            4 or 7 or 9 => "psk",                // WPA / WPA2 / WPA3 z hasłem
            _ => "unsupported",                  // firmowa (logowanie), WEP
        };

        /// <summary>Szukanie sieci (wynik po 2-4 s, w kolejnym odczycie listy).</summary>
        public static void Scan() => With((h, g) => { WlanScan(h, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); return true; }, false);

        /// <summary>Radio karty Wi-Fi: true - włączone, false - wyłączone, null - nie wiadomo / brak karty.</summary>
        public static bool? RadioOn() => With((h, g) => RadioState(h, g), null);

        private static bool? RadioState(IntPtr h, Guid g)
        {
            if (WlanQueryInterface(h, ref g, 4 /*radio_state*/, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0 || data == IntPtr.Zero) return null;
            try
            {
                int phys = Marshal.ReadInt32(data);
                if (phys <= 0) return null;
                bool on = false;
                for (int i = 0; i < Math.Min(phys, 64); i++)
                {
                    int sw = Marshal.ReadInt32(data + 4 + i * 12 + 4), hw = Marshal.ReadInt32(data + 4 + i * 12 + 8);
                    if (sw == 1 && hw != 2) on = true;
                }
                return on;
            }
            finally { WlanFreeMemory(data); }
        }

        /// <summary>Zapas dla przełącznika Wi-Fi (gdy Windows.Devices.Radios nie odpowiada): stan programowy radia karty.</summary>
        public static bool SetRadio(bool on) => With((h, g) =>
        {
            int phys = 1;
            if (WlanQueryInterface(h, ref g, 4, IntPtr.Zero, out _, out var data, IntPtr.Zero) == 0 && data != IntPtr.Zero)
            {
                phys = Math.Clamp(Marshal.ReadInt32(data), 1, 64);
                WlanFreeMemory(data);
            }
            IntPtr st = Marshal.AllocHGlobal(12);
            try
            {
                bool ok = false;
                for (int i = 0; i < phys; i++)
                {
                    Marshal.WriteInt32(st, 0, i);
                    Marshal.WriteInt32(st, 4, on ? 1 : 2);
                    Marshal.WriteInt32(st, 8, 0);
                    if (WlanSetInterface(h, ref g, 4, 12, st, IntPtr.Zero) == 0) ok = true;
                }
                return ok;
            }
            finally { Marshal.FreeHGlobal(st); }
        }, false);

        public static bool Disconnect() => With((h, g) => WlanDisconnect(h, ref g, IntPtr.Zero) == 0, false);

        /// <summary>
        /// Łączy z siecią i czeka na wynik (do ~25 s). Hasło - dla nowej sieci albo gdy zapisane przestało pasować.
        /// Zwraca null przy sukcesie albo klucz tłumaczenia z opisem błędu.
        /// </summary>
        public static string? Connect(WifiNetwork n, string? password, bool auto)
        {
            return With<string?>((h, g) =>
            {
                string? created = null;
                string profile;
                if (password != null || n.Profile == null)
                {
                    if (n.Security == "unsupported") return "DpWifiErrUnsupported";
                    if (n.Security == "psk")
                    {
                        if (string.IsNullOrEmpty(password)) return "DpWifiErrPasswordLen";
                        bool hex = password.Length == 64 && password.All(Uri.IsHexDigit);
                        if (!hex && (password.Length < 8 || password.Length > 63)) return "DpWifiErrPasswordLen";
                    }
                    profile = n.Profile ?? n.Ssid;
                    if (profile.Length == 0) profile = Convert.ToHexString(n.SsidBytes);
                    int rc = WlanSetProfile(h, ref g, 0, ProfileXml(profile, n, password, auto), null, true, IntPtr.Zero, out uint reason);
                    if (rc != 0)
                    {
                        Log.Write($"Wi-Fi profile: error {rc}, reason {reason}");
                        return "DpWifiErrProfile";
                    }
                    if (n.Profile == null) created = profile;
                }
                else profile = n.Profile;

                var prm = new WLAN_CONNECTION_PARAMETERS { wlanConnectionMode = 0 /*profile*/, strProfile = Marshal.StringToHGlobalUni(profile), dot11BssType = 1 };
                try
                {
                    int rc = WlanConnect(h, ref g, ref prm, IntPtr.Zero);
                    if (rc != 0)
                    {
                        Log.Write($"Wi-Fi connect: error {rc}");
                        if (created != null) WlanDeleteProfile(h, ref g, created, IntPtr.Zero);
                        return "DpWifiErrConnect";
                    }
                }
                finally { Marshal.FreeHGlobal(prm.strProfile); }

                // wynik: połączenie z tą siecią, albo powrót do "rozłączony" / innej sieci po próbie
                bool attempt = false;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 25000)
                {
                    Thread.Sleep(400);
                    int state = State(h, g);
                    if (state is 5 or 6 or 7) { attempt = true; continue; }     // łączenie, wykrywanie, uwierzytelnianie
                    if (state == 1 && (attempt || sw.ElapsedMilliseconds > 3000))
                    {
                        var (ssid, denied) = Joined(h, g);
                        if (ssid != null ? ssid.SequenceEqual(n.SsidBytes) : denied) return null;
                    }
                    if (attempt && state is 1 or 4) break;                      // inna sieć albo rozłączony
                    if (state == 1 && sw.ElapsedMilliseconds > 3000) Thread.Sleep(2000);
                }
                if (created != null) WlanDeleteProfile(h, ref g, created, IntPtr.Zero);
                return n.Security == "psk" ? "DpWifiErrPassword" : "DpWifiErrConnect";
            }, "DpWifiErrConnect");
        }

        /// <summary>Stan karty: 1 - połączona, 4 - rozłączona, 5-7 - w trakcie łączenia, -1 - nie wiadomo.</summary>
        private static int State(IntPtr h, Guid g)
        {
            if (WlanQueryInterface(h, ref g, 6 /*interface_state*/, IntPtr.Zero, out _, out var st, IntPtr.Zero) != 0 || st == IntPtr.Zero) return -1;
            try { return Marshal.ReadInt32(st); }
            finally { WlanFreeMemory(st); }
        }

        /// <summary>
        /// Nazwa (bajty) połączonej sieci; denied = Windows jej nie podaje (brak zgody na lokalizację).
        /// Windows pokazuje przy tym ikonę lokalizacji, więc pytamy dopiero po połączeniu.
        /// </summary>
        private static (byte[]? Ssid, bool Denied) Joined(IntPtr h, Guid g)
        {
            int rc = WlanQueryInterface(h, ref g, 7 /*current_connection*/, IntPtr.Zero, out _, out var data, IntPtr.Zero);
            if (rc != 0 || data == IntPtr.Zero) return (null, rc == ERROR_ACCESS_DENIED);
            try
            {
                int len = Marshal.ReadInt32(data + 520);
                if (len is <= 0 or > 32) return (null, false);
                var ssid = new byte[len];
                Marshal.Copy(data + 524, ssid, 0, len);
                return (ssid, false);
            }
            finally { WlanFreeMemory(data); }
        }

        private static string ProfileXml(string name, WifiNetwork n, string? password, bool auto)
        {
            static string Esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
            string auth, enc, key = "";
            switch (n.Security)
            {
                case "open": auth = "open"; enc = "none"; break;
                case "owe": auth = "OWE"; enc = "AES"; break;
                default:
                    auth = n.Auth switch { 4 => "WPAPSK", 9 => "WPA3SAE", _ => "WPA2PSK" };
                    enc = n.Cipher switch { 2 => "TKIP", 8 => "GCMP", 9 => "GCMP256", _ => "AES" };
                    bool hex = password!.Length == 64 && password.All(Uri.IsHexDigit);
                    key = "<sharedKey><keyType>" + (hex ? "networkKey" : "passPhrase") + "</keyType><protected>false</protected>" +
                          "<keyMaterial>" + Esc(password) + "</keyMaterial></sharedKey>";
                    break;
            }
            return "<?xml version=\"1.0\"?>" +
                   "<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">" +
                   "<name>" + Esc(name) + "</name>" +
                   "<SSIDConfig><SSID><hex>" + Convert.ToHexString(n.SsidBytes) + "</hex><name>" + Esc(n.Ssid) + "</name></SSID></SSIDConfig>" +
                   "<connectionType>ESS</connectionType>" +
                   "<connectionMode>" + (auto ? "auto" : "manual") + "</connectionMode>" +
                   "<MSM><security><authEncryption><authentication>" + auth + "</authentication><encryption>" + enc + "</encryption>" +
                   "<useOneX>false</useOneX></authEncryption>" + key + "</security></MSM>" +
                   "</WLANProfile>";
        }

        // ------------------------------------------------------------------ uchwyt i karta

        /// <summary>Otwiera Native Wifi, wybiera kartę (połączoną, a jak żadna - pierwszą) i wywołuje f.</summary>
        private static T With<T>(Func<IntPtr, Guid, T> f, T fallback)
        {
            IntPtr h = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                if (WlanOpenHandle(2, IntPtr.Zero, out _, out h) != 0) return fallback;
                if (WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0 || list == IntPtr.Zero) return fallback;
                int count = Marshal.ReadInt32(list);
                if (count <= 0) return fallback;
                Guid pick = Guid.Empty;
                bool pickedConnected = false;
                for (int i = 0; i < count && i < 16; i++)
                {
                    IntPtr item = list + 8 + i * 532; // WLAN_INTERFACE_INFO: GUID, opis (256 znaków), stan
                    bool connected = Marshal.ReadInt32(item + 528) == 1;
                    if (i == 0 || (connected && !pickedConnected))
                    {
                        pick = Marshal.PtrToStructure<Guid>(item);
                        pickedConnected = connected;
                    }
                }
                WlanFreeMemory(list);
                list = IntPtr.Zero;
                return f(h, pick);
            }
            catch (Exception ex)
            {
                Log.Write("Wi-Fi", ex);
                return fallback;
            }
            finally
            {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_CONNECTION_PARAMETERS
        {
            public int wlanConnectionMode;
            public IntPtr strProfile;
            public IntPtr pDot11Ssid;
            public IntPtr pDesiredBssidList;
            public int dot11BssType;
            public uint dwFlags;
        }

        [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern int WlanScan(IntPtr handle, ref Guid iface, IntPtr ssid, IntPtr ie, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanGetAvailableNetworkList(IntPtr handle, ref Guid iface, uint flags, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out uint size, out IntPtr data, IntPtr type);
        [DllImport("wlanapi.dll")] private static extern int WlanSetInterface(IntPtr handle, ref Guid iface, int opcode, uint size, IntPtr data, IntPtr reserved);
        [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
        private static extern int WlanSetProfile(IntPtr handle, ref Guid iface, uint flags, string xml, string? security, bool overwrite, IntPtr reserved, out uint reason);
        [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)] private static extern int WlanDeleteProfile(IntPtr handle, ref Guid iface, string name, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanConnect(IntPtr handle, ref Guid iface, ref WLAN_CONNECTION_PARAMETERS p, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern int WlanDisconnect(IntPtr handle, ref Guid iface, IntPtr reserved);
        [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
    }
}
