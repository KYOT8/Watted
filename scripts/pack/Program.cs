using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Watted.Setup.Engine;

/// <summary>
/// Pakowanie plików do instalatora:
///   pack --out build\payload.bin --version 3.5.0 [--pawnio-version 2.2.0.0] [--no-lzms]
///        --dir core build\publish
///        --file core LICENSE.txt LICENSE
///        --file tests modules\Watted.Module.Tests.dll build\modules\Watted.Module.Tests.dll
/// --dir dodaje cały folder (ścieżki względne), --file jeden plik: część, ścieżka w programie, plik źródłowy.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            string? output = null, version = null, pawn = "";
            var sources = new List<Payload.Source>();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("Missing value after " + a);
                switch (a)
                {
                    case "--out": output = Next(); break;
                    case "--version": version = Next(); break;
                    case "--pawnio-version": pawn = Next(); break;
                    case "--no-lzms": Codec.AllowLzms = false; break;
                    case "--dir":
                    {
                        string comp = Next().ToLowerInvariant(), dir = Path.GetFullPath(Next());
                        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                            sources.Add(new Payload.Source { Component = comp, Path = Path.GetRelativePath(dir, f).Replace('/', '\\'), File = f });
                        break;
                    }
                    case "--file":
                    {
                        string comp = Next().ToLowerInvariant(), rel = Next(), src = Path.GetFullPath(Next());
                        sources.Add(new Payload.Source { Component = comp, Path = rel, File = src });
                        break;
                    }
                    default: throw new ArgumentException("Unknown argument " + a);
                }
            }
            if (output == null || version == null || sources.Count == 0) throw new ArgumentException("Usage: pack --out FILE --version X --dir COMP DIR --file COMP PATH SRC");
            var dup = sources.GroupBy(s => s.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) throw new ArgumentException("Duplicate path in payload: " + dup.Key);

            Console.WriteLine($"LZMS (Windows): {(Codec.AllowLzms && WinCompression.IsAvailable ? "yes" : "no - Deflate")}");
            var sw = Stopwatch.StartNew();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            string tmp = output + ".tmp";
            using (var fs = File.Create(tmp))
                Payload.Write(fs, version, pawn, sources, Console.WriteLine);

            // sprawdzenie: odczyt nagłówka i rozpakowanie wszystkiego z powrotem
            using (var fs = File.OpenRead(tmp))
            {
                var p = Payload.Open(fs);
                foreach (var e in p.Entries) p.Extract(e, Stream.Null, null, default);
                Console.WriteLine($"Verified {p.Entries.Count} files");
            }
            if (File.Exists(output)) File.Delete(output);
            File.Move(tmp, output);
            long raw = sources.Sum(s => new FileInfo(s.File).Length), packed = new FileInfo(output).Length;
            Console.WriteLine($"{output}: {raw / 1048576.0:0.0} MB -> {packed / 1048576.0:0.0} MB in {sw.Elapsed.TotalSeconds:0.0} s");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("pack: " + ex.Message);
            return 1;
        }
    }
}
