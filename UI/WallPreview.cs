using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Tapeta na małym ekranie, dopasowana tak samo jak na pulpicie.</summary>
    public sealed class WallPreview : FrameworkElement
    {
        public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(WallPreview),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((WallPreview)d).Load()));
        public static readonly DependencyProperty FitProperty = DependencyProperty.Register(nameof(Fit), typeof(string), typeof(WallPreview),
            new FrameworkPropertyMetadata("fill", FrameworkPropertyMetadataOptions.AffectsRender));

        public string Path { get => (string)GetValue(PathProperty); set => SetValue(PathProperty, value); }
        /// <summary>fill, fit, stretch, center, tile albo span.</summary>
        public string Fit { get => (string)GetValue(FitProperty); set => SetValue(FitProperty, value); }

        private ImageSource? _image;
        private Size _pixels;

        private void Load()
        {
            _image = null;
            try
            {
                if (string.IsNullOrEmpty(Path) || !File.Exists(Path)) return;
                using (var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var head = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                    _pixels = new Size(Math.Max(1, head.PixelWidth), Math.Max(1, head.PixelHeight));
                }
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (_pixels.Width > 640) bi.DecodePixelWidth = 640;
                bi.UriSource = new Uri(Path);
                bi.EndInit();
                bi.Freeze();
                _image = bi;
            }
            catch (Exception ex) { Log.Write("Wallpaper preview", ex); }
        }

        /// <summary>Miejsce obrazu na ekranie (dla "tile" - jednego kafelka), w skali podglądu.</summary>
        public static Rect Place(string fit, Size pixels, Size screen, Size view)
        {
            double k = view.Width / screen.Width;
            double sx = view.Width / pixels.Width, sy = view.Height / pixels.Height;
            double s = fit switch { "fit" => Math.Min(sx, sy), "center" or "tile" => k, _ => Math.Max(sx, sy) };
            if (fit == "stretch") return new Rect(view);
            double w = pixels.Width * s, h = pixels.Height * s;
            return fit == "tile" ? new Rect(0, 0, w, h) : new Rect((view.Width - w) / 2, (view.Height - h) / 2, w, h);
        }

        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? 240 : available.Width;
            return new Size(w, Math.Round(w * SystemParameters.PrimaryScreenHeight / Math.Max(1, SystemParameters.PrimaryScreenWidth)));
        }

        protected override void OnRender(DrawingContext dc)
        {
            var view = new Size(ActualWidth, ActualHeight);
            if (view.Width < 8 || view.Height < 8) return;
            dc.PushClip(new RectangleGeometry(new Rect(view), 8, 8));
            dc.DrawRectangle(SystemColors.DesktopBrush, null, new Rect(view));
            if (_image != null)
            {
                double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
                var r = Place(Fit, _pixels, new Size(SystemParameters.PrimaryScreenWidth * dpi, SystemParameters.PrimaryScreenHeight * dpi), view);
                if (Fit == "tile" && r.Width > 2 && r.Height > 2)
                    dc.DrawRectangle(new ImageBrush(_image) { TileMode = TileMode.Tile, Viewport = r, ViewportUnits = BrushMappingMode.Absolute }, null, new Rect(view));
                else dc.DrawImage(_image, r);
            }
            dc.Pop();
        }
    }
}
