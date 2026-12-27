using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Watted.Core;

namespace Watted.Module.Tests.Bench
{
    public enum StressKind { Integer = 0, Fpu = 1, Cache = 2, Memory = 3 }

    /// <summary>
    /// Test stabilności procesora i pamięci. Na każdym wątku logicznym działa jedno z obciążeń:
    /// liczby całkowite, FPU (AVX / AVX-512), pamięć podręczna albo pamięć RAM.
    ///
    /// Każdy wynik jest sprawdzany: obliczenia CPU porównujemy z wynikiem tego samego zadania z innych wątków,
    /// a pamięć RAM - z zapisanym wzorem. Różnica = błąd sprzętu (system niestabilny).
    /// Wątki mają najniższy priorytet, więc okno, czujniki i reszta systemu dalej reagują.
    /// </summary>
    public sealed class CpuStress
    {
        public sealed class Options
        {
            public bool Integer = true, Fpu = true, Cache = true, Memory;
            public int Threads = Environment.ProcessorCount;
            /// <summary>Ile pamięci RAM testować (0 = automatycznie).</summary>
            public long MemoryBytes;
            public Kernels.FpuMode FpuMode = Kernels.FpuMode.Auto;
        }

        // wielkości porcji: kilkadziesiąt milisekund - zatrzymanie jest natychmiastowe, a narzut znikomy
        internal const int IntegerIterations = 10_000_000;
        internal const int FpuIterations = 2_000_000;
        internal const int CacheSteps = 4_000_000;
        private const long BlockBytes = 64L << 20;

        private volatile bool _stop;
        private Thread[]? _threads;
        private readonly ConcurrentDictionary<int, ulong> _refs = new();
        private readonly long[] _work = new long[4 * 16]; // osobne linie pamięci dla każdego rodzaju
        private long _errors;
        private readonly List<IntPtr> _blocks = new();
        private Kernels.FpuMode _fpu;

        public bool Running => _threads != null;
        public StressKind[] Assignment { get; private set; } = Array.Empty<StressKind>();
        public long Errors => Interlocked.Read(ref _errors);
        /// <summary>Gdzie pojawił się pierwszy błąd (rodzaj obciążenia, numer wątku).</summary>
        public (StressKind Kind, int Thread)? FirstError { get; private set; }
        /// <summary>Faktycznie zarezerwowana pamięć do testu RAM.</summary>
        public long MemoryBytes { get; private set; }
        public string FpuName => Kernels.FpuName(_fpu);

        /// <summary>Licznik wykonanej pracy (porcje; dla RAM - przetworzone MB). Służy do wykrywania spadku wydajności.</summary>
        public long Work(StressKind k) => Interlocked.Read(ref _work[(int)k * 16]);

        public int Count(StressKind k)
        {
            int n = 0;
            foreach (var a in Assignment) if (a == k) n++;
            return n;
        }

        /// <summary>
        /// Podział wątków: RAM dostaje ćwierć wątków (albo wszystkie, gdy wybrano tylko RAM),
        /// reszta jest dzielona po kolei między wybrane obciążenia procesora.
        /// </summary>
        public static StressKind[] Assign(bool integer, bool fpu, bool cache, bool memory, int threads)
        {
            threads = Math.Max(1, threads);
            var cpu = new List<StressKind>(3);
            if (integer) cpu.Add(StressKind.Integer);
            if (fpu) cpu.Add(StressKind.Fpu);
            if (cache) cpu.Add(StressKind.Cache);
            if (cpu.Count == 0 && !memory) return Array.Empty<StressKind>();

            int mem = !memory ? 0 : cpu.Count == 0 ? threads : Math.Max(1, threads / 4);
            if (cpu.Count > 0 && mem >= threads) mem = threads - 1; // 1 wątek: zostaje procesor
            var result = new StressKind[threads];
            for (int i = 0; i < threads - mem; i++) result[i] = cpu[i % cpu.Count];
            for (int i = threads - mem; i < threads; i++) result[i] = StressKind.Memory;
            return result;
        }

        /// <summary>Ile pamięci testować automatycznie: połowa wolnej (żeby system nie zaczął używać pliku wymiany), najwyżej 32 GB.</summary>
        public static long AutoMemoryBytes()
        {
            long avail = SystemMemory.AvailableBytes();
            long want = Math.Min(avail / 2, 32L << 30);
            return Math.Max(want, 256L << 20);
        }

        public void Start(Options o)
        {
            if (_threads != null) return;
            var assign = Assign(o.Integer, o.Fpu, o.Cache, o.Memory, o.Threads);
            if (assign.Length == 0) throw new InvalidOperationException("Nothing to test");

            _stop = false;
            _errors = 0;
            FirstError = null;
            _refs.Clear();
            Array.Clear(_work);
            _fpu = o.FpuMode == Kernels.FpuMode.Auto ? Kernels.BestFpu : o.FpuMode;
            Assignment = assign;

            // pamięć: bloki po 64 MB rozdzielone po równo między wątki RAM
            int memThreads = Count(StressKind.Memory);
            var slices = new List<IntPtr>[memThreads];
            for (int i = 0; i < memThreads; i++) slices[i] = new List<IntPtr>();
            if (memThreads > 0)
            {
                long want = o.MemoryBytes > 0 ? o.MemoryBytes : AutoMemoryBytes();
                long blocks = Math.Max(memThreads, want / BlockBytes);
                AllocateBlocks(blocks, slices);
            }

            var threads = new Thread[assign.Length];
            int memIdx = 0;
            for (int i = 0; i < assign.Length; i++)
            {
                int id = i;
                var kind = assign[i];
                ThreadStart body = kind switch
                {
                    StressKind.Integer => () => RunInteger(id),
                    StressKind.Fpu => () => RunFpu(id),
                    StressKind.Cache => () => RunCache(id),
                    _ => MakeMemory(id, slices[memIdx++]),
                };
                threads[i] = new Thread(() => Guard(body))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.Lowest,
                    Name = "Watted.Stress." + kind + i,
                };
            }
            _threads = threads;
            foreach (var t in threads) t.Start();
            Log.Write($"Stability test start: {assign.Length} threads, int {Count(StressKind.Integer)}, fpu {Count(StressKind.Fpu)} ({FpuName}), " +
                      $"cache {Count(StressKind.Cache)}, ram {memThreads} ({MemoryBytes >> 20} MB)");
        }

        private unsafe void AllocateBlocks(long blocks, List<IntPtr>[] slices)
        {
            MemoryBytes = 0;
            for (long b = 0; b < blocks; b++)
            {
                IntPtr p;
                try { p = (IntPtr)NativeMemory.AlignedAlloc((nuint)BlockBytes, 64); }
                catch (OutOfMemoryException) { break; } // tyle, ile się da
                _blocks.Add(p);
                slices[b % slices.Length].Add(p);
                MemoryBytes += BlockBytes;
            }
        }

        public void Stop()
        {
            var threads = _threads;
            if (threads == null) return;
            _stop = true;
            foreach (var t in threads)
            {
                try { t.Join(3000); } catch { }
            }
            _threads = null;
            FreeBlocks();
            Log.Write($"Stability test stop, errors: {Errors}");
        }

        private unsafe void FreeBlocks()
        {
            foreach (var p in _blocks) NativeMemory.AlignedFree((void*)p);
            _blocks.Clear();
            MemoryBytes = 0;
        }

        private void Guard(ThreadStart body)
        {
            ThreadQos.FullSpeed();
            try { body(); }
            catch (Exception ex) { Log.Write("Stress thread", ex); }
        }

        private void Report(StressKind kind, int thread, long count = 1)
        {
            if (Interlocked.Add(ref _errors, count) == count)
                FirstError = (kind, thread);
        }

        /// <summary>Wynik porcji musi być taki sam jak wynik tego samego zadania na każdym innym wątku.</summary>
        private void Check(StressKind kind, int seed, ulong value, int thread)
        {
            int key = (int)kind * 64 + seed;
            ulong reference = _refs.GetOrAdd(key, value);
            if (reference != value) Report(kind, thread);
        }

        private void RunInteger(int id)
        {
            for (int n = 0; !_stop; n++)
            {
                int seed = n & 7;
                Check(StressKind.Integer, seed, Kernels.Integer((ulong)seed * 0x1234567ul + 11, IntegerIterations), id);
                Interlocked.Increment(ref _work[(int)StressKind.Integer * 16]);
            }
        }

        private void RunFpu(int id)
        {
            for (int n = 0; !_stop; n++)
            {
                int seed = n & 7;
                Check(StressKind.Fpu, seed, Kernels.Fpu((ulong)seed, FpuIterations, _fpu), id);
                Interlocked.Increment(ref _work[(int)StressKind.Fpu * 16]);
            }
        }

        private void RunCache(int id)
        {
            var buf = new ulong[Kernels.CacheWords];
            for (int n = 0; !_stop; n++)
            {
                int seed = n & 7;
                Check(StressKind.Cache, seed, Kernels.Cache(buf, (ulong)seed * 0x9E3779B9ul + 3, CacheSteps), id);
                Interlocked.Increment(ref _work[(int)StressKind.Cache * 16]);
            }
        }

        private unsafe ThreadStart MakeMemory(int id, List<IntPtr> blocks) => () =>
        {
            if (blocks.Count == 0) return;
            long words = BlockBytes / 8;
            for (ulong pass = 0; !_stop; pass++)
            {
                // przebiegi naprzemiennie z odwróconym wzorem - każdy bit przechodzi 0 → 1 → 0
                ulong seed = Kernels.Mix(pass) ^ ((pass & 1) == 0 ? 0UL : ~0UL);
                for (int b = 0; b < blocks.Count && !_stop; b++)
                {
                    Kernels.Pattern((ulong*)blocks[b], words, (ulong)b * (ulong)words, seed, verify: false);
                    Interlocked.Add(ref _work[(int)StressKind.Memory * 16], BlockBytes >> 20);
                }
                for (int b = 0; b < blocks.Count && !_stop; b++)
                {
                    long bad = Kernels.Pattern((ulong*)blocks[b], words, (ulong)b * (ulong)words, seed, verify: true);
                    if (bad > 0) Report(StressKind.Memory, id, bad);
                    Interlocked.Add(ref _work[(int)StressKind.Memory * 16], BlockBytes >> 20);
                }
            }
        };
    }

    /// <summary>
    /// Wydajność w trakcie testu względem jej początku: spadek oznacza, że procesor zwalnia
    /// (temperatura, limit mocy albo zasilania). Działa bez czujników - liczy wykonaną pracę.
    /// </summary>
    public sealed class RateTracker
    {
        private readonly Queue<(double T, long[] Work)> _window = new();
        private readonly double[] _baseline = new double[4];
        private readonly double _warmup, _baselineUntil, _windowSec;

        public RateTracker(double warmupSec = 3, double baselineUntilSec = 20, double windowSec = 5)
        {
            _warmup = warmupSec;
            _baselineUntil = baselineUntilSec;
            _windowSec = windowSec;
        }

        /// <summary>Wydajność w % początkowej (null = jeszcze za wcześnie).</summary>
        public double? Percent { get; private set; }

        public void Sample(double elapsedSec, long[] work, bool[] active)
        {
            _window.Enqueue((elapsedSec, (long[])work.Clone()));
            while (_window.Count > 2 && elapsedSec - _window.Peek().T > _windowSec) _window.Dequeue();
            var first = _window.Peek();
            double dt = elapsedSec - first.T;
            if (dt < 1 || elapsedSec < _warmup) { Percent = null; return; }

            double sum = 0;
            int n = 0;
            for (int k = 0; k < 4; k++)
            {
                if (!active[k]) continue;
                double rate = (work[k] - first.Work[k]) / dt;
                if (elapsedSec <= _baselineUntil) _baseline[k] = Math.Max(_baseline[k], rate);
                if (_baseline[k] <= 0) continue;
                sum += Math.Min(1.2, rate / _baseline[k]);
                n++;
            }
            Percent = n == 0 ? null : sum / n * 100;
        }
    }

    /// <summary>Pamięć fizyczna (dostępna teraz i całkowita).</summary>
    public static class SystemMemory
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx m);

        public static long AvailableBytes()
        {
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                    if (GlobalMemoryStatusEx(ref m)) return (long)m.AvailPhys;
                }
                catch { }
            }
            var gc = GC.GetGCMemoryInfo();
            return Math.Max(0, gc.TotalAvailableMemoryBytes - gc.MemoryLoadBytes);
        }

    }
}
