using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Kształty ikon przycisku Start (pole 24 × 24). Wszystkie narysowane od zera w Watted.</summary>
    public static class StartIcons
    {
        public static readonly string[] Keys = { "bolt", "grid", "ring", "spark", "hex", "orbit", "letter", "custom" };

        private static string Circle(double x, double y, double r) =>
            FormattableString.Invariant($"M{x},{y - r} A{r},{r} 0 1 1 {x - 0.01},{y - r} Z ");

        public static Geometry? Bolt => Get("bolt");
        public static Geometry? GridDots => Get("grid");
        public static Geometry? Ring => Get("ring");
        public static Geometry? Spark => Get("spark");
        public static Geometry? Hex => Get("hex");
        public static Geometry? Orbit => Get("orbit");

        public static Geometry? Get(string key)
        {
            string? data = key switch
            {
                "bolt" => "M13.5,1.5 L4,13.5 H11 L9.5,22.5 L20,9.5 H13 Z",
                "grid" => Grid(),
                "ring" => "F0 " + Circle(12, 12, 10) + Circle(12, 12, 6.6) + Circle(12, 12, 2.8),
                "spark" => "M12,1 C12.7,7.6 16.4,11.3 23,12 C16.4,12.7 12.7,16.4 12,23 C11.3,16.4 7.6,12.7 1,12 C7.6,11.3 11.3,7.6 12,1 Z",
                "hex" => "F0 M12,1.5 L21.5,7 L21.5,17 L12,22.5 L2.5,17 L2.5,7 Z M12,6 L17.6,9.2 L17.6,14.8 L12,18 L6.4,14.8 L6.4,9.2 Z",
                "orbit" => "F0 " + Circle(12, 12, 5.2) + "M2,12 A10,4.2 0 1 1 22,12 A10,4.2 0 1 1 2,12 Z M3.6,12 A8.4,2.9 0 1 0 20.4,12 A8.4,2.9 0 1 0 3.6,12 Z",
                _ => null,
            };
            if (data == null) return null;
            var g = Geometry.Parse(data);
            g.Freeze();
            return g;
        }

        private static string Grid()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var y in new[] { 4.5, 12, 19.5 })
                foreach (var x in new[] { 4.5, 12, 19.5 })
                    sb.Append(Circle(x, y, 2.6));
            return sb.ToString();
        }

        /// <summary>
        /// Ikona na przycisk Start: sama (podświetlenie przycisku rysuje Windows) albo na kolorowym kafelku. Logo Windows ma 24 × 24,
        /// kafelek jest trochę większy.
        /// </summary>
        public static FrameworkElement Picture(AppSettings s, bool lightBar)
        {
            Color? tile = s.StartIconTile switch
            {
                "accent" => ThemeManager.AccentColor,
                "dark" => Color.FromRgb(0x20, 0x22, 0x28),
                "light" => Color.FromRgb(0xF3, 0xF4, 0xF6),
                _ => null,
            };
            bool dark = tile is { } t ? 0.2126 * t.R + 0.7152 * t.G + 0.0722 * t.B > 140 : lightBar;
            var ink = new SolidColorBrush(dark ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
            FrameworkElement Letter(string text) => new TextBlock
            {
                Text = text, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Foreground = ink,
            };
            FrameworkElement content = s.StartIcon switch
            {
                "letter" => Letter(s.StartLetterOrDefault),
                "custom" => Load(s.StartIconPath) is { } img ? new Image { Source = img, Width = 64, Height = 64, Stretch = Stretch.Uniform } : Letter("?"),
                _ => new System.Windows.Shapes.Path
                {
                    Data = Get(s.StartIcon) ?? Get("bolt"), Width = 24, Height = 24, Stretch = Stretch.Uniform,
                    Fill = tile == null && s.StartIcon == "bolt" ? new SolidColorBrush(ThemeManager.AccentColor) : ink,
                },
            };
            var box = new Viewbox { Stretch = Stretch.Uniform, Child = content };
            if (tile is not { } c) { box.Width = box.Height = s.StartIcon == "custom" ? 28 : 24; return box; }
            box.Margin = new Thickness(5);
            return new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(c), Child = box };
        }

        private static BitmapSource? Load(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 96;
                bi.UriSource = new Uri(path);
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch (Exception ex)
            {
                Log.Write("Start icon image", ex);
                return null;
            }
        }
    }
}
