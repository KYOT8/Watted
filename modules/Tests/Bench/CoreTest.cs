using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Watted.Core;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Test każdego rdzenia osobno: ten sam zestaw obliczeń (liczby całkowite i FPU/AVX) przypięty kolejno do
    /// każdego rdzenia fizycznego. Pokazuje wolniejsze rdzenie (np. rdzenie E w procesorach hybrydowych albo
    /// rdzeń, który nie trzyma taktowania) i - co ważniejsze - błędy obliczeń na jednym rdzeniu, których test
    /// wszystkich rdzeni naraz potrafi nie złapać (typowe przy zbyt agresywnym undervoltingu / Curve Optimizer).
    /// </summary>
    public static class CoreTest
    {
        public sealed class Core
        {
            /// <summary>Kolejny numer rdzenia fizycznego (od 0).</summary>
            public int Index { get; init; }
            public ushort Group { get; init; }
            /// <summary>Jeden procesor logiczny tego rdzenia (bit w grupie).</summary>
            public ulong Mask { get; init; }
            /// <summary>Wyższa = wydajniejszy rdzeń (P); wszystkie równe = procesor bez rdzeni hybrydowych.</summary>
            public byte EfficiencyClass { get; init; }
            /// <summary>Rdzeń ma dwa wątki (SMT / Hyper-Threading).</summary>
            public bool Smt { get; init; }
        }

        public sealed class Result
        {
            public Core Core { get; init; } = new();
            /// <summary>Miliony operacji całkowitych na sekundę.</summary>
            public double IntMops { get; set; }
            /// <summary>GFLOPS (FP64).</summary>
            public double FpuGflops { get; set; }
            /// <summary>Wyniki niezgodne z wzorcem (błąd obliczeń).</summary>
            public long Errors { get; set; }
            /// <summary>Wynik łączny: średnia geometryczna obu zadań.</summary>
            public double Score => IntMops > 0 && FpuGflops > 0 ? Math.Sqrt(IntMops * FpuGflops) : 0;
        }

        internal const int IntegerIterations = 2_000_000;
        internal const int FpuIterations = 400_000;

        // ------------------------------------------------------------------ rdzenie

        /// <summary>Rdzenie fizyczne w kolejności Windows. Bez informacji z systemu - każdy procesor logiczny jako rdzeń.</summary>
        public static List<Core> Cores()
        {
            var list = new List<Core>();
            try { list = ReadTopology(); }
            catch (Exception ex) { Log.Write("Core topology", ex); }
            if (list.Count == 0)
            {
                int n = Math.Min(Environment.ProcessorCount, 64);
                for (int i = 0; i < n; i++) list.Add(new Core { Index = i, Group = 0, Mask = 1UL << i });
            }
            return list;
        }

        /// <summary>Czy procesor ma rdzenie różnej klasy (P i E).</summary>
        public static bool IsHybrid(IReadOnlyList<Core> cores) => cores.Select(c => c.EfficiencyClass).Distinct().Count() > 1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);

        private static List<Core> ReadTopology()
        {
            var list = new List<Core>();
            if (!OperatingSystem.IsWindows()) return list;
            uint len = 0;
            GetLogicalProcessorInformationEx(0 /* RelationProcessorCore */, IntPtr.Zero, ref len);
            if (len == 0) return list;
            IntPtr buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(0, buf, ref len)) return list;
                var bytes = new byte[len];
                Marshal.Copy(buf, bytes, 0, (int)len);
                return ParseTopology(bytes);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        /// <summary>
        /// SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX (RelationProcessorCore): Relationship(4), Size(4),
        /// PROCESSOR_RELATIONSHIP: Flags(1), EfficiencyClass(1), Reserved(20), GroupCount(2), GroupMask[] po 16 B
        /// (Mask 8, Group 2, Reserved 6). Publiczne dla testów.
        /// </summary>
        public static List<Core> ParseTopology(byte[] bytes)
        {
            var list = new List<Core>();
            int off = 0;
            while (off + 48 <= bytes.Length)
            {
                int rel = BitConverter.ToInt32(bytes, off);
                int size = BitConverter.ToInt32(bytes, off + 4);
                if (size <= 0) break;
                if (rel == 0)
                {
                    byte flags = bytes[off + 8];
                    byte eff = bytes[off + 9];
                    ushort groups = BitConverter.ToUInt16(bytes, off + 30);
                    if (groups >= 1)
                    {
                        ulong mask = BitConverter.ToUInt64(bytes, off + 32);
                        ushort group = BitConverter.ToUInt16(bytes, off + 40);
                        if (mask != 0)
                            list.Add(new Core
                            {
                                Index = list.Count,
                                Group = group,
                                Mask = mask & (~mask + 1),            // najmłodszy procesor logiczny rdzenia
                                EfficiencyClass = eff,
                                Smt = (flags & 1) != 0,                // LTP_PC_SMT
                            });
                    }
                }
                off += size;
            }
            return list;
        }

        // ------------------------------------------------------------------ przypięcie wątku

        [StructLayout(LayoutKind.Sequential)]
        private struct GroupAffinity
        {
            public UIntPtr Mask;
            public ushort Group;
            public ushort R1, R2, R3;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetThreadGroupAffinity(IntPtr thread, ref GroupAffinity affinity, out GroupAffinity previous);

        private static bool Pin(Core c)
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                var a = new GroupAffinity { Mask = (UIntPtr)c.Mask, Group = c.Group };
                return SetThreadGroupAffinity(GetCurrentThread(), ref a, out _);
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ test

        /// <summary>Wzorcowe wyniki (osiem porcji każdego zadania) - liczone dwa razy, muszą się zgadzać.</summary>
        public static (ulong[] Int, ulong[] Fpu)? References(Kernels.FpuMode mode)
        {
            var ints = new ulong[8];
            var fpus = new ulong[8];
            for (int seed = 0; seed < 8; seed++)
            {
                ulong a = Kernels.Integer(Seed(seed), IntegerIterations);
                ulong b = Kernels.Integer(Seed(seed), IntegerIterations);
                ulong x = Kernels.Fpu((ulong)seed, FpuIterations, mode);
                ulong y = Kernels.Fpu((ulong)seed, FpuIterations, mode);
                if (a != b || x != y) return null;   // procesor liczy niestabilnie już na starcie
                ints[seed] = a;
                fpus[seed] = x;
            }
            return (ints, fpus);
        }

        private static ulong Seed(int seed) => (ulong)seed * 0x1234567ul + 11;

        /// <summary>
        /// Jeden rdzeń: połowa czasu liczby całkowite, połowa FPU, każda porcja sprawdzana ze wzorcem.
        /// Wątek ma wyższy priorytet i pełną szybkość (bez EcoQoS), żeby wynik pokazywał możliwości rdzenia.
        /// </summary>
        public static Result RunCore(Core core, double seconds, Kernels.FpuMode mode, (ulong[] Int, ulong[] Fpu) refs, CancellationToken ct)
        {
            var r = new Result { Core = core };
            var t = new Thread(() =>
            {
                ThreadQos.FullSpeed();
                Pin(core);
                // rozgrzewka: rdzeń wychodzi z uśpienia i podnosi taktowanie
                Kernels.Integer(Seed(0), IntegerIterations / 4);

                double half = Math.Max(0.2, seconds / 2);
                var sw = Stopwatch.StartNew();
                long n = 0;
                while (sw.Elapsed.TotalSeconds < half && !ct.IsCancellationRequested)
                {
                    int seed = (int)(n++ & 7);
                    if (Kernels.Integer(Seed(seed), IntegerIterations) != refs.Int[seed]) r.Errors++;
                }
                double tInt = sw.Elapsed.TotalSeconds;
                r.IntMops = tInt > 0 ? n * (double)IntegerIterations * Kernels.IntegerOpsPerIteration / 1e6 / tInt : 0;

                sw.Restart();
                n = 0;
                while (sw.Elapsed.TotalSeconds < half && !ct.IsCancellationRequested)
                {
                    int seed = (int)(n++ & 7);
                    if (Kernels.Fpu((ulong)seed, FpuIterations, mode) != refs.Fpu[seed]) r.Errors++;
                }
                double tFpu = sw.Elapsed.TotalSeconds;
                r.FpuGflops = tFpu > 0 ? n * (double)FpuIterations * Kernels.FpuFlopsPerIteration(mode) / 1e9 / tFpu : 0;
            })
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "Watted.CoreTest." + core.Index,
            };
            t.Start();
            t.Join();
            ct.ThrowIfCancellationRequested();
            return r;
        }

        // ------------------------------------------------------------------ ocena

        public enum Verdict { Ok, Slow, Error }

        /// <summary>
        /// Ocena rdzenia: błąd obliczeń zawsze, "wolny" - wyraźnie (o 12 % i więcej) słabszy od najlepszego rdzenia
        /// tej samej klasy (rdzeni E nie porównujemy z rdzeniami P).
        /// </summary>
        public static Verdict Judge(Result r, IReadOnlyList<Result> all)
        {
            if (r.Errors > 0) return Verdict.Error;
            double best = all.Where(x => x.Core.EfficiencyClass == r.Core.EfficiencyClass && x.Errors == 0).Select(x => x.Score).DefaultIfEmpty(0).Max();
            return best > 0 && r.Score < best * 0.88 ? Verdict.Slow : Verdict.Ok;
        }
    }
}
