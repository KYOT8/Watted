using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Watted.Core;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Test dysku w stylu CrystalDiskMark: odczyt i zapis sekwencyjny (bloki 1 MiB) i losowy (4 KiB),
    /// z kolejką 1 lub kilkunastu żądań naraz. Pomiar z pominięciem pamięci podręcznej Windows,
    /// na pliku tymczasowym, który jest zawsze usuwany. Zapisywane dane są losowe (nie dają się skompresować).
    /// </summary>
    public sealed class DiskBench
    {
        public enum Kind { Seq1MQ8, Seq1MQ1, Rnd4KQ32, Rnd4KQ1 }

        public static readonly Kind[] All = { Kind.Seq1MQ8, Kind.Seq1MQ1, Kind.Rnd4KQ32, Kind.Rnd4KQ1 };

        public static string Label(Kind k) => k switch
        {
            Kind.Seq1MQ8 => "SEQ1M Q8T1",
            Kind.Seq1MQ1 => "SEQ1M Q1T1",
            Kind.Rnd4KQ32 => "RND4K Q32T1",
            _ => "RND4K Q1T1",
        };

        public sealed class Row
        {
            public Kind Kind { get; init; }
            public double ReadMBs { get; set; }
            public double WriteMBs { get; set; }
            public double ReadIops { get; set; }
            public double WriteIops { get; set; }
            /// <summary>Średni czas jednego żądania (µs).</summary>
            public double ReadLatencyUs { get; set; }
            public double WriteLatencyUs { get; set; }
        }

        public sealed class Drive
        {
            public string Root { get; init; } = "";
            public string Label { get; init; } = "";
            public long Total { get; init; }
            public long Free { get; init; }
            public bool IsSystem { get; init; }
            /// <summary>Model dysku (np. "Samsung SSD 990 PRO 2TB"), pusty, gdy Windows go nie podaje.</summary>
            public string Model { get; init; } = "";
            /// <summary>Złącze: "NVMe", "SATA", "USB"...; pusty, gdy nieznane.</summary>
            public string Bus { get; init; } = "";
            /// <summary>Dysk talerzowy (true), SSD (false) albo nie wiadomo.</summary>
            public bool? IsHdd { get; init; }

            public bool IsNvme => Bus == "NVMe";
        }

        /// <summary>Dyski, na których można zrobić test (gotowe, stałe lub wymienne).</summary>
        public static List<Drive> Drives()
        {
            var list = new List<Drive>();
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "";
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                    var dev = QueryDevice(d.RootDirectory.FullName);
                    list.Add(new Drive
                    {
                        Root = d.RootDirectory.FullName,
                        Label = d.VolumeLabel,
                        Total = d.TotalSize,
                        Free = d.AvailableFreeSpace,
                        IsSystem = !string.IsNullOrEmpty(sysRoot) && d.RootDirectory.FullName.Equals(sysRoot, StringComparison.OrdinalIgnoreCase),
                        Model = dev?.Model ?? "",
                        Bus = dev?.Bus ?? "",
                        IsHdd = dev?.Hdd,
                    });
                }
                catch { /* dysk zniknął w trakcie */ }
            }
            return list;
        }

        // ------------------------------------------------------------------ model i złącze dysku

        public sealed record DeviceInfo(string Model, string Bus, bool? Hdd);

        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuffer, int inSize, byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

        /// <summary>
        /// Model, złącze i rodzaj (talerzowy / SSD) dysku, na którym leży wolumin - zapytanie do sterownika
        /// (STORAGE_DEVICE_DESCRIPTOR i DEVICE_SEEK_PENALTY_DESCRIPTOR). Bez uprawnień do odczytu danych.
        /// </summary>
        public static DeviceInfo? QueryDevice(string root)
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                string vol = @"\\.\" + root.TrimEnd('\\');
                using var h = CreateFile(vol, 0, 3 /* FILE_SHARE_READ | WRITE */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
                if (h.IsInvalid) return null;

                // STORAGE_PROPERTY_QUERY: PropertyId (0 = StorageDeviceProperty), QueryType (0 = standardowe)
                var query = new byte[12];
                var buf = new byte[1024];
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buf, buf.Length, out int got, IntPtr.Zero) || got < 32)
                    return null;
                string vendor = AsciiAt(buf, BitConverter.ToInt32(buf, 12), got);
                string product = AsciiAt(buf, BitConverter.ToInt32(buf, 16), got);
                string bus = BusName(BitConverter.ToInt32(buf, 28));
                string model = product;
                if (vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) &&
                    !vendor.Equals("NVMe", StringComparison.OrdinalIgnoreCase) && !vendor.Equals("ATA", StringComparison.OrdinalIgnoreCase))
                    model = vendor + " " + product;

                // DEVICE_SEEK_PENALTY_DESCRIPTOR: Version, Size, IncursSeekPenalty (bajt 8)
                bool? hdd = null;
                var q2 = new byte[12];
                BitConverter.GetBytes(7).CopyTo(q2, 0); // StorageDeviceSeekPenaltyProperty
                var sp = new byte[12];
                if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q2, q2.Length, sp, sp.Length, out int g2, IntPtr.Zero) && g2 >= 9)
                    hdd = sp[8] != 0;
                return new DeviceInfo(model.Trim(), bus, hdd);
            }
            catch (Exception ex)
            {
                Log.Write("Disk info " + root, ex);
                return null;
            }
        }

        public static string AsciiAt(byte[] buf, int offset, int length)
        {
            if (offset <= 0 || offset >= length || offset >= buf.Length) return "";
            int end = offset;
            while (end < length && end < buf.Length && buf[end] != 0) end++;
            return Encoding.ASCII.GetString(buf, offset, end - offset).Trim();
        }

        /// <summary>STORAGE_BUS_TYPE → krótka nazwa złącza.</summary>
        public static string BusName(int bus) => bus switch
        {
            1 => "SCSI",
            3 => "ATA",
            7 => "USB",
            8 => "RAID",
            10 => "SAS",
            11 => "SATA",
            12 => "SD",
            13 => "eMMC",
            14 or 15 => "VHD",
            17 => "NVMe",
            18 => "SCM",
            19 => "UFS",
            _ => "",
        };

        public const int SeqBlock = 1 << 20;
        public const int RndBlock = 4096;
        private const FileOptions NoBuffering = (FileOptions)0x20000000;

        /// <summary>Gdzie postawić plik testowy: na dysku systemowym w folderze tymczasowym, na innych - w katalogu głównym.</summary>
        public static string TestFilePath(Drive d)
        {
            string dir = d.IsSystem ? Path.GetTempPath() : d.Root;
            return Path.Combine(dir, "Watted-disk-test-" + Environment.ProcessId + ".tmp");
        }

        /// <summary>
        /// Przeprowadza wszystkie testy. progress: (0..1, opis etapu: "prepare" albo rodzaj + odczyt/zapis).
        /// Wynik każdego wiersza przychodzi od razu przez rowDone.
        /// </summary>
        public static async Task<List<Row>> RunAsync(string path, long fileSize, double secondsPerTest,
            Action<double, Kind?, bool> progress, Action<Row> rowDone, CancellationToken ct)
        {
            fileSize = Math.Max(SeqBlock * 16L, fileSize / SeqBlock * SeqBlock);
            var rows = new List<Row>();
            var opts = FileOptions.Asynchronous | (OperatingSystem.IsWindows() ? NoBuffering : FileOptions.None);
            var pool = new AlignedPool(32, SeqBlock);
            SafeFileHandle? handle = null;
            try
            {
                handle = File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, opts, fileSize);
                // przygotowanie: cały plik zapisany losowymi danymi (inaczej odczyt pustego pliku byłby nierealnie szybki)
                progress(0, null, false);
                await Prepare(handle, fileSize, pool, p => progress(p * 0.1, null, false), ct);

                int steps = All.Length * 2, step = 0;
                foreach (var k in All)
                {
                    var row = new Row { Kind = k };
                    foreach (bool write in new[] { false, true })
                    {
                        ct.ThrowIfCancellationRequested();
                        progress(0.1 + 0.9 * step / steps, k, write);
                        var (bytes, ops, sec, latency) = await Measure(handle, fileSize, k, write, secondsPerTest, pool,
                            f => progress(0.1 + 0.9 * (step + f) / steps, k, write), ct);
                        step++;
                        double mbs = sec > 0 ? bytes / sec / 1e6 : 0;
                        double iops = sec > 0 ? ops / sec : 0;
                        if (write) { row.WriteMBs = mbs; row.WriteIops = iops; row.WriteLatencyUs = latency; }
                        else { row.ReadMBs = mbs; row.ReadIops = iops; row.ReadLatencyUs = latency; }
                        // krótka przerwa: dysk kończy zapisy z poprzedniego testu
                        await Task.Delay(400, ct);
                    }
                    rows.Add(row);
                    rowDone(row);
                }
                progress(1, null, false);
                return rows;
            }
            finally
            {
                handle?.Dispose();
                pool.Dispose();
                TryDelete(path);
            }
        }

        public static void TryDelete(string path)
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                catch (Exception ex)
                {
                    if (i == 4) Log.Write("Disk test cleanup", ex);
                    Thread.Sleep(200);
                }
            }
        }

        private static async Task Prepare(SafeFileHandle h, long size, AlignedPool pool, Action<double> progress, CancellationToken ct)
        {
            long next = 0, done = 0;
            const int depth = 8;
            var tasks = new Task[depth];
            for (int q = 0; q < depth; q++)
            {
                var mem = pool.Get(q);
                tasks[q] = Task.Run(async () =>
                {
                    while (true)
                    {
                        long off = Interlocked.Add(ref next, SeqBlock) - SeqBlock;
                        if (off >= size) break;
                        ct.ThrowIfCancellationRequested();
                        await RandomAccess.WriteAsync(h, mem.Memory.Slice(0, SeqBlock), off, ct);
                        long d = Interlocked.Add(ref done, SeqBlock);
                        if ((d / SeqBlock) % 64 == 0) progress(d / (double)size);
                    }
                }, ct);
            }
            await Task.WhenAll(tasks);
            FlushFile(h);
        }

        private static async Task<(long Bytes, long Ops, double Seconds, double LatencyUs)> Measure(
            SafeFileHandle h, long size, Kind k, bool write, double seconds, AlignedPool pool, Action<double> progress, CancellationToken ct)
        {
            bool seq = k is Kind.Seq1MQ8 or Kind.Seq1MQ1;
            int block = seq ? SeqBlock : RndBlock;
            int depth = k switch { Kind.Seq1MQ8 => 8, Kind.Rnd4KQ32 => 32, _ => 1 };
            long blocks = size / block;
            long seqNext = 0, bytes = 0, ops = 0, latencyTicks = 0;
            var sw = Stopwatch.StartNew();
            var stopAt = TimeSpan.FromSeconds(seconds);

            var tasks = new Task[depth];
            for (int q = 0; q < depth; q++)
            {
                var mem = pool.Get(q).Memory.Slice(0, block);
                var rng = new Random(1000 + q * 7919);
                if (depth == 1)
                {
                    // kolejka 1: zwykłe (synchroniczne) żądania na osobnym wątku - bez narzutu async, jak w CrystalDiskMark
                    tasks[q] = Task.Factory.StartNew(() =>
                    {
                        var span = mem.Span;
                        while (sw.Elapsed < stopAt && !ct.IsCancellationRequested)
                        {
                            long idx = seq ? seqNext++ % blocks : rng.NextInt64(blocks);
                            long t0 = Stopwatch.GetTimestamp();
                            if (write) RandomAccess.Write(h, span, idx * block);
                            else RandomAccess.Read(h, span, idx * block);
                            latencyTicks += Stopwatch.GetTimestamp() - t0;
                            bytes += block;
                            ops++;
                            if ((ops & 63) == 0) progress(Math.Min(1, sw.Elapsed.TotalSeconds / seconds));
                        }
                    }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    continue;
                }
                tasks[q] = Task.Run(async () =>
                {
                    while (sw.Elapsed < stopAt && !ct.IsCancellationRequested)
                    {
                        long idx = seq ? (Interlocked.Increment(ref seqNext) - 1) % blocks : rng.NextInt64(blocks);
                        long off = idx * block;
                        long t0 = Stopwatch.GetTimestamp();
                        if (write) await RandomAccess.WriteAsync(h, mem, off, ct);
                        else await RandomAccess.ReadAsync(h, mem, off, ct);
                        Interlocked.Add(ref latencyTicks, Stopwatch.GetTimestamp() - t0);
                        Interlocked.Add(ref bytes, block);
                        Interlocked.Increment(ref ops);
                        if (q == 0 && (ops & 63) == 0) progress(Math.Min(1, sw.Elapsed.TotalSeconds / seconds));
                    }
                }, ct);
            }
            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) { throw; }
            double sec = sw.Elapsed.TotalSeconds;
            if (write) FlushFile(h);
            ct.ThrowIfCancellationRequested();
            double latUs = ops > 0 ? latencyTicks / (double)ops * 1e6 / Stopwatch.Frequency : 0;
            return (bytes, ops, sec, latUs);
        }

        private static void FlushFile(SafeFileHandle h)
        {
            if (!OperatingSystem.IsWindows()) return;
            try { FlushFileBuffers(h); } catch { }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushFileBuffers(SafeFileHandle h);

        /// <summary>Bufory wyrównane do 4 KiB (wymóg odczytu i zapisu bez pamięci podręcznej), wypełnione losowymi danymi.</summary>
        private sealed class AlignedPool : IDisposable
        {
            private readonly NativeMemoryManager[] _items;

            public AlignedPool(int count, int size)
            {
                _items = new NativeMemoryManager[count];
                for (int i = 0; i < count; i++) _items[i] = new NativeMemoryManager(size);
            }

            public NativeMemoryManager Get(int i) => _items[i % _items.Length];

            public void Dispose()
            {
                foreach (var m in _items) ((IDisposable)m).Dispose();
            }
        }

        private sealed unsafe class NativeMemoryManager : MemoryManager<byte>
        {
            private byte* _ptr;
            private readonly int _length;

            public NativeMemoryManager(int length)
            {
                _length = length;
                _ptr = (byte*)NativeMemory.AlignedAlloc((nuint)length, 4096);
                RandomNumberGenerator.Fill(new Span<byte>(_ptr, length));
            }

            public override Span<byte> GetSpan() => new(_ptr, _length);
            public override MemoryHandle Pin(int elementIndex = 0) => new(_ptr + elementIndex);
            public override void Unpin() { }

            protected override void Dispose(bool disposing)
            {
                if (_ptr != null)
                {
                    NativeMemory.AlignedFree(_ptr);
                    _ptr = null;
                }
            }
        }
    }
}
