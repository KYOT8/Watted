using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Podgląd paska zadań w ustawieniach: ten sam układ, który biblioteka robi na prawdziwym pasku (native/start/bar.inl),
    /// z prawdziwym zasobnikiem i widżetem.
    /// </summary>
    public static class BarPreview
    {
        /// <param name="look">Kształt i miejsca.</param>
        /// <param name="tray">Zasobnik Watted albo null - taki jak w Windows.</param>
        /// <param name="widget">Gotowy widżet albo null.</param>
        /// <param name="scale">Wielkość względem prawdziwego paska; mniejsza, gdy przy tej szerokości podglądu zasobnik wszedłby na ikony.</param>
        /// <param name="search">Wyszukiwanie jak w Windows: 0 ukryte, 1 ikona, 2 pole, 3 ikona z napisem.</param>
        public static FrameworkElement Build(BarLook look, TrayDesign? tray, FrameworkElement? widget, FrameworkElement? start, bool iconsLeft, bool battery, double width, double scale, int search = 0, bool taskView = false)
        {
            bool light = ThemeManager.TaskbarIsLight();
            var ink = light ? Color.FromRgb(0x11, 0x18, 0x27) : Colors.White;
            var back = new SolidColorBrush(light ? Color.FromArgb(0xF0, 0xF3, 0xF3, 0xF5) : Color.FromArgb(0xF0, 0x1C, 0x1D, 0x22));
            double m = look.Kind == BarKind.Plain ? 0 : look.Margin, tall = 48 - 2 * m, r = look.Kind == BarKind.Plain ? 0 : Math.Min(look.Radius, tall / 2);

            Border Shape(HorizontalAlignment at, params FrameworkElement?[] parts)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                foreach (var p in parts) if (p != null) row.Children.Add(p);
                return new Border
                {
                    Background = back, CornerRadius = new CornerRadius(r), Height = tall, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(m), Child = row,
                    HorizontalAlignment = at, VerticalAlignment = VerticalAlignment.Bottom,
                    BorderBrush = new SolidColorBrush(light ? Color.FromArgb(0x1F, 0, 0, 0) : Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF)), BorderThickness = new Thickness(look.Kind == BarKind.Plain ? 0 : 1),
                };
            }

            var icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 6; i++)
            {
                if (i == 1 && search != 0) icons.Children.Add(Search(search, ink, tall));
                if (i == 1 && taskView) icons.Children.Add(Drawn("M8,8 H20 V20 H8 Z M4,16 V4 H16", ink, 24, new Thickness(6, 0, 6, 0)));
                icons.Children.Add(i == 0 && start != null ? new Border { Width = 36, Child = start }
                    : new Border
                    {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(6), Margin = new Thickness(6, 0, 6, 0), Opacity = i == 0 ? 1 : 0.7,
                        Background = new SolidColorBrush(i == 0 ? ThemeManager.AccentColor : ink),
                    });
            }

            FrameworkElement? end = null;
            if (look.Tray != BarTray.Hidden)
            {
                var d = tray ?? TrayDesign.Default;
                var row = new TrayRenderer(() => 1) { Ink = ink, Zoomed = true }.Row(d.Items.Where(i => i != TrayItem.Battery || battery).ToList(), d,
                    TrayData.Read(d, DateTime.Now, WinTweaks.ClockSeconds, sample: true));
                if (row != null) row.VerticalAlignment = VerticalAlignment.Center;
                end = row;
            }
            if (widget != null) widget.Margin = new Thickness(4, 0, 4, 0);
            var beside = look.Widget == BarPlace.Tray ? null : widget;
            var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (look.Widget == BarPlace.Tray && widget != null) group.Children.Add(widget);
            if (end != null) group.Children.Add(end);
            var side = iconsLeft ? HorizontalAlignment.Left : HorizontalAlignment.Center;

            double Wide(FrameworkElement? e) { if (e == null) return 0; e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return e.DesiredSize.Width; }
            double middle = Wide(icons) + Wide(beside), right = Wide(group), need = 2 * m + 24 + (look.Kind == BarKind.Dock || iconsLeft ? middle + right : middle + 2 * right);
            if (width > 0) scale = Math.Min(scale, width / need);

            var root = new Grid();
            if (look.Kind == BarKind.Dock) root.Children.Add(Shape(HorizontalAlignment.Center, icons, beside, group));
            else if (look.Kind == BarKind.Pill)
            {
                bool edge = look.Widget == BarPlace.Left && beside != null;
                if (edge) root.Children.Add(new Border { Child = beside, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Height = tall, Margin = new Thickness(m + 6, m, 0, m) });
                root.Children.Add(Shape(side, icons, edge ? null : beside));
                if (look.Tray != BarTray.Hidden) root.Children.Add(Shape(HorizontalAlignment.Right, group));
            }
            else
            {
                var whole = Shape(HorizontalAlignment.Stretch);
                var inside = new Grid();
                group.HorizontalAlignment = HorizontalAlignment.Right;
                inside.Children.Add(group);
                if (look.Widget == BarPlace.Left && beside != null)
                {
                    beside.HorizontalAlignment = HorizontalAlignment.Left;
                    inside.Children.Add(beside);
                    beside = null;
                }
                var center = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = side, Children = { icons } };
                if (beside != null) center.Children.Add(beside);
                inside.Children.Add(center);
                whole.Child = inside;
                root.Children.Add(whole);
            }
            return new Border { Child = root, LayoutTransform = new ScaleTransform(scale, scale), IsHitTestVisible = false };
        }

        private static FrameworkElement Drawn(string data, Color ink, double size, Thickness margin) =>
            new IconView { Data = Geometry.Parse(data), Stroke = new SolidColorBrush(ink), StrokeThickness = 1.6, Width = size, Height = size, Margin = margin, VerticalAlignment = VerticalAlignment.Center };

        private static FrameworkElement Search(int mode, Color ink, double tall)
        {
            const string glass = "M4.5,10.5 A6,6 0 1 1 16.5,10.5 A6,6 0 1 1 4.5,10.5 Z M15,15 L20,20";
            if (mode == 1) return Drawn(glass, ink, 24, new Thickness(6, 0, 6, 0));
            var text = new TextBlock { Text = Loc.T("DpScan"), FontSize = 13, Foreground = new SolidColorBrush(ink), VerticalAlignment = VerticalAlignment.Center };
            return new Border
            {
                Height = Math.Min(32, tall - 6), MinWidth = mode == 2 ? 180 : 0, CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 0, 14, 0), Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(0x1C, ink.R, ink.G, ink.B)),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { Drawn(glass, ink, 16, new Thickness(0, 0, 8, 0)), text } },
            };
        }
    }
}
