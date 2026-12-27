using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Watted.Core
{
    public sealed class BtDevice
    {
        public string Name { get; init; } = "";
        /// <summary>Adres (12 znaków szesnastkowych) z identyfikatora urządzenia.</summary>
        public string Address { get; init; } = "";
        public Guid Container { get; init; }
        public bool Connected { get; init; }
        public bool LowEnergy { get; init; }
        /// <summary>"headset", "speaker", "mouse", "keyboard", "gamepad", "phone", "computer" albo "other".</summary>
        public string Kind { get; init; } = "other";
        /// <summary>Urządzenie audio (słuchawki, głośnik) - Watted może je połączyć i rozłączyć.</summary>
        public bool Audio { get; init; }
    }

    /// <summary>
    /// Sparowane urządzenia Bluetooth (zwykłe i Bluetooth LE) z tych samych wpisów urządzeń, które pokazują Ustawienia
    /// Windows, oraz łączenie / rozłączanie słuchawek i głośników - tak jak robi to Windows: polecenie
    /// "połącz ponownie" / "rozłącz" wysłane do sterownika audio Bluetooth (KSPROPSETID_BtAudio).
    /// Myszy, klawiatury i pady łączą się same, gdy się ich użyje.
    /// </summary>
    public static class BluetoothDevices
    {
        private static readonly DEVPROPKEY KeyFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
        private static readonly DEVPROPKEY KeyDeviceDesc = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);
        private static readonly DEVPROPKEY KeyContainer = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
        // urządzenie Bluetooth połączone teraz (nie tylko sparowane)
        private static readonly DEVPROPKEY KeyConnected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);

        private static readonly Guid KSPROPSETID_BtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
        private static readonly Guid IID_IDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
        private static readonly Guid IID_IKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");

        private sealed class Group
        {
            public string? Name, Address;
            public bool? Connected;
            public bool Device, LowEnergy;
            public readonly HashSet<string> Services = new(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Czy jest włączona karta Bluetooth (wyłączone radio zwykle nie jest widoczne).</summary>
        public static bool RadioPresent()
        {
            try
            {
                var p = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
                IntPtr find = BluetoothFindFirstRadio(ref p, out IntPtr radio);
                if (find == IntPtr.Zero) return false;
                if (radio != IntPtr.Zero) CloseHandle(radio);
                BluetoothFindRadioClose(find);
                return true;
            }
            catch { return false; }
        }

        public static List<BtDevice> List()
        {
            var groups = new Dictionary<Guid, Group>();
            foreach (var en in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" }) Collect(en, groups);

            var res = new List<BtDevice>();
            foreach (var (container, g) in groups)
            {
                if (!g.Device || string.IsNullOrWhiteSpace(g.Name)) continue;
                bool audio = g.Services.Overlaps(AudioServices);
                res.Add(new BtDevice
                {
                    Name = g.Name!.Trim(),
                    Address = g.Address ?? "",
                    Container = container,
                    Connected = g.Connected ?? false,
                    LowEnergy = g.LowEnergy,
                    Audio = audio,
                    Kind = Classify(g, audio),
                });
            }
            return res.OrderByDescending(d => d.Connected).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Wysyłające dźwięk do urządzenia (słuchawki, głośnik) i zestaw głośnomówiący.</summary>
        private static readonly HashSet<string> AudioServices = new(StringComparer.OrdinalIgnoreCase) { "0000110B", "0000111E", "00001108" };

        private static string Classify(Group g, bool audio)
        {
            string n = (g.Name ?? "").ToLowerInvariant();
            bool Has(params string[] parts) => parts.Any(p => n.Contains(p));
            if (audio) return Has("speaker", "głośnik", "soundbar", "boombox", "flip", "charge", "go ") ? "speaker" : "headset";
            if (Has("mouse", "mysz", "mx master", "mx anywhere", "trackball", "trackpad")) return "mouse";
            if (Has("keyboard", "klawiatur", "keys")) return "keyboard";
            if (Has("controller", "gamepad", "xbox", "dualsense", "dualshock", "joy-con", "pad")) return "gamepad";
            if (g.Services.Overlaps(new[] { "0000112F", "00001132", "0000111F", "0000110A" }) ||
                Has("phone", "iphone", "galaxy", "pixel", "redmi", "xiaomi", "oneplus", "telefon")) return "phone";
            if (Has("laptop", "desktop", "pc", "macbook", "komputer")) return "computer";
            return "other";
        }

        private static void Collect(string enumerator, Dictionary<Guid, Group> groups)
        {
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return;
            try
            {
                var buf = new byte[1024];
                var sb = new StringBuilder(512);
                for (int i = 0; i < 4096; i++)
                {
                    var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    if (!SetupDiEnumDeviceInfo(set, i, ref dev)) break;
                    sb.Clear();
                    if (!SetupDiGetDeviceInstanceId(set, ref dev, sb, sb.Capacity, out _)) continue;
                    string id = sb.ToString();
                    if (GetGuid(set, ref dev, KeyContainer, buf) is not { } container || container == Guid.Empty) continue;
                    if (!groups.TryGetValue(container, out var g)) groups[container] = g = new Group();

                    // wpis samego urządzenia: BTHENUM\DEV_<adres>\... (zwykłe) albo BTHLE\DEV_<adres>\... (LE)
                    int dv = id.IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase);
                    if (dv > 0 && (id.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase) || id.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase)))
                    {
                        g.Device = true;
                        g.LowEnergy = id.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase);
                        string rest = id[(dv + 5)..];
                        if (rest.Length >= 12) g.Address = rest[..12].ToUpperInvariant();
                        g.Name ??= GetString(set, ref dev, KeyFriendlyName, buf) ?? GetString(set, ref dev, KeyDeviceDesc, buf);
                        if (GetBool(set, ref dev, KeyConnected, buf) is { } c) g.Connected = (g.Connected ?? false) || c;
                        continue;
                    }

                    // usługa urządzenia: BTHENUM\{0000110B-...}_... / BTHLEDEVICE\{00001812-...}_...
                    int br = id.IndexOf('{');
                    if (br > 0 && id.Length >= br + 9) g.Services.Add(id.Substring(br + 1, 8));
                    if (GetBool(set, ref dev, KeyConnected, buf) is { } sc && sc) g.Connected = true;
                }
            }
            catch (Exception ex) { Log.Write("Bluetooth devices", ex); }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        // ================================================================== łączenie słuchawek / głośników

        /// <summary>
        /// Łączy albo rozłącza urządzenie audio Bluetooth (wszystkie jego wyjścia i mikrofon). True = polecenie przyjęte;
        /// samo połączenie trwa kilka sekund (stan widać potem na liście).
        /// </summary>
        public static bool SetConnected(BtDevice d, bool connect)
        {
            object? enObj = null, colObj = null;
            bool any = false;
            try
            {
                enObj = new AudioDevices.MMDeviceEnumeratorCom();
                var en = (AudioDevices.IMMDeviceEnumerator)enObj;
                // wszystkie wyjścia i wejścia, także rozłączone (odłączone słuchawki zostają jako "niepodłączone")
                if (en.EnumAudioEndpoints(2 /*eAll*/, 1 | 4 | 8 /*ACTIVE | NOTPRESENT | UNPLUGGED*/, out var col) != 0 || col == null) return false;
                colObj = col;
                col.GetCount(out uint n);
                var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string mac = d.Address.ToLowerInvariant();
                for (uint i = 0; i < n && i < 64; i++)
                {
                    AudioDevices.IMMDevice? ep = null;
                    try
                    {
                        if (col.Item(i, out ep) != 0 || ep == null) continue;
                        string? ksId = FilterId(ep);
                        if (ksId == null) continue;
                        string low = ksId.ToLowerInvariant();
                        if (!low.Contains("bthenum") && !low.Contains("bthhfenum")) continue; // tylko Bluetooth
                        bool mine = (d.Container != Guid.Empty && AudioDevices.PropGuid(ep, AudioDevices.PKEY_Device_ContainerId) == d.Container)
                                    || (mac.Length == 12 && low.Contains(mac))
                                    || (d.Name.Length >= 3 && (AudioDevices.PropString(ep, AudioDevices.PKEY_Device_FriendlyName) ?? "")
                                        .Contains(d.Name, StringComparison.CurrentCultureIgnoreCase));
                        if (!mine || !done.Add(ksId)) continue;
                        if (SendOneShot(en, ksId, connect)) any = true;
                    }
                    catch (Exception ex) { Log.Write("Bluetooth connect (endpoint)", ex); }
                    finally { AudioDevices.Release(ep); }
                }
            }
            catch (Exception ex) { Log.Write("Bluetooth connect", ex); }
            finally
            {
                AudioDevices.Release(colObj);
                AudioDevices.Release(enObj);
            }
            if (!any) Log.Write($"Bluetooth {(connect ? "connect" : "disconnect")}: no audio driver accepted the request ({d.Name})");
            return any;
        }

        /// <summary>Identyfikator sterownika (filtra KS), do którego podpięte jest wyjście / wejście audio.</summary>
        private static string? FilterId(AudioDevices.IMMDevice ep)
        {
            object? topoObj = null;
            IConnector? conn = null;
            try
            {
                var iid = IID_IDeviceTopology;
                if (ep.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out topoObj) != 0 || topoObj is not IDeviceTopology topo) return null;
                if (topo.GetConnector(0, out conn) != 0 || conn == null) return null;
                return conn.GetDeviceIdConnectedTo(out string id) == 0 && !string.IsNullOrEmpty(id) ? id : null;
            }
            catch { return null; }
            finally
            {
                AudioDevices.Release(conn);
                AudioDevices.Release(topoObj);
            }
        }

        private static bool SendOneShot(AudioDevices.IMMDeviceEnumerator en, string ksId, bool connect)
        {
            AudioDevices.IMMDevice? dev = null;
            object? ksObj = null;
            try
            {
                if (en.GetDevice(ksId, out dev) != 0 || dev == null) return false;
                var iid = IID_IKsControl;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out ksObj) != 0 || ksObj is not IKsControl ks) return false;
                var prop = new KSPROPERTY
                {
                    Set = KSPROPSETID_BtAudio,
                    Id = connect ? 0u /*KSPROPERTY_ONESHOT_RECONNECT*/ : 1u /*KSPROPERTY_ONESHOT_DISCONNECT*/,
                    Flags = 1, // KSPROPERTY_TYPE_GET
                };
                int hr = ks.KsProperty(ref prop, (uint)Marshal.SizeOf<KSPROPERTY>(), IntPtr.Zero, 0, out _);
                return hr >= 0;
            }
            catch { return false; }
            finally
            {
                AudioDevices.Release(ksObj);
                AudioDevices.Release(dev);
            }
        }

        // ------------------------------------------------------------------ COM (topologia audio, sterownik KS)

        [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint count);
            [PreserveSig] int GetConnector(uint index, out IConnector connector);
        }

        [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IConnector
        {
            [PreserveSig] int GetConnectorType(out int type);
            [PreserveSig] int GetDataFlow(out int flow);
            [PreserveSig] int ConnectTo(IntPtr other);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected(out int connected);
            [PreserveSig] int GetConnectedTo(out IntPtr other);
            [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("28F54685-06FD-11D2-B27A-00A0C9223196"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IKsControl
        {
            [PreserveSig] int KsProperty(ref KSPROPERTY property, uint propertyLength, IntPtr data, uint dataLength, out uint bytesReturned);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KSPROPERTY
        {
            public Guid Set;
            public uint Id;
            public uint Flags;
        }

        // ------------------------------------------------------------------ SetupAPI

        private static string? GetString(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != 0x12 /*STRING*/ || size < 2) return null;
            var s = Encoding.Unicode.GetString(buf, 0, Math.Min(size, buf.Length)).TrimEnd('\0').Trim();
            return s.Length == 0 ? null : s;
        }

        private static bool? GetBool(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != 0x11 /*BOOLEAN*/ || size < 1) return null;
            return buf[0] != 0;
        }

        private static Guid? GetGuid(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != 0x0D /*GUID*/ || size < 16) return null;
            return new Guid(new ReadOnlySpan<byte>(buf, 0, 16));
        }

        private const int DIGCF_PRESENT = 0x02, DIGCF_ALLCLASSES = 0x04;

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
            public DEVPROPKEY(Guid g, uint p) { fmtid = g; pid = p; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS { public int dwSize; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInstanceIdW")]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDevicePropertyW")]
        private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type,
                                                            byte[] buffer, int bufferSize, out int requiredSize, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("bthprops.cpl", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p, out IntPtr radio);

        [DllImport("bthprops.cpl")]
        private static extern bool BluetoothFindRadioClose(IntPtr find);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr h);
    }
}
