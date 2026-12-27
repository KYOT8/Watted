using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Watted.UI
{
    /// <summary>
    /// Układ edytora menu Start: podgląd (pierwsze dziecko) i opcje (drugie) obok siebie, żeby każdą zmianę było od razu widać.
    /// W bardzo wąskim oknie opcje schodzą pod podgląd, a podgląd maleje tak, żeby zmieściły się razem.
    /// </summary>
    public sealed class StartStudio : Panel
    {
        private const double Gap = 24, SideBySide = 640;

        public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(nameof(Editor), typeof(StartEditor), typeof(StartStudio));
        public StartEditor? Editor { get => (StartEditor?)GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

        private ScrollViewer? _scroll;

        public StartStudio()
        {
            Loaded += (_, _) =>
            {
                DependencyObject? up = this;
                while (up != null && up is not ScrollViewer) up = VisualTreeHelper.GetParent(up);
                if (up == _scroll) return;
                if (_scroll != null) _scroll.SizeChanged -= OnPage;
                _scroll = up as ScrollViewer;
                if (_scroll != null) _scroll.SizeChanged += OnPage;
                InvalidateMeasure();
            };
        }

        private void OnPage(object sender, SizeChangedEventArgs e) { if (e.HeightChanged) InvalidateMeasure(); }

        private static double Side(double width) => width >= 960 ? 260 : 228;

        protected override Size MeasureOverride(Size available)
        {
            if (InternalChildren.Count < 2) return default;
            var (main, options) = (InternalChildren[0], InternalChildren[1]);
            double w = double.IsInfinity(available.Width) ? 900 : available.Width, page = _scroll?.ActualHeight ?? 760;
            bool beside = w >= SideBySide;
            double left = beside ? w - Side(w) - Gap : w;
            options.Measure(new Size(beside ? Side(w) : w, double.PositiveInfinity));
            // nagłówek karty i gotowe układy pod podglądem też mają się zmieścić na stronie
            if (Editor != null) Editor.MaxDesk = Math.Clamp(page - 290, 260, 700);
            main.Measure(new Size(left, double.PositiveInfinity));
            return new Size(w, beside ? Math.Max(main.DesiredSize.Height, options.DesiredSize.Height) : main.DesiredSize.Height + Gap + options.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size final)
        {
            if (InternalChildren.Count < 2) return final;
            var (main, options) = (InternalChildren[0], InternalChildren[1]);
            if (final.Width >= SideBySide)
            {
                double side = Side(final.Width);
                main.Arrange(new Rect(0, 0, final.Width - side - Gap, final.Height));
                options.Arrange(new Rect(final.Width - side, 0, side, final.Height));
            }
            else
            {
                main.Arrange(new Rect(0, 0, final.Width, main.DesiredSize.Height));
                options.Arrange(new Rect(0, main.DesiredSize.Height + Gap, final.Width, options.DesiredSize.Height));
            }
            return final;
        }
    }
}
