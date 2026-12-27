using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Watted uruchomiony z "--gpu-worker": osobny proces do testów karty graficznej.
    /// Wyniki wypisuje na standardowe wyjście, po jednym wierszu: POLE|POLE|...
    ///
    ///   ADAPTER|indeks|MB pamięci karty|MB pamięci współdzielonej|producent|nazwa   (tryb list)
    ///   READY|nazwa                                                                (urządzenie gotowe)
    ///   RATE|gflops                                                                (stress, co sekundę)
    ///   CHECK|ok albo CHECK|fail                                                   (stress, kontrola wyniku)
    ///   RESULT|fp32|gflops, RESULT|fp64|gflops (-1 = brak), RESULT|mem|GB/s        (bench)
    ///   ERROR|opis
    ///   DONE
    /// </summary>
    public static class GpuWorker
    {
        public const string Argument = "--gpu-worker";

        private static TextWriter _out = TextWriter.Null;

        public static bool IsWorker(string[] args) => args.Length > 0 && args[0].Equals(Argument, StringComparison.OrdinalIgnoreCase);

        public static int Run(string[] args)
        {
            _out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            string mode = args.Length > 1 ? args[1].ToLowerInvariant() : "list";
            int adapter = IntArg(args, "--adapter=", 0);
            int seconds = IntArg(args, "--seconds=", 0);
            int parent = IntArg(args, "--parent=", 0);
            WatchParent(parent);

            try
            {
                switch (mode)
                {
                    case "list":
                        foreach (var a in GpuCompute.ListAdapters())
                            Line("ADAPTER", a.Index.ToString(CultureInfo.InvariantCulture), (a.DedicatedBytes >> 20).ToString(CultureInfo.InvariantCulture),
                                 (a.SharedBytes >> 20).ToString(CultureInfo.InvariantCulture), a.VendorId.ToString(CultureInfo.InvariantCulture), a.Name);
                        break;

                    case "bench":
                    {
                        using var g = GpuCompute.Create(adapter);
                        Line("READY", g.Adapter.Name);
                        Line("RESULT", "fp32", Num(g.BenchFp32()));
                        Line("RESULT", "fp64", Num(g.SupportsDoubles ? g.BenchFp64() : -1));
                        Line("RESULT", "mem", Num(g.BenchMemory()));
                        break;
                    }

                    case "stress":
                    {
                        using var g = GpuCompute.Create(adapter);
                        Line("READY", g.Adapter.Name);
                        var sw = Stopwatch.StartNew();
                        g.Stress(() => seconds > 0 && sw.Elapsed.TotalSeconds >= seconds,
                                 rate => Line("RATE", Num(rate)),
                                 ok => Line("CHECK", ok ? "ok" : "fail"));
                        break;
                    }

                    default:
                        Line("ERROR", "unknown mode " + mode);
                        return 2;
                }
                Line("DONE");
                return 0;
            }
            catch (Exception ex)
            {
                Line("ERROR", ex is GpuException ? ex.Message : ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        private static void Line(params string[] fields)
        {
            try
            {
                _out.WriteLine(string.Join("|", fields.Select(f => (f ?? "").Replace('|', '/').Replace('\r', ' ').Replace('\n', ' '))));
            }
            catch { /* rodzic zamknął potok - i tak zaraz kończymy */ }
        }

        private static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        private static int IntArg(string[] args, string prefix, int fallback)
        {
            var a = args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return a != null && int.TryParse(a[prefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
        }

        /// <summary>Gdy Watted się zamknie (albo przestanie działać), proces testu też się kończy.</summary>
        private static void WatchParent(int pid)
        {
            if (pid <= 0) return;
            Process? p;
            try { p = Process.GetProcessById(pid); }
            catch { Environment.Exit(3); return; }
            var t = new Thread(() =>
            {
                try { p.WaitForExit(); } catch { }
                Environment.Exit(3);
            }) { IsBackground = true, Name = "Watted.GpuWorker.Parent" };
            t.Start();
        }
    }
}
