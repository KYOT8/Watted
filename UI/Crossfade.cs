using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Płynne przejście przy zmianie kolorów całego okna. Obraz okna sprzed zmiany kładzie się na wierzch, pod nim wchodzą
    /// nowe kolory, a gdy są już narysowane, obraz łagodnie znika - przeliczanie wyglądu nie szarpie animacją.
    /// </summary>
    internal static class Crossfade
    {
        private const int Ms = 260;

        public static void Run(Window window, Grid root, Action change)
        {
            var old = Shot(window, root);
            if (old == null) { change(); return; }
            var cover = new Image { Source = old, Stretch = Stretch.Fill, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.NearestNeighbor);
            Panel.SetZIndex(cover, 1000);
            Grid.SetColumnSpan(cover, Math.Max(1, root.ColumnDefinitions.Count));
            Grid.SetRowSpan(cover, Math.Max(1, root.RowDefinitions.Count));
            // poprzednie przejście mogło jeszcze trwać - jest już na nowym obrazie
            for (int i = root.Children.Count - 1; i >= 0; i--) if (Equals((root.Children[i] as Image)?.Tag, Mark)) root.Children.RemoveAt(i);
            cover.Tag = Mark;
            root.Children.Add(cover);
            try { change(); }
            finally
            {
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(Ms)) { EasingFunction = Motion.InOut };
                    a.Completed += (_, _) => root.Children.Remove(cover);
                    cover.BeginAnimation(UIElement.OpacityProperty, a);
                }), DispatcherPriority.ContextIdle);
            }
        }

        private const string Mark = "crossfade";

        /// <summary>To, co w tej chwili widać w oknie. Kopia z ekranu trwa kilka milisekund - rysowanie całego okna od nowa wielokrotnie dłużej.</summary>
        private static BitmapSource? Shot(Window window, FrameworkElement root)
        {
            if (!Anim.Enabled || !window.IsVisible || window.WindowState == WindowState.Minimized || root.ActualWidth < 1 || PresentationSource.FromVisual(root) == null) return null;
            IntPtr screen = IntPtr.Zero, memory = IntPtr.Zero, bitmap = IntPtr.Zero;
            try
            {
                var a = root.PointToScreen(new Point(0, 0));
                var b = root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight));
                int x = (int)Math.Round(a.X), y = (int)Math.Round(a.Y), w = (int)Math.Round(b.X) - x, h = (int)Math.Round(b.Y) - y;
                if (w < 1 || h < 1) return null;
                screen = GetDC(IntPtr.Zero);
                memory = CreateCompatibleDC(screen);
                bitmap = CreateCompatibleBitmap(screen, w, h);
                var was = SelectObject(memory, bitmap);
                bool ok = BitBlt(memory, 0, 0, w, h, screen, x, y, 0x00CC0020 /*SRCCOPY*/);
                SelectObject(memory, was);
                if (!ok) return null;
                var shot = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                shot.Freeze();
                return shot;
            }
            catch (Exception ex) { Log.Write("Crossfade", ex); return null; }
            finally
            {
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memory != IntPtr.Zero) DeleteDC(memory);
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fx, int fy, int op);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    }
}
