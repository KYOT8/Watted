using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Watted.Module.Tests.Bench
{
    /// <summary>
    /// Dane do porównań "na tle innych" - tylko takie, które mają oparcie poza Watted:
    /// karty graficzne - szczytowa moc FP32 i przepustowość pamięci podawane przez producentów,
    /// pamięć RAM - teoretyczna przepustowość wynikająca ze standardu DDR,
    /// dyski - typowe wartości klas (jak na pudełkach i w CrystalDiskMark).
    /// </summary>
    public static class References
    {
        // ------------------------------------------------------------------ karty graficzne

        /// <param name="Tflops">FP32 przy taktowaniu boost (dane producenta).</param>
        /// <param name="DualIssue">Liczone z podwójnym wydawaniem instrukcji (RDNA 3/4) - realnie osiągalne zwykle dużo mniej.</param>
        public sealed record Gpu(string Name, string Key, double Tflops, double BandwidthGBs, bool DualIssue = false, bool Integrated = false);

        public static readonly Gpu[] Gpus =
        {
            // NVIDIA
            new("GTX 1060 6 GB", "gtx 1060", 4.375, 192),
            new("GTX 1070", "gtx 1070", 6.463, 256),
            new("GTX 1080", "gtx 1080", 8.873, 320),
            new("GTX 1080 Ti", "gtx 1080 ti", 11.34, 484),
            new("GTX 1650", "gtx 1650", 2.984, 128),
            new("GTX 1660 Super", "gtx 1660 super", 5.027, 336),
            new("RTX 2060", "rtx 2060", 6.451, 336),
            new("RTX 2070 Super", "rtx 2070 super", 9.062, 448),
            new("RTX 2080 Ti", "rtx 2080 ti", 13.45, 616),
            new("RTX 3050", "rtx 3050", 9.098, 224),
            new("RTX 3060", "rtx 3060", 12.74, 360),
            new("RTX 3060 Ti", "rtx 3060 ti", 16.20, 448),
            new("RTX 3070", "rtx 3070", 20.31, 448),
            new("RTX 3070 Ti", "rtx 3070 ti", 21.75, 608),
            new("RTX 3080", "rtx 3080", 29.77, 760),
            new("RTX 3090", "rtx 3090", 35.58, 936),
            new("RTX 4060", "rtx 4060", 15.11, 272),
            new("RTX 4060 Ti", "rtx 4060 ti", 22.06, 288),
            new("RTX 4070", "rtx 4070", 29.15, 504),
            new("RTX 4070 Super", "rtx 4070 super", 35.48, 504),
            new("RTX 4070 Ti", "rtx 4070 ti", 40.09, 504),
            new("RTX 4070 Ti Super", "rtx 4070 ti super", 44.10, 672),
            new("RTX 4080", "rtx 4080", 48.74, 717),
            new("RTX 4080 Super", "rtx 4080 super", 52.22, 736),
            new("RTX 4090", "rtx 4090", 82.58, 1008),
            new("RTX 5060 Ti", "rtx 5060 ti", 23.70, 448),
            new("RTX 5070", "rtx 5070", 30.87, 672),
            new("RTX 5070 Ti", "rtx 5070 ti", 43.94, 896),
            new("RTX 5080", "rtx 5080", 56.28, 960),
            new("RTX 5090", "rtx 5090", 104.8, 1792),
            // AMD
            new("RX 580", "rx 580", 6.175, 256),
            new("RX 5600 XT", "rx 5600 xt", 7.188, 288),
            new("RX 5700 XT", "rx 5700 xt", 9.754, 448),
            new("RX 6600", "rx 6600", 8.928, 224),
            new("RX 6600 XT", "rx 6600 xt", 10.60, 256),
            new("RX 6650 XT", "rx 6650 xt", 10.79, 280),
            new("RX 6700 XT", "rx 6700 xt", 13.21, 384),
            new("RX 6750 XT", "rx 6750 xt", 13.31, 432),
            new("RX 6800", "rx 6800", 16.17, 512),
            new("RX 6800 XT", "rx 6800 xt", 20.74, 512),
            new("RX 6900 XT", "rx 6900 xt", 23.04, 512),
            new("RX 6950 XT", "rx 6950 xt", 23.65, 576),
            new("RX 7600", "rx 7600", 21.75, 288, DualIssue: true),
            new("RX 7700 XT", "rx 7700 xt", 35.17, 432, DualIssue: true),
            new("RX 7800 XT", "rx 7800 xt", 37.32, 624, DualIssue: true),
            new("RX 7900 GRE", "rx 7900 gre", 45.98, 576, DualIssue: true),
            new("RX 7900 XT", "rx 7900 xt", 51.48, 800, DualIssue: true),
            new("RX 7900 XTX", "rx 7900 xtx", 61.39, 960, DualIssue: true),
            new("RX 9070 XT", "rx 9070 xt", 48.66, 640, DualIssue: true),
            // Intel
            new("Arc A750", "arc a750", 17.20, 512),
            new("Arc A770", "arc a770", 19.66, 560),
            new("Arc B580", "arc b580", 13.67, 456),
            // zintegrowane (pamięć wspólna z procesorem - bez przepustowości)
            new("Radeon Vega 7", "radeon vega 7", 1.61, 0, Integrated: true),
            new("Iris Xe (96 EU)", "iris xe", 2.10, 0, Integrated: true),
            new("Radeon 680M", "radeon 680m", 3.38, 0, Integrated: true),
            new("Radeon 780M", "radeon 780m", 8.90, 0, DualIssue: true, Integrated: true),
        };

        /// <summary>Uproszczona nazwa do porównań: małe litery, bez (R)/(TM), producenta i zbędnych słów.</summary>
        public static string NormGpu(string name)
        {
            string s = name.ToLowerInvariant().Replace("(r)", " ").Replace("(tm)", " ").Replace("®", " ").Replace("™", " ");
            s = Regex.Replace(s, @"\b(nvidia|geforce|amd|ati|intel|graphics|series)\b", " ");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        /// <summary>Karta z listy dla nazwy z Windows (np. "AMD Radeon RX 6800 XT"). Wersje laptopowe pomijamy - mają inne parametry.</summary>
        public static Gpu? FindGpu(string adapterName)
        {
            if (string.IsNullOrWhiteSpace(adapterName)) return null;
            string n = " " + NormGpu(adapterName) + " ";
            if (n.Contains(" laptop") || n.Contains(" mobile") || n.Contains(" max-q")) return null;
            // najdłuższy klucz najpierw: "rx 6800 xt" przed "rx 6800", "rtx 4070 ti super" przed "rtx 4070"
            foreach (var g in Gpus.OrderByDescending(g => g.Key.Length))
                if (n.Contains(" " + g.Key + " ")) return g;
            return null;
        }

        /// <summary>Karty o podobnej mocy: kilka słabszych i kilka mocniejszych (bez Twojej; zintegrowane tylko na życzenie).</summary>
        public static List<Gpu> Neighbours(double tflops, Gpu? own, int below = 3, int above = 3, bool includeIntegrated = false)
        {
            var list = Gpus.Where(g => (includeIntegrated || !g.Integrated) && g != own).OrderBy(g => g.Tflops).ToList();
            var lower = list.Where(g => g.Tflops <= tflops).TakeLast(below).ToList();
            var upper = list.Where(g => g.Tflops > tflops).Take(above).ToList();
            // na krańcach listy dobieramy z drugiej strony, żeby zawsze było z czym porównać
            if (upper.Count < above) lower = list.Where(g => g.Tflops <= tflops).TakeLast(below + above - upper.Count).ToList();
            if (lower.Count < below) upper = list.Where(g => g.Tflops > tflops).Take(above + below - lower.Count).ToList();
            return lower.Concat(upper).ToList();
        }

        // ------------------------------------------------------------------ pamięć RAM

        public sealed record RamConfig(string Name, int Mts);

        public static readonly RamConfig[] RamLadder =
        {
            new("DDR4-2666", 2666),
            new("DDR4-3200", 3200),
            new("DDR4-3600", 3600),
            new("DDR5-4800", 4800),
            new("DDR5-5600", 5600),
            new("DDR5-6000", 6000),
            new("DDR5-6400", 6400),
        };

        /// <summary>Teoretyczna przepustowość (GB/s): MT/s × 8 bajtów (64 bity na kanał) × liczba kanałów.</summary>
        public static double RamTheoretical(int mts, int channels) => mts * 8.0 * channels / 1000.0;

        /// <summary>
        /// Liczba kanałów z liczby modułów: 1 moduł = 1 kanał, 2 lub 4 = 2 kanały (zwykłe płyty mają dwa).
        /// 0 = nie wiadomo (np. pamięć wlutowana w laptopie, której Windows nie opisuje).
        /// </summary>
        public static int GuessChannels(int modules) => modules switch
        {
            <= 0 => 0,
            1 => 1,
            _ => 2,
        };

        // ------------------------------------------------------------------ dyski

        public enum DiskClass { Hdd, SataSsd, Nvme3, Nvme4, Nvme5 }

        /// <param name="SeqReadMBs">Odczyt sekwencyjny (SEQ1M) - typowa wartość klasy, taką podają producenci.</param>
        /// <param name="Rnd4kReadMBs">Odczyt losowy 4 KiB z kolejką 1 (RND4K Q1T1) - typowo w CrystalDiskMark.</param>
        public sealed record Disk(DiskClass Class, double SeqReadMBs, double Rnd4kReadMBs);

        public static readonly Disk[] Disks =
        {
            new(DiskClass.Hdd, 200, 1.5),
            new(DiskClass.SataSsd, 550, 45),
            new(DiskClass.Nvme3, 3500, 60),
            new(DiskClass.Nvme4, 7000, 80),
            new(DiskClass.Nvme5, 12000, 90),
        };
    }
}
