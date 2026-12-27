using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Wybór dnia: jeden miesiąc ze strzałkami, w wyglądzie panelu kalendarza.</summary>
    public sealed class DatePick : StackPanel
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(DateTime?), typeof(DatePick),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((DatePick)d).OnValue()));
        public DateTime? Value { get => (DateTime?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

        private readonly TextBlock _month = Text(14.5, "TextBrush", FontWeights.SemiBold);
        private readonly UniformGrid _names = new() { Columns = 7, Margin = new Thickness(0, 6, 0, 2) }, _days = new() { Columns = 7, Rows = 6 };
        private DateTime _shown = First(DateTime.Today);

        public DatePick()
        {
            Width = 280;
            var head = new DockPanel();
            var nav = new StackPanel { Orientation = Orientation.Horizontal };
            nav.Children.Add(Arrow(-1));
            nav.Children.Add(Arrow(1));
            DockPanel.SetDock(nav, Dock.Right);
            head.Children.Add(nav);
            _month.VerticalAlignment = VerticalAlignment.Center;
            _month.HorizontalAlignment = HorizontalAlignment.Left;
            _month.Margin = new Thickness(11, 0, 0, 0);
            head.Children.Add(_month);
            Children.Add(head);
            Children.Add(_names);
            Children.Add(_days);
            _days.Background = Brushes.Transparent;
            Loaded += (_, _) => { Loc.Changed -= Fill; Loc.Changed += Fill; Fill(); };
            Unloaded += (_, _) => Loc.Changed -= Fill;
            Fill();
        }

        private static DateTime First(DateTime d) => new(d.Year, d.Month, 1);

        private static TextBlock Text(double size, string brush, FontWeight weight)
        {
            var t = new TextBlock { FontSize = size, FontWeight = weight, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        private Border Arrow(int by)
        {
            var i = new IconView { Width = 16, Height = 16, Data = Application.Current?.TryFindResource("IcoChevron") as Geometry, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(by < 0 ? 180 : 0) };
            i.SetResourceReference(IconView.StrokeProperty, "TextBrush");
            var b = Button(i, () => Go(by));
            b.Width = b.Height = 32;
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.T(by < 0 ? "DkMonthBack" : "DkMonthNext"));
            return b;
        }

        private static Border Button(UIElement child, Action run)
        {
            var b = new Border { CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = child };
            b.MouseEnter += (_, _) => { if (b.Tag == null) b.SetResourceReference(Border.BackgroundProperty, "NavHoverBrush"); };
            b.MouseLeave += (_, _) => { if (b.Tag == null) b.Background = Brushes.Transparent; };
            b.MouseLeftButtonUp += (_, e) => { e.Handled = true; run(); };
            return b;
        }

        private void Go(int months)
        {
            if (_shown.Year + months / 12 is < 1902 or > 9000) return;
            _shown = _shown.AddMonths(months);
            Fill();
            MorphCard.Enter(_days, Math.Sign(months) * 20, 0);
        }

        private void OnValue()
        {
            if (Value is { } v && First(v) != _shown) _shown = First(v);
            Fill();
        }

        private void Fill()
        {
            var c = Loc.Culture;
            string title = _shown.ToString("MMMM yyyy", c);
            _month.Text = char.ToUpper(title[0], c) + title[1..];
            int start = (int)c.DateTimeFormat.FirstDayOfWeek;
            _names.Children.Clear();
            for (int i = 0; i < 7; i++)
            {
                var n = Text(12, "MutedBrush", FontWeights.Normal);
                n.Text = c.DateTimeFormat.ShortestDayNames[(start + i) % 7].TrimEnd('.');
                _names.Children.Add(n);
            }
            _days.Children.Clear();
            var day = _shown.AddDays(-(((int)_shown.DayOfWeek - start + 7) % 7));
            for (int i = 0; i < 42; i++, day = day.AddDays(1))
            {
                var d = day;
                bool chosen = Value?.Date == d, inside = d.Month == _shown.Month;
                var t = Text(13, chosen ? "OnAccentBrush" : inside ? "TextBrush" : "MutedBrush", chosen || d == DateTime.Today ? FontWeights.SemiBold : FontWeights.Normal);
                t.Text = d.Day.ToString(c);
                if (!inside && !chosen) t.Opacity = 0.55;
                var b = Button(t, () => Value = d);
                b.Height = 32;
                b.Margin = new Thickness(1);
                if (d == DateTime.Today && !chosen) { b.BorderThickness = new Thickness(1.5); b.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush"); }
                if (chosen) { b.Tag = "on"; b.SetResourceReference(Border.BackgroundProperty, "AccentBrush"); }
                _days.Children.Add(b);
            }
        }
    }
}
