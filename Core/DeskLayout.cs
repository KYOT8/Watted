using System;
using System.Collections.Generic;

namespace Watted.Core
{
    /// <summary>Prostokąt widżetu na pulpicie (jednostki WPF).</summary>
    public readonly record struct DeskRect(double X, double Y, double W, double H)
    {
        public double Right => X + W;
        public double Bottom => Y + H;
        public bool Overlaps(DeskRect o, double gap = 0) => X < o.Right + gap && o.X < Right + gap && Y < o.Bottom + gap && o.Y < Bottom + gap;
    }

    /// <summary>Układanie widżetów na pulpicie: przyciąganie przy przesuwaniu i miejsce dla nowego. Same obliczenia.</summary>
    public static class DeskLayout
    {
        public const double Gap = 12, Margin = 20, Reach = 12;

        /// <summary>
        /// Przyciąga przesuwany widżet do krawędzi ekranu i do sąsiadów (równo albo z odstępem <see cref="Gap"/>),
        /// a na końcu pilnuje, żeby nie wyszedł poza obszar roboczy.
        /// </summary>
        public static (double X, double Y) Snap(DeskRect m, IEnumerable<DeskRect> others, DeskRect work)
        {
            double bx = Reach, by = Reach, x = m.X, y = m.Y;
            void TryX(double to) { double d = Math.Abs(m.X - to); if (d < bx) { bx = d; x = to; } }
            void TryY(double to) { double d = Math.Abs(m.Y - to); if (d < by) { by = d; y = to; } }
            TryX(work.X + Margin); TryX(work.Right - Margin - m.W);
            TryY(work.Y + Margin); TryY(work.Bottom - Margin - m.H);
            foreach (var o in others)
            {
                // tylko sąsiedzi w pobliżu - widżet z drugiego końca ekranu nie powinien ciągnąć
                bool nearY = m.Y < o.Bottom + 60 && o.Y < m.Bottom + 60, nearX = m.X < o.Right + 60 && o.X < m.Right + 60;
                if (nearY) { TryX(o.X); TryX(o.Right - m.W); TryX(o.Right + Gap); TryX(o.X - Gap - m.W); }
                if (nearX) { TryY(o.Y); TryY(o.Bottom - m.H); TryY(o.Bottom + Gap); TryY(o.Y - Gap - m.H); }
            }
            x = Math.Clamp(x, work.X, Math.Max(work.X, work.Right - m.W));
            y = Math.Clamp(y, work.Y, Math.Max(work.Y, work.Bottom - m.H));
            return (x, y);
        }

        /// <summary>Pierwsze wolne miejsce: kolumna z prawej strony ekranu od góry, potem następna kolumna w lewo.</summary>
        public static (double X, double Y) Place(double w, double h, IReadOnlyList<DeskRect> taken, DeskRect work)
        {
            for (double x = work.Right - Margin - w; x >= work.X; x -= w + Gap)
            {
                double y = work.Y + Margin;
                while (y + h <= work.Bottom - Margin + 0.5)
                {
                    var r = new DeskRect(x, y, w, h);
                    double next = -1;
                    foreach (var t in taken) if (r.Overlaps(t, Gap - 0.5)) next = Math.Max(next, t.Bottom + Gap);
                    if (next < 0) return (x, y);
                    y = next;
                }
            }
            return (Math.Max(work.X, work.Right - Margin - w), work.Y + Margin);
        }
    }
}
