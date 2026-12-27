using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Przepustowość pamięci RAM (odczyt, zapis, kopiowanie - wszystkimi wątkami) i opóźnienie (jeden wątek,
    /// skoki po losowych adresach). Bufory są dużo większe niż pamięć podręczna procesora.
    /// </summary>
    public static class MemoryBench
    {
        public sealed class Result
        {
            public double ReadGBs { get; set; }
            public double WriteGBs { get; set; }
            public double CopyGBs { get; set; }
            public double LatencyNs { get; set; }
        }

        public enum Phase { Read, Write, Copy, Latency }

        private const long DefaultBytes = 512L << 20;

        public static unsafe Result Run(Action<double, Phase>? progress, CancellationToken ct, long bytes = 0)
        {
            if (bytes <= 0) bytes = Math.Min(DefaultBytes, Math.Max(64L << 20, SystemMemory.AvailableBytes() / 6));
            bytes &= ~((1L << 20) - 1);
            int threads = Math.Max(1, Environment.ProcessorCount);
            var r = new Result();

            byte* a = (byte*)NativeMemory.AlignedAlloc((nuint)bytes, 4096);
            byte* b = null;
            try
            {
                b = (byte*)NativeMemory.AlignedAlloc((nuint)bytes, 4096);
                // dotknięcie wszystkich stron, żeby system faktycznie przydzielił pamięć przed pomiarem
                NativeMemory.Fill(a, (nuint)bytes, 1);
                NativeMemory.Fill(b, (nuint)bytes, 2);
                ct.ThrowIfCancellationRequested();

                progress?.Invoke(0.0, Phase.Read);
                r.ReadGBs = Best(3, () => Parallel(threads, bytes, (off, len) => ReadSlice(a + off, len)), bytes, ct);
                progress?.Invoke(0.25, Phase.Write);
                r.WriteGBs = Best(3, () => Parallel(threads, bytes, (off, len) => WriteSlice(a + off, len)), bytes, ct);
                progress?.Invoke(0.5, Phase.Copy);
                // kopiowanie: liczymy bajty skopiowane (jak AIDA64), nie odczyt + zapis
                r.CopyGBs = Best(3, () => Parallel(threads, bytes, (off, len) => Buffer.MemoryCopy(a + off, b + off, len, len)), bytes, ct);
                progress?.Invoke(0.75, Phase.Latency);
                ThreadQos.FullSpeed(); // opóźnienie mierzy bieżący wątek
                r.LatencyNs = Latency(a, Math.Min(bytes, 256L << 20), ct);
                progress?.Invoke(1.0, Phase.Latency);
                return r;
            }
            finally
            {
                NativeMemory.AlignedFree(a);
                if (b != null) NativeMemory.AlignedFree(b);
            }
        }

        /// <summary>Najlepszy z kilku przebiegów w GB/s.</summary>
        private static double Best(int runs, Func<double> run, long bytes, CancellationToken ct)
        {
            double best = 0;
            for (int i = 0; i < runs; i++)
            {
                ct.ThrowIfCancellationRequested();
                double sec = run();
                if (sec > 0) best = Math.Max(best, bytes / sec / 1e9);
            }
            return best;
        }

        private unsafe delegate void SliceWork(long offset, long length);

        /// <summary>Dzieli bufor na równe kawałki dla wątków, startuje je razem i zwraca czas w sekundach.</summary>
        private static double Parallel(int threads, long bytes, SliceWork work)
        {
            long slice = (bytes / threads) & ~4095L;
            if (slice < 4096) { threads = 1; slice = bytes; }
            var ts = new Thread[threads];
            using var ready = new CountdownEvent(threads);
            using var go = new ManualResetEventSlim(false);
            for (int i = 0; i < threads; i++)
            {
                long off = i * slice;
                long len = i == threads - 1 ? bytes - off : slice;
                ts[i] = new Thread(() =>
                {
                    ThreadQos.FullSpeed();
                    ready.Signal();
                    go.Wait();
                    work(off, len);
                }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
                ts[i].Start();
            }
            ready.Wait();
            var sw = Stopwatch.StartNew();
            go.Set();
            foreach (var t in ts) t.Join();
            return sw.Elapsed.TotalSeconds;
        }

        private static long _sink;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private static unsafe void ReadSlice(byte* p, long len)
        {
            long n = len / 32;
            var acc0 = Vector256<ulong>.Zero;
            var acc1 = Vector256<ulong>.Zero;
            var acc2 = Vector256<ulong>.Zero;
            var acc3 = Vector256<ulong>.Zero;
            ulong* q = (ulong*)p;
            long i = 0;
            for (; i + 4 <= n; i += 4)
            {
                acc0 ^= Vector256.Load(q + i * 4);
                acc1 ^= Vector256.Load(q + i * 4 + 4);
                acc2 ^= Vector256.Load(q + i * 4 + 8);
                acc3 ^= Vector256.Load(q + i * 4 + 12);
            }
            var acc = acc0 ^ acc1 ^ acc2 ^ acc3;
            Interlocked.Add(ref _sink, (long)acc.GetElement(0));
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private static unsafe void WriteSlice(byte* p, long len)
        {
            long n = len / 32;
            var v = Vector256.Create(0x5A5A5A5A5A5A5A5AUL);
            ulong* q = (ulong*)p;
            if (Avx.IsSupported)
            {
                // zapis z pominięciem pamięci podręcznej (non-temporal) - tak mierzy się czystą przepustowość zapisu
                var f = v.AsDouble();
                for (long i = 0; i < n; i++) Avx.StoreAlignedNonTemporal((double*)(q + i * 4), f);
                Sse.StoreFence();
            }
            else
            {
                for (long i = 0; i < n; i++) Vector256.Store(v, q + i * 4);
            }
        }

        /// <summary>
        /// Opóźnienie: skoki po linii pamięci (64 B) w losowej kolejności tworzącej jeden cykl (algorytm Sattolo),
        /// więc procesor nie może przewidzieć następnego adresu.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        private static unsafe double Latency(byte* buf, long bytes, CancellationToken ct)
        {
            long lines = bytes / 64;
            if (lines > int.MaxValue) lines = int.MaxValue;
            int n = (int)lines;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            var rng = new Random(12345);
            for (int i = n - 1; i > 0; i--)
            {
                int j = rng.Next(i);
                (order[i], order[j]) = (order[j], order[i]);
            }
            // order[] jest permutacją z jednym cyklem; węzeł order[k] wskazuje na order[k+1]
            for (int k = 0; k < n; k++)
            {
                long from = order[k], to = order[(k + 1) % n];
                *(long*)(buf + from * 64) = to * 64;
            }
            ct.ThrowIfCancellationRequested();

            long pos = 0;
            for (int i = 0; i < 1_000_000; i++) pos = *(long*)(buf + pos); // rozgrzewka
            double best = double.MaxValue;
            const int steps = 4_000_000;
            for (int run = 0; run < 3; run++)
            {
                ct.ThrowIfCancellationRequested();
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < steps; i++) pos = *(long*)(buf + pos);
                best = Math.Min(best, sw.Elapsed.TotalMilliseconds * 1e6 / steps);
            }
            Interlocked.Add(ref _sink, pos);
            return best;
        }
    }
}
