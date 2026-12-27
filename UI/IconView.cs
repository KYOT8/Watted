using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Watted.UI
{
    /// <summary>
    /// Ikona liniowa: geometria w polu 24 × 24 (zasoby "Ico..." w App.xaml) rysowana obrysem,
    /// skalowana do rozmiaru elementu. Grubość linii skaluje się razem z ikoną, więc wszystkie wyglądają spójnie.
    /// </summary>
    public sealed class IconView : FrameworkElement
    {
        public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
            nameof(Data), typeof(Geometry), typeof(IconView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
            nameof(Stroke), typeof(Brush), typeof(IconView), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill), typeof(Brush), typeof(IconView), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
            nameof(StrokeThickness), typeof(double), typeof(IconView), new FrameworkPropertyMetadata(1.7, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>Jaka część linii jest już narysowana (0-1) - znaczek zaznaczenia rysuje się jak długopisem.</summary>
        public static readonly DependencyProperty DrawnProperty = DependencyProperty.Register(
            nameof(Drawn), typeof(double), typeof(IconView), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Drawn { get => (double)GetValue(DrawnProperty); set => SetValue(DrawnProperty, value); }
        public Geometry? Data { get => (Geometry?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
        public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
        public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
        public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }

        public IconView()
        {
            Width = 24;
            Height = 24;
            SnapsToDevicePixels = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var g = Data;
            if (g == null || Drawn <= 0) return;
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double scale = size / 24.0;
            dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
            dc.PushTransform(new ScaleTransform(scale, scale));
            var pen = new Pen(Stroke, StrokeThickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            if (Drawn < 1)
            {
                pen.DashStyle = new DashStyle(new[] { Math.Max(0.01, Length(g) * Drawn / StrokeThickness), 1000 }, 0);
                pen.DashCap = PenLineCap.Round;
            }
            pen.Freeze();
            dc.DrawGeometry(Fill, pen, g);
            dc.Pop();
            dc.Pop();
        }

        private static double Length(Geometry g)
        {
            double sum = 0;
            foreach (var f in g.GetFlattenedPathGeometry().Figures)
            {
                var at = f.StartPoint;
                foreach (var seg in f.Segments)
                    foreach (var p in seg is PolyLineSegment poly ? poly.Points : new PointCollection { ((LineSegment)seg).Point }) { sum += (p - at).Length; at = p; }
            }
            return sum;
        }
    }

    /// <summary>
    /// Ułamek 0..1 → szerokość kolumny Grid w gwiazdkach (pasek porównania). Parametr "rest" daje resztę (1 − ułamek).
    /// </summary>
    public sealed class FractionStarConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double f = value is double d && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : 0;
            if (parameter as string == "rest") f = 1 - f;
            return new GridLength(Math.Max(f, 0.0001), GridUnitType.Star);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    /// <summary>Nazwa ikony (np. "IcoChip") → geometria z zasobów aplikacji.</summary>
    public sealed class IconKeyConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is string key && key.Length > 0 ? Application.Current?.TryFindResource(key) as Geometry : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
