using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Watted.Core
{
    public sealed class GpuSpec
    {
        public string Name { get; init; } = "";
        public ulong MemoryBytes { get; init; }
        public string Driver { get; init; } = "";
        public string MemoryText => MemoryBytes >= 512UL * 1024 * 1024 ? SpecFmt.Bytes(MemoryBytes) : "";
    }

    public sealed class DiskSpec
    {
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public ulong SizeBytes { get; init; }
    }

    public sealed class DisplaySpec
    {
        public string Name { get; init; } = "";
        public int Width { get; init; }
        public int Height { get; init; }
        public int Hz { get; init; }
        public int ScalePercent { get; init; }
        public bool Primary { get; init; }
    }

    public sealed class RamModule
    {
        public ulong Size { get; init; }
        public int Speed { get; init; }
        public string Maker { get; init; } = "";
        public string Part { get; init; } = "";
        public string Slot { get; init; } = "";
    }

    /// <summary>Specyfikacja komputera (zbierana raz, w tle).</summary>
    public sealed class SystemSpecData
    {
        public string ComputerName { get; set; } = "";
        public bool IsLaptop { get; set; }
        /// <summary>Mały komputer (mini PC, stick, komputer w monitorze).</summary>
        public bool IsMini { get; set; }
        public string OsName { get; set; } = "Windows";
        public string OsVersion { get; set; } = "";
        public DateTime? OsInstalled { get; set; }

        public string CpuName { get; set; } = "";
        public int CpuCores { get; set; }
        public int CpuThreads { get; set; }
        public int CpuMaxMhz { get; set; }
        public int CpuL2Kb { get; set; }
        public int CpuL3Kb { get; set; }

        public List<GpuSpec> Gpus { get; } = new();

        public ulong RamTotalBytes { get; set; }
        public string RamType { get; set; } = "";
        public int RamSpeed { get; set; }
        public int RamSlots { get; set; }
        public List<RamModule> RamModules { get; } = new();
        public string RamTotalText => RamTotalBytes > 0 ? SpecFmt.Bytes(RamTotalBytes) : "";
        public string RamSpeedText => RamSpeed > 0 ? RamSpeed.ToString(CultureInfo.InvariantCulture) + " MT/s" : "";

        public string Board { get; set; } = "";
        public string Bios { get; set; } = "";

        public List<DiskSpec> Disks { get; } = new();
        public List<DisplaySpec> Displays { get; } = new();
        public List<string> Network { get; } = new();
    }

    public static class SpecFmt
    {
        public static string Bytes(ulong b)
        {
            var c = Loc.Culture;
            double gb = b / 1073741824.0;
            if (gb >= 1000) return (b / 1099511627776.0).ToString("0.#", c) + " TB";
            if (gb >= 10) return Math.Round(gb).ToString("0", c) + " GB";
            if (gb >= 1) return gb.ToString("0.#", c) + " GB";
            return (b / 1048576.0).ToString("0", c) + " MB";
        }

        /// <summary>Pojemność dysku "po producencku" (1 TB = 10^12 B), tak jak na pudełku.</summary>
        public static string DiskSize(ulong b)
        {
            var c = Loc.Culture;
            double gb = b / 1e9;
            if (gb >= 1000) return (b / 1e12).ToString("0.#", c) + " TB";
            return Math.Round(gb).ToString("0", c) + " GB";
        }
    }

    /// <summary>
    /// Zbiera specyfikację: model komputera, Windows, procesor, karty graficzne, pamięć, płytę i BIOS,
    /// dyski, ekrany i sieć. Wszystko z WMI, rejestru i API Windows - bez sterowników. Wywoływać w tle.
    /// </summary>
    public static class SystemSpecs
    {
        public static SystemSpecData Collect()
        {
            var d = new SystemSpecData();
            Try("computer", () => ReadComputer(d));
            Try("os", () => ReadOs(d));
            Try("cpu", () => ReadCpu(d));
            Try("gpu", () => ReadGpus(d));
            Try("ram", () => ReadRam(d));
            Try("board", () => ReadBoard(d));
            Try("disks", () => ReadDisks(d));
            Try("displays", () => ReadDisplays(d));
            Try("network", () => ReadNetwork(d));
            if (string.IsNullOrWhiteSpace(d.ComputerName)) d.ComputerName = d.Board.Length > 0 ? d.Board : Environment.MachineName;
            return d;
        }

        private static void Try(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { Log.Write("Specs " + what, ex); }
        }

        private static IEnumerable<ManagementBaseObject> Query(string scope, string wql)
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            using var results = searcher.Get();
            var list = new List<ManagementBaseObject>();
            foreach (ManagementBaseObject o in results) list.Add(o);
            return list;
        }

        private static string Str(ManagementBaseObject o, string prop) => (o[prop]?.ToString() ?? "").Trim();

        private static readonly string[] Junk =
        {
            "to be filled", "default string", "system product name", "system manufacturer", "not applicable", "none", "o.e.m", "oem", "x.x",
        };

        private static bool Useful(string s) =>
            !string.IsNullOrWhiteSpace(s) && !Junk.Any(j => s.Contains(j, StringComparison.OrdinalIgnoreCase));

        // ------------------------------------------------------------------ komputer

        private static void ReadComputer(SystemSpecData d)
        {
            foreach (var o in Query(@"root\CIMV2", "SELECT Manufacturer, Model, SystemFamily, PCSystemType FROM Win32_ComputerSystem"))
            {
                using (o)
                {
                    string maker = Tidy(Str(o, "Manufacturer"));
                    string model = Str(o, "Model");
                    string family = Str(o, "SystemFamily");
                    d.IsLaptop = o["PCSystemType"] is { } t && Convert.ToInt32(t) == 2;

                    // Lenovo w "Model" ma kod (20XW...), a nazwę handlową w Win32_ComputerSystemProduct.Version
                    if (maker.Equals("Lenovo", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var p in Query(@"root\CIMV2", "SELECT Version FROM Win32_ComputerSystemProduct"))
                            using (p) { var v = Str(p, "Version"); if (Useful(v)) model = v; }
                    }
                    if (Useful(model))
                    {
                        string name = model.StartsWith(maker, StringComparison.OrdinalIgnoreCase) || !Useful(maker) ? model : maker + " " + model;
                        if (Useful(family) && !name.Contains(family, StringComparison.OrdinalIgnoreCase) && !model.Contains(' '))
                            name = (Useful(maker) ? maker + " " : "") + family + " (" + model + ")";
                        d.ComputerName = name;
                    }
                }
            }
            // obudowa: laptop / notebook / tablet / 2w1
            if (!d.IsLaptop)
            {
                foreach (var o in Query(@"root\CIMV2", "SELECT ChassisTypes FROM Win32_SystemEnclosure"))
                    using (o)
                        if (o["ChassisTypes"] is ushort[] types)
                        {
                            if (types.Any(t => t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32)) d.IsLaptop = true;
                            else if (types.Any(t => t is 13 or 34 or 35 or 36)) d.IsMini = true;
                        }
            }
        }

        private static string Tidy(string maker)
        {
            // "HUAWEI TECHNOLOGIES CO., LTD." → "HUAWEI", "ASUSTeK COMPUTER INC." → "ASUS"
            if (maker.StartsWith("ASUSTeK", StringComparison.OrdinalIgnoreCase)) return "ASUS";
            if (maker.StartsWith("Micro-Star", StringComparison.OrdinalIgnoreCase)) return "MSI";
            if (maker.StartsWith("Hewlett", StringComparison.OrdinalIgnoreCase)) return "HP";
            if (maker.StartsWith("Gigabyte", StringComparison.OrdinalIgnoreCase)) return "Gigabyte";
            foreach (var cut in new[] { " Technologies", " TECHNOLOGIES", " Corporation", " CORPORATION", " Inc.", " INC.", " Co.,", " CO.,", " Ltd", " LTD", " Computer", " COMPUTER" })
            {
                int i = maker.IndexOf(cut, StringComparison.Ordinal);
                if (i > 0) maker = maker[..i];
            }
            return maker.Trim().TrimEnd(',', '.');
        }

        // ------------------------------------------------------------------ Windows

        private static void ReadOs(SystemSpecData d)
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string name = key?.GetValue("ProductName") as string ?? "Windows";
            string build = key?.GetValue("CurrentBuild") as string ?? "";
            string display = key?.GetValue("DisplayVersion") as string ?? "";
            int ubr = key?.GetValue("UBR") is int u ? u : 0;
            if (int.TryParse(build, out var b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");
            d.OsName = name.StartsWith("Microsoft ", StringComparison.OrdinalIgnoreCase) ? name[10..] : name;
            d.OsVersion = (display.Length > 0 ? display + " · " : "") + "build " + build + (ubr > 0 ? "." + ubr.ToString(CultureInfo.InvariantCulture) : "");
            if (key?.GetValue("InstallDate") is int unix && unix > 0)
                d.OsInstalled = DateTimeOffset.FromUnixTimeSeconds((uint)unix).LocalDateTime;
        }

        // ------------------------------------------------------------------ procesor

        private static void ReadCpu(SystemSpecData d)
        {
            foreach (var o in Query(@"root\CIMV2", "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize FROM Win32_Processor"))
            {
                using (o)
                {
                    if (d.CpuName.Length == 0) d.CpuName = System.Text.RegularExpressions.Regex.Replace(Str(o, "Name"), @"\s+", " ");
                    d.CpuCores += ToInt(o["NumberOfCores"]);
                    d.CpuThreads += ToInt(o["NumberOfLogicalProcessors"]);
                    d.CpuMaxMhz = Math.Max(d.CpuMaxMhz, ToInt(o["MaxClockSpeed"]));
                    d.CpuL2Kb += ToInt(o["L2CacheSize"]);
                    d.CpuL3Kb += ToInt(o["L3CacheSize"]);
                }
            }
            if (d.CpuThreads == 0) d.CpuThreads = Environment.ProcessorCount;
        }

        private static int ToInt(object? v)
        {
            try { return v == null ? 0 : Convert.ToInt32(v); }
            catch { return 0; }
        }

        // ------------------------------------------------------------------ grafika

        private static void ReadGpus(SystemSpecData d)
        {
            // pamięć karty: rejestr ma pełną wartość (WMI AdapterRAM kończy się na 4 GB)
            var regMem = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
            {
                if (cls != null)
                {
                    foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
                    {
                        try
                        {
                            using var k = cls.OpenSubKey(sub);
                            if (k?.GetValue("DriverDesc") is not string desc) continue;
                            ulong mem = k.GetValue("HardwareInformation.qwMemorySize") switch
                            {
                                long l => (ulong)l,
                                byte[] bytes when bytes.Length >= 8 => BitConverter.ToUInt64(bytes, 0),
                                _ => 0,
                            };
                            if (mem == 0)
                                mem = k.GetValue("HardwareInformation.MemorySize") switch
                                {
                                    int i => (uint)i,
                                    long l => (ulong)l,
                                    byte[] bytes when bytes.Length >= 4 => BitConverter.ToUInt32(bytes, 0),
                                    _ => 0,
                                };
                            if (mem > 0 && (!regMem.TryGetValue(desc, out var prev) || mem > prev)) regMem[desc] = mem;
                        }
                        catch { }
                    }
                }
            }

            foreach (var o in Query(@"root\CIMV2", "SELECT Name, AdapterRAM, DriverVersion, PNPDeviceID FROM Win32_VideoController"))
            {
                using (o)
                {
                    string name = Str(o, "Name");
                    string pnp = Str(o, "PNPDeviceID");
                    if (name.Length == 0 || !pnp.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)) continue; // wirtualne / zdalne
                    ulong mem = regMem.TryGetValue(name, out var m) ? m : o["AdapterRAM"] is { } ar ? Convert.ToUInt64(ar) : 0;
                    d.Gpus.Add(new GpuSpec { Name = name, MemoryBytes = mem, Driver = Str(o, "DriverVersion") });
                }
            }
        }

        // ------------------------------------------------------------------ pamięć

        private static void ReadRam(SystemSpecData d)
        {
            foreach (var o in Query(@"root\CIMV2", "SELECT Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SMBIOSMemoryType, DeviceLocator FROM Win32_PhysicalMemory"))
            {
                using (o)
                {
                    ulong size = o["Capacity"] is { } cap ? Convert.ToUInt64(cap) : 0;
                    int speed = ToInt(o["ConfiguredClockSpeed"]);
                    if (speed == 0) speed = ToInt(o["Speed"]);
                    d.RamModules.Add(new RamModule
                    {
                        Size = size,
                        Speed = speed,
                        Maker = Useful(Str(o, "Manufacturer")) ? Str(o, "Manufacturer") : "",
                        Part = Str(o, "PartNumber"),
                        Slot = Str(o, "DeviceLocator"),
                    });
                    d.RamSpeed = Math.Max(d.RamSpeed, speed);
                    if (d.RamType.Length == 0) d.RamType = MemoryType(ToInt(o["SMBIOSMemoryType"]));
                }
            }
            foreach (var o in Query(@"root\CIMV2", "SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
                using (o) d.RamSlots += ToInt(o["MemoryDevices"]);

            d.RamTotalBytes = (ulong)d.RamModules.Sum(m => (double)m.Size);
            if (d.RamTotalBytes == 0)
            {
                var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                if (GlobalMemoryStatusEx(ref mem)) d.RamTotalBytes = mem.TotalPhys;
            }
        }

        private static string MemoryType(int smbios) => smbios switch
        {
            20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3",
            30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "",
        };

        // ------------------------------------------------------------------ płyta i BIOS

        private static void ReadBoard(SystemSpecData d)
        {
            foreach (var o in Query(@"root\CIMV2", "SELECT Manufacturer, Product FROM Win32_BaseBoard"))
            {
                using (o)
                {
                    string maker = Tidy(Str(o, "Manufacturer")), product = Str(o, "Product");
                    if (Useful(product)) d.Board = (Useful(maker) && !product.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? maker + " " : "") + product;
                }
            }
            foreach (var o in Query(@"root\CIMV2", "SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS"))
            {
                using (o)
                {
                    string ver = Str(o, "SMBIOSBIOSVersion");
                    string date = Str(o, "ReleaseDate");
                    if (date.Length >= 8 && DateTime.TryParseExact(date[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                        ver += " · " + dt.ToString("d", Loc.Culture);
                    d.Bios = ver;
                }
            }
        }

        // ------------------------------------------------------------------ dyski

        private static void ReadDisks(SystemSpecData d)
        {
            foreach (var o in Query(@"root\Microsoft\Windows\Storage", "SELECT FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk"))
            {
                using (o)
                {
                    int bus = ToInt(o["BusType"]);
                    if (bus is 14 or 15) continue; // dyski wirtualne
                    int media = ToInt(o["MediaType"]);
                    string type = bus switch
                    {
                        17 => "NVMe SSD",
                        7 => "USB",
                        12 or 13 => "SD",
                        _ => media switch { 4 => "SSD", 3 => "HDD", 5 => "SCM", _ => bus == 11 ? "SATA" : "" },
                    };
                    d.Disks.Add(new DiskSpec
                    {
                        Name = Str(o, "FriendlyName"),
                        Type = type,
                        SizeBytes = o["Size"] is { } s ? Convert.ToUInt64(s) : 0,
                    });
                }
            }
        }

        // ------------------------------------------------------------------ ekrany

        private static void ReadDisplays(SystemSpecData d)
        {
            // nazwy monitorów z EDID (WMI), dopasowane po identyfikatorze urządzenia
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var o in Query(@"root\WMI", "SELECT InstanceName, UserFriendlyName FROM WmiMonitorID"))
                {
                    using (o)
                    {
                        string inst = Str(o, "InstanceName");
                        if (o["UserFriendlyName"] is ushort[] chars)
                        {
                            var n = new string(chars.TakeWhile(ch => ch != 0).Select(ch => (char)ch).ToArray()).Trim();
                            if (n.Length > 0) names[KeyFromInstance(inst)] = n;
                        }
                    }
                }
            }
            catch { }

            var adapter = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            for (uint i = 0; EnumDisplayDevices(null, i, ref adapter, 0); i++)
            {
                if ((adapter.StateFlags & 1) != 0) // podłączony do pulpitu
                {
                    var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
                    if (EnumDisplaySettings(adapter.DeviceName, -1, ref mode))
                    {
                        string name = "";
                        var monitor = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
                        if (EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 1))
                        {
                            names.TryGetValue(KeyFromInterface(monitor.DeviceID), out var friendly);
                            name = friendly ?? "";
                            if (name.Length == 0 && Useful(monitor.DeviceString) && !monitor.DeviceString.Contains("PnP", StringComparison.OrdinalIgnoreCase))
                                name = monitor.DeviceString;
                        }
                        int scale = 100;
                        try
                        {
                            var hmon = MonitorFromPoint(new Point { X = mode.PositionX + 1, Y = mode.PositionY + 1 }, 2);
                            if (GetDpiForMonitor(hmon, 0, out uint dpiX, out _) == 0 && dpiX > 0) scale = (int)Math.Round(dpiX / 96.0 * 100);
                        }
                        catch { }
                        d.Displays.Add(new DisplaySpec
                        {
                            Name = name,
                            Width = mode.PelsWidth,
                            Height = mode.PelsHeight,
                            Hz = mode.DisplayFrequency,
                            ScalePercent = scale,
                            Primary = (adapter.StateFlags & 4) != 0,
                        });
                    }
                }
                adapter = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            }
            d.Displays.Sort((a, b) => b.Primary.CompareTo(a.Primary));
        }

        // "DISPLAY\AOC3402\4&2b4a7b1d&0&UID4353_0" → "AOC3402\4&2b4a7b1d&0&UID4353"
        private static string KeyFromInstance(string inst)
        {
            var s = inst.Replace("DISPLAY\\", "", StringComparison.OrdinalIgnoreCase);
            int u = s.LastIndexOf('_');
            return u > 0 ? s[..u] : s;
        }

        // "\\?\DISPLAY#AOC3402#4&2b4a7b1d&0&UID4353#{e6f07b5f-...}" → "AOC3402\4&2b4a7b1d&0&UID4353"
        private static string KeyFromInterface(string id)
        {
            var parts = id.Split('#');
            return parts.Length >= 3 ? parts[1] + "\\" + parts[2] : id;
        }

        // ------------------------------------------------------------------ sieć

        private static void ReadNetwork(SystemSpecData d)
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown) continue;
                string desc = n.Description;
                if (new[] { "virtual", "hyper-v", "vpn", "tap-", "loopback", "vmware", "virtualbox", "wsl", "bluetooth", "wintun", "wireguard", "tailscale", "zerotier" }
                    .Any(x => desc.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
                string speed = n.Speed > 0
                    ? n.Speed >= 1_000_000_000 ? (n.Speed / 1e9).ToString("0.#", Loc.Culture) + " Gb/s" : (n.Speed / 1e6).ToString("0", Loc.Culture) + " Mb/s"
                    : "";
                d.Network.Add(desc + (speed.Length > 0 ? " · " + speed : ""));
            }
        }

        // ------------------------------------------------------------------ Win32

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatus
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatus buffer);

        /// <summary>Zajęta pamięć RAM w bajtach (do odczytu na żywo).</summary>
        public static (ulong Total, ulong Used) MemoryNow()
        {
            var mem = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref mem) ? (mem.TotalPhys, mem.TotalPhys - mem.AvailPhys) : (0, 0);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DisplayDevice
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields;
            public int PositionX, PositionY;
            public int DisplayOrientation, DisplayFixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public short LogPixels;
            public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
            public int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point { public int X, Y; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice dd, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode dm);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(Point pt, uint flags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    }
}
