using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.Setup.UI
{
    /// <summary>Pierścień postępu: tor + łuk z zaokrąglonymi końcami.</summary>
    public sealed class ProgressRing : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(ProgressRing), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
            nameof(Thickness), typeof(double), typeof(ProgressRing), new FrameworkPropertyMetadata(10.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
            nameof(Track), typeof(Brush), typeof(ProgressRing), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill), typeof(Brush), typeof(ProgressRing), new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
        public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double r = (size - Thickness) / 2;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            dc.DrawEllipse(null, new Pen(Track, Thickness), c, r, r);
            double v = Math.Max(0, Math.Min(1, Value));
            if (v <= 0.0005) return;
            var pen = new Pen(Fill, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (v >= 0.9995) { dc.DrawEllipse(null, pen, c, r, r); return; }
            double a = v * 2 * Math.PI - Math.PI / 2;
            var start = new Point(c.X, c.Y - r);
            var end = new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
    }

    /// <summary>Mały kręcący się łuk (krok w toku). Obraca się tylko, gdy jest widoczny.</summary>
    public sealed class Spinner : FrameworkElement
    {
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill), typeof(Brush), typeof(Spinner), new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

        private readonly RotateTransform _rotate = new RotateTransform();

        public Spinner()
        {
            RenderTransform = _rotate;
            RenderTransformOrigin = new Point(0.5, 0.5);
            IsVisibleChanged += (_, __) =>
            {
                if (IsVisible && Anim.Enabled)
                    _rotate.BeginAnimation(RotateTransform.AngleProperty,
                        new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850)) { RepeatBehavior = RepeatBehavior.Forever });
                else _rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            };
        }

        protected override void OnRender(DrawingContext dc)
        {
            double size = Math.Min(ActualWidth, ActualHeight);
            if (size <= 0) return;
            double t = Math.Max(2, size / 8), r = (size - t) / 2;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
                ctx.ArcTo(new Point(c.X - r, c.Y), new Size(r, r), 0, true, SweepDirection.Clockwise, true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(Fill, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
        }
    }

    /// <summary>
    /// Pasek ładowania bez znanego postępu: płynący odcinek w kolorze akcentu (jak na ekranie powitalnym Watted).
    /// Animacja działa tylko wtedy, gdy pasek widać.
    /// </summary>
    public sealed class LoadBar : Grid
    {
        private readonly Border _run;
        private readonly TranslateTransform _move = new TranslateTransform(-120, 0);

        public LoadBar()
        {
            Height = 4;
            ClipToBounds = true;
            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
            Children.Add(track);
            _run = new Border { Width = 120, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), RenderTransform = _move };
            _run.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            Children.Add(_run);
            IsVisibleChanged += (_, __) => Restart();
            SizeChanged += (_, __) => Restart();
        }

        private void Restart()
        {
            if (!IsVisible || ActualWidth <= 0 || !Anim.Enabled)
            {
                _move.BeginAnimation(TranslateTransform.XProperty, null);
                _move.X = Anim.Enabled ? -120 : Math.Max(0, (ActualWidth - 120) / 2);
                return;
            }
            _move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-120, ActualWidth, TimeSpan.FromMilliseconds(1300))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }
    }

    /// <summary>Okno: zaokrąglone rogi w Windows 11, wybór folderu (nowe okno Eksploratora).</summary>
    public static class Native
    {
        public static void RoundCorners(Window w, bool dark)
        {
            try
            {
                var hwnd = new WindowInteropHelper(w).Handle;
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
                int d = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref d, sizeof(int)); // ciemna ramka okna
            }
            catch { /* Windows 10: zwykłe rogi */ }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        /// <summary>Okno wyboru folderu Windows (IFileOpenDialog z FOS_PICKFOLDERS). null = anulowano.</summary>
        public static string? PickFolder(Window owner, string title, string? start)
        {
            IFileOpenDialog? dlg = null;
            try
            {
                dlg = (IFileOpenDialog)new FileOpenDialogRcw();
                dlg.GetOptions(out uint opts);
                dlg.SetOptions(opts | 0x20 /* PICKFOLDERS */ | 0x40 /* FORCEFILESYSTEM */ | 0x800 /* PATHMUSTEXIST */);
                dlg.SetTitle(title);
                if (start != null)
                {
                    string? existing = start;
                    while (existing != null && !System.IO.Directory.Exists(existing)) existing = System.IO.Path.GetDirectoryName(existing);
                    if (existing != null && SHCreateItemFromParsingName(existing, IntPtr.Zero, typeof(IShellItem).GUID, out var item) == 0)
                    {
                        dlg.SetFolder(item);
                        Marshal.ReleaseComObject(item);
                    }
                }
                int hr = dlg.Show(new WindowInteropHelper(owner).Handle);
                if (hr != 0) return null;
                dlg.GetResult(out var result);
                result.GetDisplayName(0x80058000 /* SIGDN_FILESYSPATH */, out IntPtr p);
                try { return Marshal.PtrToStringUni(p); }
                finally
                {
                    Marshal.FreeCoTaskMem(p);
                    Marshal.ReleaseComObject(result);
                }
            }
            catch { return null; }
            finally { if (dlg != null) Marshal.ReleaseComObject(dlg); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRcw { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
            void GetResults(out IntPtr ppenum);
            void GetSelectedItems(out IntPtr ppsai);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }
    }
}
