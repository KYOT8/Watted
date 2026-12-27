using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Watted.Core
{
    /// <summary>
    /// Bezpośredni odczyt baterii ze sterownika (IOCTL_BATTERY_*), tak jak robi to sam Windows.
    /// Jedno wywołanie DeviceIoControl to mikrosekundy - w przeciwieństwie do zapytań WMI,
    /// które co sekundę obciążają proces WmiPrvSE.
    /// </summary>
    internal sealed class NativeBattery : IDisposable
    {
        // ---------------------------------------------------------------- stałe Win32

        private static readonly Guid GuidDevclassBattery = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");
        private const int DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;

        private const uint IOCTL_BATTERY_QUERY_TAG = 0x294040;
        private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x294044;
        private const uint IOCTL_BATTERY_QUERY_STATUS = 0x29404C;

        private const int BatteryInformationLevel = 0, BatteryEstimatedTimeLevel = 3,
                          BatteryDeviceNameLevel = 4, BatteryManufactureNameLevel = 6;

        public const uint PowerOnLine = 0x1, Discharging = 0x2, Charging = 0x4;
        private const uint CapacityRelative = 0x40000000;
        private const uint Unknown = 0xFFFFFFFF;

        // ---------------------------------------------------------------- dane

        public sealed class Static
        {
            public bool Relative;
            public uint DesignedMWh, FullChargedMWh, CycleCount;
            public string? DeviceName, ManufactureName;
        }

        public sealed class Status
        {
            public uint PowerState;
            public uint CapacityMWh;     // Unknown = brak
            public int RateMW;           // ujemna = rozładowanie
            public bool RateKnown;
            public uint EstimatedSeconds; // Unknown = brak
        }

        private sealed class Device
        {
            public string Path = "";
            public SafeFileHandle Handle = null!;
            public uint Tag;
        }

        private readonly List<Device> _devices = new();

        public int Count => _devices.Count;

        /// <summary>Wyszukuje baterie w systemie. Zwraca false, jeśli API nie działa.</summary>
        public bool Open()
        {
            Close();
            var guid = GuidDevclassBattery;
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return false;
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did)) break;

                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out int required, IntPtr.Zero);
                    if (required <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA_W: cbSize = 8 na x64 (4 dla x86)
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref did, detail, required, out _, IntPtr.Zero)) continue;
                        string? path = Marshal.PtrToStringUni(detail + 4);
                        if (string.IsNullOrEmpty(path)) continue;

                        var handle = CreateFile(path, 0xC0000000 /* GENERIC_READ|WRITE */, 3 /* SHARE_READ|WRITE */,
                                                IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x80, IntPtr.Zero);
                        if (handle.IsInvalid) { handle.Dispose(); continue; }

                        var dev = new Device { Path = path, Handle = handle };
                        if (QueryTag(dev)) _devices.Add(dev);
                        else handle.Dispose();
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return true;
        }

        public List<Static> ReadStatic()
        {
            var list = new List<Static>();
            foreach (var d in _devices)
            {
                var info = QueryInformation(d, BatteryInformationLevel, 64);
                if (info == null || info.Length < 36) continue;
                uint caps = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(0));
                list.Add(new Static
                {
                    Relative = (caps & CapacityRelative) != 0,
                    DesignedMWh = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(12)),
                    FullChargedMWh = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(16)),
                    CycleCount = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(32)),
                    DeviceName = QueryString(d, BatteryDeviceNameLevel),
                    ManufactureName = QueryString(d, BatteryManufactureNameLevel),
                });
            }
            return list;
        }

        public List<Status> ReadStatus()
        {
            var list = new List<Status>();
            foreach (var d in _devices)
            {
                var s = QueryStatus(d);
                if (s == null && QueryTag(d)) s = QueryStatus(d); // bateria wyjęta/włożona → nowy tag
                if (s != null) list.Add(s);
            }
            return list;
        }

        // ---------------------------------------------------------------- IOCTL

        private static bool QueryTag(Device d)
        {
            var input = new byte[4];      // timeout 0 = nie czekaj
            var output = new byte[4];
            if (!DeviceIoControl(d.Handle, IOCTL_BATTERY_QUERY_TAG, input, 4, output, 4, out int ret, IntPtr.Zero) || ret < 4)
                return false;
            d.Tag = BinaryPrimitives.ReadUInt32LittleEndian(output);
            return d.Tag != 0;
        }

        private static byte[]? QueryInformation(Device d, int level, int outSize)
        {
            var input = new byte[12]; // BATTERY_QUERY_INFORMATION { Tag, Level, AtRate }
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(0), d.Tag);
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4), level);
            var output = new byte[outSize];
            if (!DeviceIoControl(d.Handle, IOCTL_BATTERY_QUERY_INFORMATION, input, 12, output, outSize, out int ret, IntPtr.Zero) || ret <= 0)
                return null;
            if (ret < outSize) Array.Resize(ref output, ret);
            return output;
        }

        private static string? QueryString(Device d, int level)
        {
            var bytes = QueryInformation(d, level, 512);
            if (bytes == null) return null;
            var s = Encoding.Unicode.GetString(bytes).TrimEnd('\0').Trim();
            return s.Length == 0 ? null : s;
        }

        private static Status? QueryStatus(Device d)
        {
            var input = new byte[20]; // BATTERY_WAIT_STATUS { Tag, Timeout=0, PowerState, Low, High }
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(0), d.Tag);
            var output = new byte[16]; // BATTERY_STATUS { PowerState, Capacity, Voltage, Rate }
            if (!DeviceIoControl(d.Handle, IOCTL_BATTERY_QUERY_STATUS, input, 20, output, 16, out int ret, IntPtr.Zero) || ret < 16)
                return null;

            uint rateRaw = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(12));
            var st = new Status
            {
                PowerState = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(0)),
                CapacityMWh = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(4)),
                RateKnown = rateRaw != 0x80000000,
                RateMW = unchecked((int)rateRaw),
                EstimatedSeconds = Unknown,
            };

            // czas do końca z Windows tylko wtedy, gdy nie da się go policzyć z pojemności i poboru - to osobne pytanie do sterownika
            if ((st.PowerState & Discharging) != 0 && (!st.RateKnown || st.RateMW == 0 || st.CapacityMWh == Unknown))
            {
                var est = QueryInformation(d, BatteryEstimatedTimeLevel, 4);
                if (est != null && est.Length >= 4) st.EstimatedSeconds = BinaryPrimitives.ReadUInt32LittleEndian(est);
            }
            return st;
        }

        public void Close()
        {
            foreach (var d in _devices) d.Handle.Dispose();
            _devices.Clear();
        }

        public void Dispose() => Close();

        // ---------------------------------------------------------------- P/Invoke

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid,
                                                               int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
                                                                   IntPtr deviceInterfaceDetailData, int deviceInterfaceDetailDataSize,
                                                                   out int requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
                                                        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, byte[] inBuffer, int inBufferSize,
                                                   byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);
    }

    /// <summary>GetSystemPowerStatus bez ładowania WinForms.</summary>
    internal static class PowerStatus
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;        // 0 offline, 1 online, 255 nieznany
            public byte BatteryFlag;         // 128 = brak baterii, 255 = nieznany
            public byte BatteryLifePercent;  // 255 = nieznany
            public byte SystemStatusFlag;
            public int BatteryLifeTime;      // s, -1 nieznany
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        public static SYSTEM_POWER_STATUS Get()
        {
            if (!GetSystemPowerStatus(out var s))
                s = new SYSTEM_POWER_STATUS { ACLineStatus = 255, BatteryFlag = 255, BatteryLifePercent = 255, BatteryLifeTime = -1 };
            return s;
        }

        /// <summary>Procent naładowania (null - komputer bez baterii) i czy się ładuje.</summary>
        public static (double? Percent, bool Charging) Level()
        {
            var s = Get();
            bool none = (s.BatteryFlag & 128) != 0 || s.BatteryLifePercent > 100;
            return (none ? null : s.BatteryLifePercent, s.BatteryFlag != 255 && (s.BatteryFlag & 8) != 0);
        }
    }
}
