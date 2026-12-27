using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Test wydajności procesora: pięć różnych zadań, każde na jednym rdzeniu i na wszystkich naraz.
    /// Wyniki w prawdziwych jednostkach (MB/s, GFLOPS), bez umownych punktów.
    /// </summary>
    public static class CpuBench
    {
        public enum Test { Integer, Float, Aes, Sha, Compress }

        public static readonly Test[] All = { Test.Integer, Test.Float, Test.Aes, Test.Sha, Test.Compress };

        public sealed class Row
        {
            public Test Test { get; init; }
            public double Single { get; set; }
            public double Multi { get; set; }
        }

        public sealed class Result
        {
            public List<Row> Rows { get; } = new();
            /// <summary>Ile razy wszystkie wątki są szybsze od jednego (zadania czysto obliczeniowe).</summary>
            public double Scaling { get; set; }
            public int Threads { get; set; }
            public string Fpu { get; set; } = "";
        }

        /// <summary>Jednostka wyniku zadania.</summary>
        public static string Unit(Test t) => t switch
        {
            Test.Integer => "MOPS",
            Test.Float => "GFLOPS",
            _ => "MB/s",
        };

        /// <summary>
        /// Uruchamia wszystkie zadania. progress: (0..1, nazwa zadania). Przerwanie: OperationCanceledException.
        /// </summary>
        public static Result Run(Action<double, Test, bool>? progress, CancellationToken ct, double secondsPerRun = 2.0)
        {
            int threads = Math.Max(1, Environment.ProcessorCount);
            var result = new Result { Threads = threads, Fpu = Kernels.FpuName(Kernels.FpuMode.Auto) };
            int step = 0, steps = All.Length * 2;
            foreach (var t in All)
            {
                progress?.Invoke(step++ / (double)steps, t, false);
                double single = Measure(t, 1, secondsPerRun * 0.75, ct);
                progress?.Invoke(step++ / (double)steps, t, true);
                double multi = Measure(t, threads, secondsPerRun, ct);
                result.Rows.Add(new Row { Test = t, Single = single, Multi = multi });
            }
            progress?.Invoke(1, Test.Compress, true);
            result.Scaling = ScalingOf(result.Rows);
            return result;
        }

        /// <summary>Średnia geometryczna (wszystkie wątki / jeden) dla zadań czysto obliczeniowych: liczb całkowitych i FP64.</summary>
        public static double ScalingOf(IEnumerable<Row> rows)
        {
            double logSum = 0;
            int n = 0;
            foreach (var r in rows)
            {
                if (r.Test is not (Test.Integer or Test.Float) || r.Single <= 0 || r.Multi <= 0) continue;
                logSum += Math.Log(r.Multi / r.Single);
                n++;
            }
            return n == 0 ? 0 : Math.Exp(logSum / n);
        }

        /// <summary>Wynik zadania na n wątkach (w jednostkach <see cref="Unit"/>).</summary>
        public static double Measure(Test t, int threads, double seconds, CancellationToken ct)
        {
            var workers = new Thread[threads];
            var units = new double[threads * 8];
            var times = new double[threads * 8];
            using var start = new ManualResetEventSlim(false);
            for (int i = 0; i < threads; i++)
            {
                int id = i;
                workers[i] = new Thread(() =>
                {
                    ThreadQos.FullSpeed();
                    var job = CreateJob(t, id);
                    job(); // rozgrzewka (JIT, pamięć podręczna, takt procesora)
                    start.Wait();
                    var sw = Stopwatch.StartNew();
                    double done = 0;
                    while (sw.Elapsed.TotalSeconds < seconds && !ct.IsCancellationRequested) done += job();
                    units[id * 8] = done;
                    times[id * 8] = sw.Elapsed.TotalSeconds;
                })
                {
                    IsBackground = true,
                    // jeden wątek: wyższy priorytet, żeby Windows trzymał go na najszybszym rdzeniu (procesory hybrydowe);
                    // wiele wątków: niższy, żeby okno dalej reagowało
                    Priority = threads == 1 ? ThreadPriority.AboveNormal : ThreadPriority.BelowNormal,
                    Name = "Watted.Bench." + t + i,
                };
                workers[i].Start();
            }
            Thread.Sleep(50);
            start.Set();
            foreach (var w in workers) w.Join();
            ct.ThrowIfCancellationRequested();

            // suma szybkości wątków (każdy mierzy własny czas)
            double rate = 0;
            for (int i = 0; i < threads; i++)
                if (times[i * 8] > 0) rate += units[i * 8] / times[i * 8];
            return rate;
        }

        /// <summary>Jedna porcja pracy; zwraca wykonaną pracę w jednostkach wyniku (np. milion operacji, MB).</summary>
        private static Func<double> CreateJob(Test t, int id)
        {
            switch (t)
            {
                case Test.Integer:
                {
                    const int it = 1_000_000;
                    ulong seed = (ulong)id;
                    return () =>
                    {
                        seed = Kernels.Integer(seed, it);
                        return it * (double)Kernels.IntegerOpsPerIteration / 1e6;
                    };
                }
                case Test.Float:
                {
                    const int it = 250_000;
                    var mode = Kernels.BestFpu;
                    double flops = it * (double)Kernels.FpuFlopsPerIteration(mode) / 1e9;
                    ulong seed = (ulong)id;
                    return () =>
                    {
                        seed ^= Kernels.Fpu(seed & 7, it, mode);
                        return flops;
                    };
                }
                case Test.Aes:
                {
                    var key = new byte[32];
                    RandomNumberGenerator.Fill(key);
                    var aes = new AesGcm(key, 16);
                    var data = new byte[1 << 20];
                    RandomNumberGenerator.Fill(data);
                    var cipher = new byte[data.Length];
                    var tag = new byte[16];
                    var nonce = new byte[12];
                    long counter = 0;
                    return () =>
                    {
                        BitConverter.TryWriteBytes(nonce, ++counter);
                        aes.Encrypt(nonce, data, cipher, tag);
                        return data.Length / 1e6;
                    };
                }
                case Test.Sha:
                {
                    var data = new byte[1 << 20];
                    RandomNumberGenerator.Fill(data);
                    var hash = new byte[32];
                    return () =>
                    {
                        SHA256.HashData(data, hash);
                        data[0] ^= hash[0];
                        return data.Length / 1e6;
                    };
                }
                default:
                {
                    var data = CompressibleData(1 << 20, id);
                    var output = new MemoryStream(data.Length);
                    return () =>
                    {
                        output.SetLength(0);
                        using (var z = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
                            z.Write(data, 0, data.Length);
                        return data.Length / 1e6;
                    };
                }
            }
        }

        /// <summary>Dane do kompresji podobne do tekstu (słowa z powtórzeniami), stopień kompresji ok. 3:1.</summary>
        internal static byte[] CompressibleData(int size, int seed)
        {
            string[] words =
            {
                "watt", "power", "processor", "memory", "graphics", "battery", "the", "and", "of", "to", "in",
                "system", "windows", "temperature", "clock", "voltage", "fan", "disk", "network", "test",
                "performance", "stable", "load", "core", "thread", "cache", "result", "value", "time", "energy",
            };
            var rng = new Random(1234 + seed);
            var buf = new byte[size];
            int pos = 0;
            while (pos < size)
            {
                string w = rng.Next(8) == 0 ? rng.Next(100000).ToString() : words[rng.Next(words.Length)];
                for (int i = 0; i < w.Length && pos < size; i++) buf[pos++] = (byte)w[i];
                if (pos < size) buf[pos++] = (byte)(rng.Next(12) == 0 ? '\n' : ' ');
            }
            return buf;
        }
    }
}
