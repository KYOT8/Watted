using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Watted.UI
{
    /// <summary>
    /// Lista wierszy w jednej karcie (jak w ustawieniach Windows 11): wiersze jeden pod drugim,
    /// między widocznymi wierszami cienka linia. Bez osobnej ramki dla każdego wiersza.
    /// Działa też jako ItemsPanel listy.
    /// </summary>
    public sealed class RowsPanel : StackPanel
    {
        public static readonly DependencyProperty DividerBrushProperty = DependencyProperty.Register(
            nameof(DividerBrush), typeof(Brush), typeof(RowsPanel),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Wcięcie linii od lewej (np. pod ikoną wiersza).</summary>
        public static readonly DependencyProperty DividerInsetProperty = DependencyProperty.Register(
            nameof(DividerInset), typeof(double), typeof(RowsPanel),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush? DividerBrush
        {
            get => (Brush?)GetValue(DividerBrushProperty);
            set => SetValue(DividerBrushProperty, value);
        }

        public double DividerInset
        {
            get => (double)GetValue(DividerInsetProperty);
            set => SetValue(DividerInsetProperty, value);
        }

        public RowsPanel()
        {
            SetResourceReference(DividerBrushProperty, "DividerBrush");
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            var size = base.ArrangeOverride(arrangeSize);
            InvalidateVisual();   // linie idą za wierszami (pokazanie / ukrycie wiersza)
            return size;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var brush = DividerBrush;
            if (brush == null) return;
            bool first = true;
            double width = ActualWidth - DividerInset;
            if (width <= 0) return;
            foreach (UIElement child in InternalChildren)
            {
                if (child is not FrameworkElement fe || fe.Visibility != Visibility.Visible) continue;
                var slot = LayoutInformation.GetLayoutSlot(fe);
                if (slot.Height <= 0.5) continue;
                if (!first) dc.DrawRectangle(brush, null, new Rect(DividerInset, slot.Top, width, 1));
                first = false;
            }
        }
    }
}
