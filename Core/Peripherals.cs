using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Watted.Core
{
    public sealed class PeripheralReading
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        /// <summary>"mouse", "keyboard", "headset", "gamepad", "pen" albo "other".</summary>
        public string Kind { get; init; } = "other";
        public int Percent { get; init; }
    }

    /// <summary>
    /// Poziom baterii urządzeń Bluetooth (myszy, klawiatury, słuchawki, pady) - ta sama właściwość
    /// urządzenia, którą pokazują Ustawienia Windows → Bluetooth. Działa dla urządzeń Bluetooth LE
    /// z usługą baterii oraz słuchawek Bluetooth (HFP). Odbiorniki USB typu Logitech Unifying/Bolt
    /// mają własne, zamknięte protokoły i nie są tu widoczne.
    /// </summary>
    public static class Peripherals
    {
        // DEVPKEY Bluetooth battery level: {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2 (BYTE 0-100)
        private static readonly DEVPROPKEY KeyBattery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
        private static readonly DEVPROPKEY KeyFriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
        private static readonly DEVPROPKEY KeyDeviceDesc = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);
        private static readonly DEVPROPKEY KeyClass = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 9);
        private static readonly DEVPROPKEY KeyContainer = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
        // Czy urządzenie Bluetooth jest teraz połączone (nie tylko sparowane): {83DA6326-...}, 15 (BOOLEAN)
        private static readonly DEVPROPKEY KeyConnected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);

        private sealed class Container
        {
            public int? Battery;
            public bool? Connected;
            public string? BatteryNodeName;
            public string? BluetoothName;
            public readonly HashSet<string> Classes = new(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Names = new();
        }

        public static List<PeripheralReading> Read()
        {
            var result = new List<PeripheralReading>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;

            var containers = new Dictionary<Guid, Container>();
            var nodes = new List<(Guid Container, int? Battery, SP_DEVINFO_DATA Dev)>();
            try
            {
                var buf = new byte[1024];
                for (int i = 0; ; i++)
                {
                    var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    if (!SetupDiEnumDeviceInfo(set, i, ref dev)) break;

                    var container = GetGuid(set, ref dev, KeyContainer, buf);
                    if (container == null || container == Guid.Empty) continue;

                    nodes.Add((container.Value, GetByte(set, ref dev, KeyBattery, buf), dev));
                }

                // Zbieramy wszystkie węzły, a dopiero potem grupujemy - klasa "Mouse" czy nazwa
                // urządzenia mogą być w innym węźle tego samego kontenera niż poziom baterii
                foreach (var g in nodes.GroupBy(n => n.Container))
                {
                    if (!g.Any(n => n.Battery is >= 0 and <= 100)) continue;
                    var c = new Container();
                    foreach (var n in g)
                    {
                        // nazwy i klasy czytamy tylko dla urządzeń z baterią (oszczędność czasu)
                        var dev = n.Dev;
                        string? cls = GetString(set, ref dev, KeyClass, buf);
                        string? name = GetString(set, ref dev, KeyFriendlyName, buf) ?? GetString(set, ref dev, KeyDeviceDesc, buf);
                        if (cls != null) c.Classes.Add(cls);
                        if (name != null) c.Names.Add(name);
                        if (string.Equals(cls, "Bluetooth", StringComparison.OrdinalIgnoreCase) && name != null)
                            c.BluetoothName ??= name;
                        if (n.Battery is >= 0 and <= 100)
                        {
                            c.Battery = c.Battery == null ? n.Battery : Math.Min(c.Battery.Value, n.Battery.Value);
                            c.BatteryNodeName ??= name;
                        }
                        if (GetBool(set, ref dev, KeyConnected, buf) is { } conn)
                            c.Connected = (c.Connected ?? false) || conn;
                    }
                    containers[g.Key] = c;
                }
            }
            catch (Exception ex) { Log.Write("Peripherals", ex); }
            finally { SetupDiDestroyDeviceInfoList(set); }

            foreach (var (id, c) in containers)
            {
                if (c.Battery == null) continue;
                // Sparowane, ale rozłączone urządzenie zachowuje ostatni poziom baterii - nie pokazujemy go.
                // Gdy sterownik w ogóle nie podaje stanu połączenia (null), urządzenie zostaje na liście.
                if (c.Connected == false) continue;
                string name = Clean(c.BluetoothName ?? c.BatteryNodeName ?? c.Names.FirstOrDefault() ?? "Bluetooth");
                result.Add(new PeripheralReading
                {
                    Id = id.ToString(),
                    Name = name,
                    Kind = Classify(c, name),
                    Percent = c.Battery.Value,
                });
            }
            return result.OrderBy(r => KindOrder(r.Kind)).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string Classify(Container c, string name)
        {
            string all = (name + " " + string.Join(" ", c.Names)).ToLowerInvariant();
            if (c.Classes.Contains("Mouse") || Has(all, "mouse", "mysz", "mx master", "mx anywhere", "trackball", "trackpad"))
                return "mouse";
            if (c.Classes.Contains("Keyboard") || Has(all, "keyboard", "klawiatur", "keys", "mx keys"))
                return "keyboard";
            if (Has(all, "controller", "gamepad", "xbox", "dualsense", "dualshock", "joy-con", "pro controller", "pad"))
                return "gamepad";
            if (Has(all, "pen", "stylus", "pióro", "rysik"))
                return "pen";
            if (c.Classes.Contains("AudioEndpoint") || c.Classes.Contains("MEDIA") ||
                Has(all, "headphone", "headset", "buds", "airpods", "słuchaw", "earbud", "hands-free", "wh-", "wf-", "jbl", "soundcore", "speaker", "głośnik"))
                return "headset";
            return "other";
        }

        private static int KindOrder(string kind) => kind switch
        {
            "mouse" => 0, "keyboard" => 1, "headset" => 2, "gamepad" => 3, "pen" => 4, _ => 5,
        };

        private static bool Has(string s, params string[] parts) => parts.Any(p => s.Contains(p));

        private static string Clean(string s)
        {
            s = s.Replace("Hands-Free AG", "").Replace("Hands-Free", "").Replace("Avrcp Transport", "").Trim();
            return s.Length == 0 ? "Bluetooth" : s;
        }

        // ---------------------------------------------------------------- właściwości

        private static int? GetByte(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != DEVPROP_TYPE_BYTE || size < 1) return null;
            return buf[0];
        }

        private static bool? GetBool(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != DEVPROP_TYPE_BOOLEAN || size < 1) return null;
            return buf[0] != 0;
        }

        private static string? GetString(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != DEVPROP_TYPE_STRING || size < 2) return null;
            var s = Encoding.Unicode.GetString(buf, 0, size).TrimEnd('\0').Trim();
            return s.Length == 0 ? null : s;
        }

        private static Guid? GetGuid(IntPtr set, ref SP_DEVINFO_DATA dev, DEVPROPKEY key, byte[] buf)
        {
            var k = key;
            if (!SetupDiGetDeviceProperty(set, ref dev, ref k, out uint type, buf, buf.Length, out int size, 0)) return null;
            if (type != DEVPROP_TYPE_GUID || size < 16) return null;
            return new Guid(new ReadOnlySpan<byte>(buf, 0, 16));
        }

        // ---------------------------------------------------------------- P/Invoke

        private const int DIGCF_PRESENT = 0x02, DIGCF_ALLCLASSES = 0x04;
        private const uint DEVPROP_TYPE_BYTE = 0x03, DEVPROP_TYPE_GUID = 0x0D, DEVPROP_TYPE_BOOLEAN = 0x11, DEVPROP_TYPE_STRING = 0x12;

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

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDevicePropertyW")]
        private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint type,
                                                            byte[] buffer, int bufferSize, out int requiredSize, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
