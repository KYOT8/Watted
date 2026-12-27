using System;

namespace Watted.Core
{
    /// <summary>Główny kolor okładki, dobrany tak, żeby pasek było na niej dobrze widać. Czarno-biała okładka nie ma koloru (null).</summary>
    public static class CoverColor
    {
        private const int Bins = 24;

        /// <param name="bgra">Piksele 32-bitowe (B, G, R, A).</param>
        /// <param name="light">Jasne tło paska - kolor ma być ciemniejszy.</param>
        public static (byte R, byte G, byte B)? Pick(byte[] bgra, bool light)
        {
            var weight = new double[Bins];
            var hue = new double[Bins];
            var sat = new double[Bins];
            int count = bgra.Length / 4;
            if (count == 0) return null;
            for (int i = 0; i + 3 < bgra.Length; i += 4)
            {
                if (bgra[i + 3] < 128) continue;
                var (h, s, v) = ToHsv(bgra[i + 2], bgra[i + 1], bgra[i]);
                if (s < 0.22 || v < 0.16) continue;
                double w = s * s * v;
                int b = (int)(h / 360 * Bins) % Bins;
                weight[b] += w;
                hue[b] += w * h;
                sat[b] += w * s;
            }
            // kolor na granicy dwóch przedziałów liczy się razem z sąsiadem
            int best = 0;
            double top = 0, sum = 0;
            for (int b = 0; b < Bins; b++)
            {
                sum += weight[b];
                double w = weight[b] + 0.5 * (weight[(b + 1) % Bins] + weight[(b + Bins - 1) % Bins]);
                if (w > top) { top = w; best = b; }
            }
            if (sum / count < 0.012 || weight[best] <= 0) return null;
            double hh = hue[best] / weight[best], ss = Math.Clamp(sat[best] / weight[best], 0.45, 0.85);
            // jasność szukana tak, żeby kontrast z tłem paska był wyraźny
            double val = light ? 0.72 : 0.95;
            for (int k = 0; k < 14; k++)
            {
                var c = FromHsv(hh, ss, val);
                double l = Luma(c);
                if (light ? l <= 0.24 : l >= 0.26) return c;
                if (light) val = Math.Max(0.2, val - 0.05);
                else if (val < 1) val = 1;
                else ss = Math.Max(0.2, ss - 0.06);
            }
            return FromHsv(hh, ss, val);
        }

        public static double Luma((byte R, byte G, byte B) c)
        {
            static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }

        public static (double H, double S, double V) ToHsv(byte r, byte g, byte b)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d + 6) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            return (h, max == 0 ? 0 : d / max, max / 255);
        }

        public static (byte R, byte G, byte B) FromHsv(double h, double s, double v)
        {
            h = (h % 360 + 360) % 360 / 60;
            int i = (int)h;
            double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            var (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
            return ((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
        }
    }
}
