using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Obliczenia używane przez test stabilności i benchmark procesora.
    /// Każde jest w pełni deterministyczne: te same dane wejściowe dają zawsze ten sam wynik,
    /// więc inny wynik na którymś rdzeniu oznacza błąd sprzętu (niestabilne podkręcenie, za niskie napięcie, przegrzanie).
    /// </summary>
    public static class Kernels
    {
        // ------------------------------------------------------------------ liczby całkowite

        /// <summary>Operacje na jedną iterację <see cref="Integer"/> (4 niezależne ciągi po 5 operacji).</summary>
        public const int IntegerOpsPerIteration = 20;

        /// <summary>Mnożenia, przesunięcia, obroty bitów i dodawania na czterech niezależnych ciągach (pełne użycie ALU).</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static ulong Integer(ulong seed, int iterations)
        {
            ulong a = seed ^ 0x9E3779B97F4A7C15UL;
            ulong b = seed * 0xBF58476D1CE4E5B9UL + 1;
            ulong c = ~seed;
            ulong d = seed + 0x94D049BB133111EBUL;
            for (int i = 0; i < iterations; i++)
            {
                a = BitOperations.RotateLeft((a ^ (a >> 31)) * 0xBF58476D1CE4E5B9UL, 23) + 0x632BE59BD9B4E019UL;
                b = BitOperations.RotateLeft((b ^ (b >> 29)) * 0x94D049BB133111EBUL, 17) + 0x8CB92BA72F3D8DD7UL;
                c = BitOperations.RotateLeft((c ^ (c >> 27)) * 0xD6E8FEB86659FD93UL, 31) + 0x9E3779B97F4A7C15UL;
                d = BitOperations.RotateLeft((d ^ (d >> 33)) * 0xFF51AFD7ED558CCDUL, 11) + 0xC4CEB9FE1A85EC53UL;
            }
            return a ^ BitOperations.RotateLeft(b, 16) ^ BitOperations.RotateLeft(c, 32) ^ BitOperations.RotateLeft(d, 48);
        }

        // ------------------------------------------------------------------ zmiennoprzecinkowe (FPU / AVX)

        public enum FpuMode { Auto, Avx512, Avx2, Portable }

        /// <summary>Najszybsza dostępna ścieżka (AVX-512 grzeje najbardziej, jak w Prime95).</summary>
        public static FpuMode BestFpu =>
            Avx512F.IsSupported ? FpuMode.Avx512 :
            Fma.IsSupported && Avx.IsSupported ? FpuMode.Avx2 :
            FpuMode.Portable;

        public static string FpuName(FpuMode m) => (m == FpuMode.Auto ? BestFpu : m) switch
        {
            FpuMode.Avx512 => "AVX-512",
            FpuMode.Avx2 => "AVX2 + FMA",
            _ => Vector.IsHardwareAccelerated ? "SSE2" : "x87",
        };

        // obrót wektora o mały kąt: wartości ciągle się zmieniają (bity "migają"), a moduł zostaje ~1
        private const double RotC = 0.99999950000004166667; // cos(0.001)
        private const double RotS = 0.00099999983333334167; // sin(0.001)

        /// <summary>Operacje zmiennoprzecinkowe (FP64) na iterację dla danej ścieżki.</summary>
        public static long FpuFlopsPerIteration(FpuMode m) => (m == FpuMode.Auto ? BestFpu : m) switch
        {
            FpuMode.Avx512 => 8L * 6 * 8,  // 8 par wektorów × (2 mnożenia + 2 FMA = 6 flop) × 8 liczb
            FpuMode.Avx2 => 5L * 6 * 4,    // 5 par × 6 flop × 4 liczby
            _ => 4L * 6 * Vector<double>.Count,
        };

        public static ulong Fpu(ulong seed, int iterations, FpuMode mode = FpuMode.Auto)
        {
            if (mode == FpuMode.Auto) mode = BestFpu;
            if (mode == FpuMode.Avx512 && Avx512F.IsSupported) return FpuAvx512(seed, iterations);
            if (mode == FpuMode.Avx2 && Fma.IsSupported && Avx.IsSupported) return FpuAvx2(seed, iterations);
            return FpuPortable(seed, iterations);
        }

        private static double Start(ulong seed, int k) => 1.0 + (seed & 7) * 0.125 + k * 0.0625;

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        private static ulong FpuAvx512(ulong seed, int iterations)
        {
            var c = Vector512.Create(RotC);
            var s = Vector512.Create(RotS);
            var off = Vector512.Create(0.0, 0.01, 0.02, 0.03, 0.04, 0.05, 0.06, 0.07);
            var x0 = Vector512.Create(Start(seed, 0)) + off; var y0 = Vector512.Create(0.5) - off;
            var x1 = Vector512.Create(Start(seed, 1)) + off; var y1 = Vector512.Create(0.4) - off;
            var x2 = Vector512.Create(Start(seed, 2)) + off; var y2 = Vector512.Create(0.3) - off;
            var x3 = Vector512.Create(Start(seed, 3)) + off; var y3 = Vector512.Create(0.2) - off;
            var x4 = Vector512.Create(Start(seed, 4)) + off; var y4 = Vector512.Create(0.1) - off;
            var x5 = Vector512.Create(Start(seed, 5)) + off; var y5 = Vector512.Create(-0.1) - off;
            var x6 = Vector512.Create(Start(seed, 6)) + off; var y6 = Vector512.Create(-0.2) - off;
            var x7 = Vector512.Create(Start(seed, 7)) + off; var y7 = Vector512.Create(-0.3) - off;
            for (int i = 0; i < iterations; i++)
            {
                var n0 = Avx512F.FusedMultiplySubtract(x0, c, y0 * s); y0 = Avx512F.FusedMultiplyAdd(x0, s, y0 * c); x0 = n0;
                var n1 = Avx512F.FusedMultiplySubtract(x1, c, y1 * s); y1 = Avx512F.FusedMultiplyAdd(x1, s, y1 * c); x1 = n1;
                var n2 = Avx512F.FusedMultiplySubtract(x2, c, y2 * s); y2 = Avx512F.FusedMultiplyAdd(x2, s, y2 * c); x2 = n2;
                var n3 = Avx512F.FusedMultiplySubtract(x3, c, y3 * s); y3 = Avx512F.FusedMultiplyAdd(x3, s, y3 * c); x3 = n3;
                var n4 = Avx512F.FusedMultiplySubtract(x4, c, y4 * s); y4 = Avx512F.FusedMultiplyAdd(x4, s, y4 * c); x4 = n4;
                var n5 = Avx512F.FusedMultiplySubtract(x5, c, y5 * s); y5 = Avx512F.FusedMultiplyAdd(x5, s, y5 * c); x5 = n5;
                var n6 = Avx512F.FusedMultiplySubtract(x6, c, y6 * s); y6 = Avx512F.FusedMultiplyAdd(x6, s, y6 * c); x6 = n6;
                var n7 = Avx512F.FusedMultiplySubtract(x7, c, y7 * s); y7 = Avx512F.FusedMultiplyAdd(x7, s, y7 * c); x7 = n7;
            }
            ulong h = 0;
            h = Fold(h, x0.AsUInt64()); h = Fold(h, y0.AsUInt64());
            h = Fold(h, x1.AsUInt64()); h = Fold(h, y1.AsUInt64());
            h = Fold(h, x2.AsUInt64()); h = Fold(h, y2.AsUInt64());
            h = Fold(h, x3.AsUInt64()); h = Fold(h, y3.AsUInt64());
            h = Fold(h, x4.AsUInt64()); h = Fold(h, y4.AsUInt64());
            h = Fold(h, x5.AsUInt64()); h = Fold(h, y5.AsUInt64());
            h = Fold(h, x6.AsUInt64()); h = Fold(h, y6.AsUInt64());
            h = Fold(h, x7.AsUInt64()); h = Fold(h, y7.AsUInt64());
            return h;
        }

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        private static ulong FpuAvx2(ulong seed, int iterations)
        {
            var c = Vector256.Create(RotC);
            var s = Vector256.Create(RotS);
            var off = Vector256.Create(0.0, 0.01, 0.02, 0.03);
            var x0 = Vector256.Create(Start(seed, 0)) + off; var y0 = Vector256.Create(0.5) - off;
            var x1 = Vector256.Create(Start(seed, 1)) + off; var y1 = Vector256.Create(0.4) - off;
            var x2 = Vector256.Create(Start(seed, 2)) + off; var y2 = Vector256.Create(0.3) - off;
            var x3 = Vector256.Create(Start(seed, 3)) + off; var y3 = Vector256.Create(0.2) - off;
            var x4 = Vector256.Create(Start(seed, 4)) + off; var y4 = Vector256.Create(0.1) - off;
            for (int i = 0; i < iterations; i++)
            {
                var n0 = Fma.MultiplySubtract(x0, c, y0 * s); y0 = Fma.MultiplyAdd(x0, s, y0 * c); x0 = n0;
                var n1 = Fma.MultiplySubtract(x1, c, y1 * s); y1 = Fma.MultiplyAdd(x1, s, y1 * c); x1 = n1;
                var n2 = Fma.MultiplySubtract(x2, c, y2 * s); y2 = Fma.MultiplyAdd(x2, s, y2 * c); x2 = n2;
                var n3 = Fma.MultiplySubtract(x3, c, y3 * s); y3 = Fma.MultiplyAdd(x3, s, y3 * c); x3 = n3;
                var n4 = Fma.MultiplySubtract(x4, c, y4 * s); y4 = Fma.MultiplyAdd(x4, s, y4 * c); x4 = n4;
            }
            ulong h = 0;
            h = Fold(h, x0.AsUInt64()); h = Fold(h, y0.AsUInt64());
            h = Fold(h, x1.AsUInt64()); h = Fold(h, y1.AsUInt64());
            h = Fold(h, x2.AsUInt64()); h = Fold(h, y2.AsUInt64());
            h = Fold(h, x3.AsUInt64()); h = Fold(h, y3.AsUInt64());
            h = Fold(h, x4.AsUInt64()); h = Fold(h, y4.AsUInt64());
            return h;
        }

        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
        private static ulong FpuPortable(ulong seed, int iterations)
        {
            var c = new Vector<double>(RotC);
            var s = new Vector<double>(RotS);
            var x0 = new Vector<double>(Start(seed, 0)); var y0 = new Vector<double>(0.5);
            var x1 = new Vector<double>(Start(seed, 1)); var y1 = new Vector<double>(0.4);
            var x2 = new Vector<double>(Start(seed, 2)); var y2 = new Vector<double>(0.3);
            var x3 = new Vector<double>(Start(seed, 3)); var y3 = new Vector<double>(0.2);
            for (int i = 0; i < iterations; i++)
            {
                var n0 = x0 * c - y0 * s; y0 = x0 * s + y0 * c; x0 = n0;
                var n1 = x1 * c - y1 * s; y1 = x1 * s + y1 * c; x1 = n1;
                var n2 = x2 * c - y2 * s; y2 = x2 * s + y2 * c; x2 = n2;
                var n3 = x3 * c - y3 * s; y3 = x3 * s + y3 * c; x3 = n3;
            }
            ulong h = 0;
            foreach (var v in new[] { x0, y0, x1, y1, x2, y2, x3, y3 })
                for (int k = 0; k < Vector<double>.Count; k++)
                    h = BitOperations.RotateLeft(h, 7) ^ BitConverter.DoubleToUInt64Bits(v[k]);
            return h;
        }

        private static ulong Fold(ulong h, Vector512<ulong> v)
        {
            for (int k = 0; k < Vector512<ulong>.Count; k++) h = BitOperations.RotateLeft(h, 7) ^ v.GetElement(k);
            return h;
        }

        private static ulong Fold(ulong h, Vector256<ulong> v)
        {
            for (int k = 0; k < Vector256<ulong>.Count; k++) h = BitOperations.RotateLeft(h, 7) ^ v.GetElement(k);
            return h;
        }

        // ------------------------------------------------------------------ pamięć podręczna

        /// <summary>Rozmiar bufora testu pamięci podręcznej (mieści się w L2 każdego współczesnego procesora).</summary>
        public const int CacheWords = 32 * 1024; // 256 KB

        /// <summary>
        /// Dwa przeplatane "spacery" po buforze: losowe odczyty i zapisy zależne od poprzednich wartości.
        /// Bufor jest wypełniany od nowa, więc wynik zależy tylko od ziarna.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static ulong Cache(ulong[] buf, ulong seed, int steps)
        {
            int mask = buf.Length - 1;
            for (int i = 0; i < buf.Length; i++) buf[i] = Mix((ulong)i ^ seed);
            ulong s1 = seed | 1, s2 = ~seed | 1;
            for (int i = 0; i < steps; i++)
            {
                int i1 = (int)(s1 >> 40) & mask;
                ulong v1 = BitOperations.RotateLeft(buf[i1] ^ s1, 13) * 0x9E3779B97F4A7C15UL + (ulong)i;
                buf[i1] = v1;
                s1 = s1 * 6364136223846793005UL + v1;

                int i2 = (int)(s2 >> 40) & mask;
                ulong v2 = BitOperations.RotateLeft(buf[i2] ^ s2, 29) * 0xBF58476D1CE4E5B9UL + (ulong)i;
                buf[i2] = v2;
                s2 = s2 * 3935559000370003845UL + v2;
            }
            return s1 ^ BitOperations.RotateLeft(s2, 32) ^ buf[(int)(s1 >> 40) & mask];
        }

        /// <summary>splitmix64 - szybkie, dobre mieszanie bitów.</summary>
        public static ulong Mix(ulong z)
        {
            z += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        // ------------------------------------------------------------------ pamięć RAM

        /// <summary>Wzór zapisywany w pamięci: zależy od adresu słowa i numeru przebiegu (wykrywa błędy adresowania i "przekłamane" bity).</summary>
        public const ulong PatternK = 0x9E3779B97F4A7C15UL;

        /// <summary>
        /// Zapisuje wzór albo sprawdza go (verify). Zwraca liczbę błędnych słów (przy zapisie 0).
        /// count musi być wielokrotnością 4.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public static unsafe long Pattern(ulong* p, long count, ulong firstIndex, ulong seed, bool verify)
        {
            var seedV = Vector256.Create(seed);
            var cur = Vector256.Create(firstIndex * PatternK, (firstIndex + 1) * PatternK, (firstIndex + 2) * PatternK, (firstIndex + 3) * PatternK);
            var step = Vector256.Create(unchecked(4 * PatternK));
            long bad = 0;
            long n = count & ~3L;
            if (!verify)
            {
                for (long i = 0; i < n; i += 4)
                {
                    Vector256.Store(cur ^ seedV, p + i);
                    cur += step;
                }
                return 0;
            }
            for (long i = 0; i < n; i += 4)
            {
                var want = cur ^ seedV;
                var got = Vector256.Load(p + i);
                if (!Vector256.EqualsAll(got, want))
                {
                    for (int k = 0; k < 4; k++)
                        if (got.GetElement(k) != want.GetElement(k)) bad++;
                }
                cur += step;
            }
            return bad;
        }
    }
}
