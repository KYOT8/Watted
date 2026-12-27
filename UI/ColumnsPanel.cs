using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Watted.UI
{
    /// <summary>Kolumny równej szerokości; każda kolejna grupa trafia do najkrótszej, więc nie zostają dziury między nierównymi grupami.</summary>
    public sealed class ColumnsPanel : Panel
    {
        public double MinColumn { get; set; } = 280;
        public double MaxColumn { get; set; } = 440;
        public int MaxColumns { get; set; } = 4;
        public double Gap { get; set; } = 44;

        /// <summary>Liczba kolumn i ich szerokość dla danej szerokości panelu.</summary>
        internal static (int Count, double Width) Fit(double width, double min, double max, int maxCount, double gap)
        {
            int n = Math.Clamp((int)((width + gap) / (min + gap)), 1, maxCount);
            return (n, Math.Max(40, Math.Min(max, (width - gap * (n - 1)) / n)));
        }

        private int[] _column = Array.Empty<int>();

        protected override Size MeasureOverride(Size available)
        {
            double width = double.IsInfinity(available.Width) ? 1000 : available.Width;
            var (n, w) = Fit(width, MinColumn, MaxColumn, MaxColumns, Gap);
            var heights = new double[n];
            _column = new int[InternalChildren.Count];
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                InternalChildren[i].Measure(new Size(w, double.PositiveInfinity));
                int c = Array.IndexOf(heights, heights.Min());
                _column[i] = c;
                heights[c] += InternalChildren[i].DesiredSize.Height;
            }
            return new Size(n * w + (n - 1) * Gap, heights.Max());
        }

        protected override Size ArrangeOverride(Size final)
        {
            var (n, w) = Fit(final.Width, MinColumn, MaxColumn, MaxColumns, Gap);
            var heights = new double[n];
            for (int i = 0; i < InternalChildren.Count; i++)
            {
                int c = Math.Min(i < _column.Length ? _column[i] : 0, n - 1);
                double h = InternalChildren[i].DesiredSize.Height;
                InternalChildren[i].Arrange(new Rect(c * (w + Gap), heights[c], w, h));
                heights[c] += h;
            }
            return final;
        }
    }
}
