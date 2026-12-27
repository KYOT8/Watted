using System;
using System.Windows;
using System.Windows.Controls;

namespace Watted.UI
{
    /// <summary>
    /// Siatka równych kolumn, która sama dobiera ich liczbę do szerokości: najwyżej <see cref="Columns"/>,
    /// ale żadna nie jest węższa niż <see cref="MinItem"/>. Nie zostawia jednej karty samej w ostatnim rzędzie.
    /// </summary>
    public sealed class AdaptiveGrid : Panel
    {
        public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(nameof(Columns), typeof(int), typeof(AdaptiveGrid),
            new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsMeasure));
        public static readonly DependencyProperty MinItemProperty = DependencyProperty.Register(nameof(MinItem), typeof(double), typeof(AdaptiveGrid),
            new FrameworkPropertyMetadata(200.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

        /// <summary>Pojedyncza opcja zajmuje jedną kolumnę, zamiast rozciągać się na całą szerokość.</summary>
        public bool Even { get; set; }

        public int Columns { get => (int)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
        public double MinItem { get => (double)GetValue(MinItemProperty); set => SetValue(MinItemProperty, value); }

        public static int Count(double width, int items, int max, double min)
        {
            int n = Math.Max(1, Math.Min(max, Math.Max(1, items)));
            if (double.IsInfinity(width) || double.IsNaN(width)) return n;
            int c = Math.Clamp((int)((width + 0.5) / Math.Max(1, min)), 1, n);
            // mniejsza liczba kolumn tylko wtedy, gdy i tak trzeba zawijać: 4 karty w trzech kolumnach to 2 + 2, nie 3 + 1
            if (c < n && c > 2 && items % c == 1) c--;
            return c;
        }

        private int Shown()
        {
            int n = 0;
            foreach (UIElement e in InternalChildren) if (e.Visibility != Visibility.Collapsed) n++;
            return n;
        }

        protected override Size MeasureOverride(Size available)
        {
            int c = Count(available.Width, Shown(), Columns, MinItem);
            if (Even) c = Math.Max(c, Count(available.Width, Columns, Columns, MinItem));
            double w = double.IsInfinity(available.Width) ? MinItem : available.Width / c, h = 0, row = 0;
            int i = 0;
            foreach (UIElement e in InternalChildren)
            {
                e.Measure(new Size(w, double.PositiveInfinity));
                if (e.Visibility == Visibility.Collapsed) continue;
                row = Math.Max(row, e.DesiredSize.Height);
                if (++i % c == 0) { h += row; row = 0; }
            }
            return new Size(double.IsInfinity(available.Width) ? w * c : available.Width, h + row);
        }

        protected override Size ArrangeOverride(Size final)
        {
            int c = Count(final.Width, Shown(), Columns, MinItem);
            if (Even) c = Math.Max(c, Count(final.Width, Columns, Columns, MinItem));
            double w = final.Width / c, y = 0;
            for (int start = 0; start < InternalChildren.Count;)
            {
                // jeden rząd: najpierw jego wysokość, potem ustawienie kart
                double row = 0;
                int k = 0, end = start;
                for (; end < InternalChildren.Count && k < c; end++)
                    if (InternalChildren[end].Visibility != Visibility.Collapsed) { row = Math.Max(row, InternalChildren[end].DesiredSize.Height); k++; }
                k = 0;
                for (int i = start; i < end; i++)
                    if (InternalChildren[i].Visibility != Visibility.Collapsed) InternalChildren[i].Arrange(new Rect(k++ * w, y, w, row));
                y += row;
                start = end;
            }
            return final;
        }
    }
}
