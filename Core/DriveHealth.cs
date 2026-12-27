using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Watted.Core
{
    public enum DriveState { Unknown, Good, Warning, Bad }

    /// <summary>Stan jednego dysku fizycznego (SMART) - z Windows i, dla NVMe, z dziennika zdrowia dysku.</summary>
    public sealed class DriveHealthInfo
    {
        public int Number { get; init; }
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public ulong SizeBytes { get; init; }
        public bool IsHdd { get; init; }
        public bool IsNvme { get; init; }
        public bool IsUsb { get; init; }

        public DriveState State { get; set; } = DriveState.Unknown;
        public double? TempC { get; set; }
        /// <summary>Zużycie wg dysku (0-100+ %); żywotność = 100 - zużycie.</summary>
        public int? WearPercent { get; set; }
        public long? PowerOnHours { get; set; }
        public double? WrittenTB { get; set; }
        public double? ReadTB { get; set; }
        public long? UnsafeShutdowns { get; set; }
        public long? MediaErrors { get; set; }
        public long? ReadErrors { get; set; }
        public int? AvailableSpare { get; set; }
        public int? SpareThreshold { get; set; }
        public byte CriticalWarning { get; set; }

        // --- atrybuty SMART dysków SATA / HDD (null = dysk ich nie podaje)
        /// <summary>5: sektory przeniesione do zapasu (uszkodzone, już zastąpione).</summary>
        public long? ReallocatedSectors { get; set; }
        /// <summary>197: sektory niestabilne, czekające na przeniesienie.</summary>
        public long? PendingSectors { get; set; }
        /// <summary>198: sektory, których nie da się odczytać.</summary>
        public long? UncorrectableSectors { get; set; }
        /// <summary>187: błędy, których dysk nie umiał naprawić.</summary>
        public long? ReportedUncorrectable { get; set; }
        /// <summary>199: błędy transmisji (zwykle kabel albo złącze).</summary>
        public long? CrcErrors { get; set; }
        /// <summary>Atrybuty z wartością poniżej progu producenta (SMART "nie przeszedł").</summary>
        public List<int> FailingAttributes { get; } = new();
        /// <summary>NVMe: wpisy w dzienniku błędów kontrolera.</summary>
        public long? ErrorLogEntries { get; set; }

        /// <summary>Uszkodzone sektory razem: przeniesione + niestabilne + nieczytelne.</summary>
        public long? BadSectors =>
            ReallocatedSectors == null && PendingSectors == null && UncorrectableSectors == null
                ? null
                : (ReallocatedSectors ?? 0) + (PendingSectors ?? 0) + (UncorrectableSectors ?? 0);
        /// <summary>Powody stanu "uwaga"/"zły" (klucze tekstów Loc).</summary>
        public List<string> Problems { get; } = new();

        public int? LifePercent => WearPercent is { } w ? Math.Clamp(100 - w, 0, 100) : null;
    }

    /// <summary>
    /// Zdrowie dysków: stan wg Windows (MSFT_PhysicalDisk, na podstawie SMART), liczniki niezawodności
    /// (temperatura, zużycie, godziny pracy) i - dla NVMe - dziennik zdrowia dysku (zapisane dane,
    /// błędy nośnika, zapas komórek). Tylko odczyt. Wywoływać w tle - zapytania trwają do kilku sekund.
    /// </summary>
    public static class DriveHealth
    {
        private const string Scope = @"root\Microsoft\Windows\Storage";

        /// <param name="includeHdd">
        /// false: dyski talerzowe bez liczników SMART (zapytanie może wybudzić uśpiony dysk) - tylko stan wg Windows.
        /// </param>
        public static List<DriveHealthInfo> Read(bool includeHdd = true)
        {
            var list = new List<DriveHealthInfo>();
            // SELECT * - obiekt musi mieć klucz (ObjectId), żeby dało się pobrać powiązane liczniki niezawodności
            using var searcher = new ManagementObjectSearcher(Scope, "SELECT * FROM MSFT_PhysicalDisk");
            using var results = searcher.Get();
            foreach (ManagementObject o in results)
            {
                using (o)
                {
                    try
                    {
                        int bus = ToInt(o["BusType"]);
                        if (bus is 14 or 15) continue; // dyski wirtualne
                        int media = ToInt(o["MediaType"]);
                        if (!int.TryParse(o["DeviceId"]?.ToString(), out int number)) continue;
                        var d = new DriveHealthInfo
                        {
                            Number = number,
                            Name = (o["FriendlyName"]?.ToString() ?? "").Trim(),
                            Type = bus switch
                            {
                                17 => "NVMe SSD",
                                7 => "USB",
                                12 or 13 => "SD",
                                _ => media switch { 4 => "SSD", 3 => "HDD", 5 => "SCM", _ => bus == 11 ? "SATA" : "" },
                            },
                            SizeBytes = o["Size"] is { } s ? Convert.ToUInt64(s) : 0,
                            IsHdd = media == 3,
                            IsNvme = bus == 17,
                            IsUsb = bus == 7,
                        };
                        int health = o["HealthStatus"] is { } h ? ToInt(h) : 5;
                        d.State = health switch { 0 => DriveState.Good, 1 => DriveState.Warning, 2 => DriveState.Bad, _ => DriveState.Unknown };
                        if (health == 1) d.Problems.Add("DrProbWindowsWarn");
                        if (health == 2) d.Problems.Add("DrProbWindowsBad");

                        if (includeHdd || !d.IsHdd)
                        {
                            ReadReliability(o, d);
                            if (d.IsNvme) ReadNvmeLog(d);
                            else ReadAtaSmart(d);
                        }
                        Judge(d);
                        list.Add(d);
                    }
                    catch (Exception ex) { Log.Write("Drive health", ex); }
                }
            }
            list.Sort((a, b) => a.Number.CompareTo(b.Number));
            return list;
        }

        /// <summary>Ocena na podstawie liczników (Windows bywa zbyt optymistyczny).</summary>
        private static void Judge(DriveHealthInfo d)
        {
            void Raise(DriveState s, string key)
            {
                if (s > d.State || d.State == DriveState.Unknown) d.State = s;
                if (!d.Problems.Contains(key)) d.Problems.Add(key);
            }

            // bity ostrzeżeń NVMe: 0 zapas komórek, 1 temperatura, 2 niezawodność, 3 tylko do odczytu, 4 kopia zapasowa pamięci
            if ((d.CriticalWarning & 0b1_1101) != 0) Raise(DriveState.Bad, "DrProbCritical");
            if ((d.CriticalWarning & 0b10) != 0) Raise(DriveState.Warning, "DrProbHot");
            if (d.AvailableSpare is { } sp && d.SpareThreshold is { } th && th > 0 && sp <= th) Raise(DriveState.Bad, "DrProbSpare");
            if (d.LifePercent is { } life)
            {
                if (life <= 5) Raise(DriveState.Bad, "DrProbWorn");
                else if (life <= 15) Raise(DriveState.Warning, "DrProbWearing");
            }
            if (d.MediaErrors is > 0) Raise(DriveState.Warning, "DrProbMedia");
            if (d.ReadErrors is > 0) Raise(DriveState.Warning, "DrProbRead");

            // SATA / HDD: uszkodzone sektory i atrybuty poniżej progu producenta
            if (d.FailingAttributes.Count > 0) Raise(DriveState.Bad, "DrProbSmartFail");
            if (d.PendingSectors is > 0) Raise(d.PendingSectors >= 50 ? DriveState.Bad : DriveState.Warning, "DrProbPending");
            if (d.ReallocatedSectors is > 0) Raise(d.ReallocatedSectors >= 100 ? DriveState.Bad : DriveState.Warning, "DrProbRealloc");
            if (d.UncorrectableSectors is > 0 || d.ReportedUncorrectable is > 0) Raise(DriveState.Warning, "DrProbUncorrectable");
            // błędy transmisji to zwykle kabel - informacja bez zmiany oceny samego dysku
            if (d.CrcErrors is > 0 && !d.Problems.Contains("DrProbCrc")) d.Problems.Add("DrProbCrc");
            if (d.State == DriveState.Unknown && (d.TempC != null || d.WearPercent != null || d.PowerOnHours != null || d.BadSectors != null))
                d.State = DriveState.Good;
        }

        private static void ReadReliability(ManagementObject disk, DriveHealthInfo d)
        {
            try
            {
                using var related = disk.GetRelated("MSFT_StorageReliabilityCounter");
                foreach (ManagementObject rc in related)
                {
                    using (rc)
                    {
                        int t = ToInt(rc["Temperature"]);
                        if (t is > 0 and < 120) d.TempC = t;
                        if (rc["Wear"] is { } w && ToInt(w) is int wear and >= 0 and <= 255) d.WearPercent = wear;
                        if (rc["PowerOnHours"] is { } p && ToLong(p) is long hours and > 0) d.PowerOnHours = hours;
                        if (rc["ReadErrorsUncorrected"] is { } re) d.ReadErrors = ToLong(re);
                    }
                }
            }
            catch (Exception ex) { Log.Write($"Drive {d.Number} reliability: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ NVMe: dziennik zdrowia (log page 0x02)

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle dev, uint code, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        private const uint IoctlStorageQueryProperty = 0x2D1400;
        private const int StorageDeviceProtocolSpecificProperty = 50;
        private const int ProtocolTypeNvme = 3;
        private const int NvmeDataTypeLogPage = 2;
        private const int HealthLogPage = 2;
        private const int LogSize = 512;
        // STORAGE_PROPERTY_QUERY: PropertyId, QueryType (8 B) + STORAGE_PROTOCOL_SPECIFIC_DATA (40 B) + dane
        private const int QueryHeader = 8, ProtocolData = 40;

        private static void ReadNvmeLog(DriveHealthInfo d)
        {
            try
            {
                using var h = CreateFileW($@"\\.\PhysicalDrive{d.Number}", 0xC0000000 /* GENERIC_READ|WRITE */, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) return;
                var buf = new byte[QueryHeader + ProtocolData + LogSize];
                void Put(int off, int v) => BitConverter.TryWriteBytes(buf.AsSpan(off, 4), v);
                Put(0, StorageDeviceProtocolSpecificProperty);
                Put(4, 0);                              // PropertyStandardQuery
                Put(8, ProtocolTypeNvme);
                Put(12, NvmeDataTypeLogPage);
                Put(16, HealthLogPage);                 // ProtocolDataRequestValue
                Put(20, 0);                             // SubValue: przesunięcie (młodsze 32 bity)
                Put(24, ProtocolData);                  // ProtocolDataOffset (od początku struktury protokołu)
                Put(28, LogSize);                       // ProtocolDataLength
                if (!DeviceIoControl(h, IoctlStorageQueryProperty, buf, buf.Length, buf, buf.Length, out int got, IntPtr.Zero)) return;
                // odpowiedź: STORAGE_PROTOCOL_DATA_DESCRIPTOR (Version, Size) + STORAGE_PROTOCOL_SPECIFIC_DATA
                int dataOff = BitConverter.ToInt32(buf, 8 + 16);
                int dataLen = BitConverter.ToInt32(buf, 8 + 20);
                int start = 8 + dataOff;
                if (dataLen < LogSize || start + LogSize > got || start < 0) return;
                var log = buf.AsSpan(start, LogSize);

                d.CriticalWarning = log[0];
                int kelvin = BitConverter.ToUInt16(log.Slice(1, 2));
                if (kelvin is > 273 and < 400 && d.TempC == null) d.TempC = kelvin - 273;
                d.AvailableSpare = log[3];
                d.SpareThreshold = log[4];
                d.WearPercent ??= log[5];
                // jednostka danych = 1000 sektorów po 512 B
                d.ReadTB = BitConverter.ToUInt64(log.Slice(32, 8)) * 512_000.0 / 1e12;
                d.WrittenTB = BitConverter.ToUInt64(log.Slice(48, 8)) * 512_000.0 / 1e12;
                ulong hours = BitConverter.ToUInt64(log.Slice(128, 8));
                if (hours > 0 && hours < 10_000_000) d.PowerOnHours = (long)hours;
                d.UnsafeShutdowns = (long)Math.Min(BitConverter.ToUInt64(log.Slice(144, 8)), long.MaxValue);
                d.MediaErrors = (long)Math.Min(BitConverter.ToUInt64(log.Slice(160, 8)), long.MaxValue);
                d.ErrorLogEntries = (long)Math.Min(BitConverter.ToUInt64(log.Slice(176, 8)), long.MaxValue);
            }
            catch (Exception ex) { Log.Write($"Drive {d.Number} NVMe log: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ SATA / HDD: atrybuty SMART

        private const uint SmartRcvDriveData = 0x0007C088;   // SMART_RCV_DRIVE_DATA
        private const byte SmartCmd = 0xB0, ReadAttributes = 0xD0, ReadThresholds = 0xD1;

        /// <summary>
        /// Tablica atrybutów SMART (polecenie ATA SMART READ DATA): uszkodzone sektory, błędy, temperatura, godziny.
        /// Dyski w obudowach USB zwykle tego nie przepuszczają - wtedy po prostu nic nie ma.
        /// </summary>
        private static void ReadAtaSmart(DriveHealthInfo d)
        {
            try
            {
                using var h = CreateFileW($@"\\.\PhysicalDrive{d.Number}", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h.IsInvalid) return;
                var values = SmartCommand(h, ReadAttributes);
                if (values == null) return;
                var thresholds = SmartCommand(h, ReadThresholds);
                ApplySmart(d, values, thresholds);
            }
            catch (Exception ex) { Log.Write($"Drive {d.Number} SMART: {ex.Message}"); }
        }

        /// <summary>512 bajtów danych SMART albo null.</summary>
        private static byte[]? SmartCommand(SafeFileHandle h, byte feature)
        {
            // SENDCMDINPARAMS: cBufferSize(4), IDEREGS(8), bDriveNumber(1), bReserved(3), dwReserved(16), bBuffer(1) - bez bufora 32 B
            var input = new byte[32];
            BitConverter.TryWriteBytes(input.AsSpan(0, 4), 512);
            input[4] = feature;     // bFeaturesReg
            input[5] = 1;           // bSectorCountReg
            input[6] = 1;           // bSectorNumberReg
            input[7] = 0x4F;        // bCylLowReg  (sygnatura SMART)
            input[8] = 0xC2;        // bCylHighReg
            input[9] = 0xA0;        // bDriveHeadReg
            input[10] = SmartCmd;   // bCommandReg
            // SENDCMDOUTPARAMS: cBufferSize(4) + DRIVERSTATUS(12) + 512 B danych
            var output = new byte[16 + 512];
            if (!DeviceIoControl(h, SmartRcvDriveData, input, input.Length, output, output.Length, out int got, IntPtr.Zero)) return null;
            if (got < 16 + 362 || output[4] != 0) return null;  // bDriverError
            return output.AsSpan(16, 512).ToArray();
        }

        /// <summary>Odczyt tablicy atrybutów (30 wpisów po 12 bajtów od przesunięcia 2). Publiczne dla testów.</summary>
        public static void ApplySmart(DriveHealthInfo d, byte[] values, byte[]? thresholds)
        {
            var limits = new Dictionary<int, int>();
            if (thresholds is { Length: >= 362 })
                for (int i = 0; i < 30; i++)
                {
                    int off = 2 + i * 12;
                    if (thresholds[off] != 0) limits[thresholds[off]] = thresholds[off + 1];
                }

            for (int i = 0; i < 30; i++)
            {
                int off = 2 + i * 12;
                int id = values[off];
                if (id == 0) continue;
                int flags = values[off + 1] | (values[off + 2] << 8);
                int current = values[off + 3];
                // surowa wartość: 6 bajtów; liczniki w młodszych 4 (starsze bajty bywają używane przez producenta inaczej)
                long raw32 = BitConverter.ToUInt32(values, off + 5);
                long raw16 = BitConverter.ToUInt16(values, off + 5);
                switch (id)
                {
                    case 5: d.ReallocatedSectors = raw32; break;
                    case 197: d.PendingSectors = raw32; break;
                    case 198: d.UncorrectableSectors = raw32; break;
                    case 187: d.ReportedUncorrectable = raw16; break;
                    case 199: d.CrcErrors = raw32; break;
                    case 9: if (d.PowerOnHours == null && raw32 is > 0 and < 1_000_000) d.PowerOnHours = raw32; break;
                    case 194 or 190: if (d.TempC == null && (raw32 & 0xFF) is > 0 and < 100) d.TempC = raw32 & 0xFF; break;
                }
                // atrybut "przed awarią" (bit 0 flag) z wartością na progu albo poniżej = SMART nie przeszedł
                if ((flags & 1) != 0 && limits.TryGetValue(id, out int th) && th > 0 && current > 0 && current <= th && !d.FailingAttributes.Contains(id))
                    d.FailingAttributes.Add(id);
            }
        }

        private static int ToInt(object? v)
        {
            try { return v == null ? 0 : Convert.ToInt32(v); }
            catch { return 0; }
        }

        private static long ToLong(object? v)
        {
            try { return v == null ? 0 : Convert.ToInt64(v); }
            catch { return 0; }
        }
    }
}
