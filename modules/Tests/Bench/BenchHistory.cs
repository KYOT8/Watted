using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Watted.Core;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Poprzednie i najlepsze wyniki testów wydajności (%AppData%\Watted\benchmarks.json),
    /// żeby było z czym porównać nowy wynik. Klucz kończący się na ".lat" = mniej znaczy lepiej (opóźnienie).
    /// </summary>
    public static class BenchHistory
    {
        private sealed class Data
        {
            public Dictionary<string, double> Last { get; set; } = new();
            public Dictionary<string, double> Best { get; set; } = new();
        }

        private static readonly object Gate = new();
        private static Data? _data;

        private static string FilePath => Path.Combine(Log.Folder, "benchmarks.json");

        private static Data Load()
        {
            if (_data != null) return _data;
            try
            {
                if (File.Exists(FilePath))
                    _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(FilePath));
            }
            catch (Exception ex) { Log.Write("Bench history load", ex); }
            _data ??= new Data();
            return _data;
        }

        public static bool LowerIsBetter(string key) => key.EndsWith(".lat", StringComparison.Ordinal);

        /// <summary>Poprzedni i najlepszy wynik (przed zapisaniem nowego).</summary>
        public static (double? Last, double? Best) Get(string key)
        {
            lock (Gate)
            {
                var d = Load();
                return (d.Last.TryGetValue(key, out var l) ? l : null, d.Best.TryGetValue(key, out var b) ? b : null);
            }
        }

        public static void Record(IEnumerable<KeyValuePair<string, double>> values)
        {
            lock (Gate)
            {
                var d = Load();
                foreach (var (key, v) in values)
                {
                    if (!(v > 0) || double.IsInfinity(v)) continue;
                    d.Last[key] = v;
                    bool better = !d.Best.TryGetValue(key, out var best) || (LowerIsBetter(key) ? v < best : v > best);
                    if (better) d.Best[key] = v;
                }
                try
                {
                    Directory.CreateDirectory(Log.Folder);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
                }
                catch (Exception ex) { Log.Write("Bench history save", ex); }
            }
        }

        /// <summary>Usuwa zapisane wyniki (np. przy resecie ustawień).</summary>
        public static void Clear()
        {
            lock (Gate)
            {
                _data = new Data();
                try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
            }
        }

        /// <summary>Bezpieczny fragment klucza (np. nazwa karty, litera dysku).</summary>
        public static string KeyPart(string s)
        {
            var chars = s.ToLowerInvariant().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (!char.IsLetterOrDigit(chars[i])) chars[i] = '_';
            return new string(chars).Trim('_');
        }
    }
}
