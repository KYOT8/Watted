using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.UI
{
    /// <summary>
    /// Mały pokaz animacji paska głośności: pasek wchodzi, chwilę stoi i znika. Gra raz po najechaniu i po wybraniu,
    /// poza tym stoi w miejscu i nic nie odrysowuje.
    /// </summary>
    public sealed class FlyoutSample : FrameworkElement
    {
        private static DependencyProperty Reg(string name, Type type, object? def) =>
            DependencyProperty.Register(name, type, typeof(FlyoutSample), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));
        private static readonly DependencyProperty PhaseProperty = Reg("Phase", typeof(double), 0.5);
        private static readonly DependencyProperty InkProperty = Reg("Ink", typeof(Brush), Brushes.Gray);
        private static readonly DependencyProperty ShellProperty = Reg("Shell", typeof(Brush), Brushes.Gray);
        private static readonly DependencyProperty TrackProperty = Reg("Track", typeof(Brush), Brushes.Gray);
        private static readonly DependencyProperty DeskProperty = Reg("Desk", typeof(Brush), Brushes.Gray);

        /// <summary>expand, slide, pop, fade albo none - jak ustawienie FlyoutAnim.</summary>
        public string Kind { get; set; } = "expand";

        public FlyoutSample()
        {
            SetResourceReference(InkProperty, "AccentBrush");
            SetResourceReference(ShellProperty, "PopupBrush");
            SetResourceReference(TrackProperty, "TrackOffBrush");
            SetResourceReference(DeskProperty, "PreviewWallpaper");
            ToggleButton? card = null;
            Loaded += (_, _) =>
            {
                if (card != null) return;
                DependencyObject? up = this;
                while (up != null && up is not ToggleButton) up = VisualTreeHelper.GetParent(up);
                card = up as ToggleButton;
                if (card == null) return;
                card.MouseEnter += (_, _) => Play();
                card.Checked += (_, _) => { if (IsVisible) Play(); };
            };
        }

        private void Play()
        {
            if (!Anim.Enabled) return;
            BeginAnimation(PhaseProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(1500)) { FillBehavior = FillBehavior.Stop });
        }

        private static double Out(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);
        /// <summary>Z lekkim odbiciem, jak na prawdziwym pasku.</summary>
        private static double Back(double t) { t = Math.Clamp(t, 0, 1) - 1; return 1 + t * t * (2.3 * t + 1.3); }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, p = (double)GetValue(PhaseProperty);
            if (w < 20 || h < 20) return;
            const double enter = 0.3, leave = 0.72;
            bool going = p > leave;
            double t = p < enter ? p / enter : going ? 1 - (p - leave) / (1 - leave) : 1;   // 0 - schowany, 1 - na miejscu
            double soft = Out(t), bounce = going ? soft : Back(t);
            double fw = Math.Min(w - 16, 76), fh = 18, bw = fw, bh = fh, y = h - fh - 7, alpha = 1, inside = 1;
            switch (Kind)
            {
                case "expand":
                    double open = going ? Out((t - 0.35) / 0.65) : Back((t - 0.3) / 0.7);
                    bw = 16 + (fw - 16) * open;
                    bh = 12 + (fh - 12) * Out((t - 0.3) / 0.7);
                    y = h - 7 - bh + (1 - Out(t / 0.5)) * 18;
                    alpha = Math.Clamp(t * 4, 0, 1);
                    inside = Math.Clamp((t - 0.55) * 3, 0, 1);
                    break;
                case "slide": y += (1 - soft) * 30; break;
                case "pop": bw = fw * (0.6 + 0.4 * bounce); bh = fh * (0.6 + 0.4 * bounce); y = h - 7 - fh / 2 - bh / 2; alpha = Math.Clamp(t * 2.5, 0, 1); break;
                case "fade": alpha = soft; break;
                default: alpha = t > 0 && p is > 0.12 and < 0.88 or 0.5 ? 1 : 0; break;
            }
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 6, 6));
            dc.DrawRectangle((Brush?)GetValue(DeskProperty), null, new Rect(0, 0, w, h));
            dc.PushOpacity(alpha);
            var box = new Rect((w - bw) / 2, y, Math.Max(1, bw), Math.Max(1, bh));
            dc.DrawRoundedRectangle((Brush?)GetValue(ShellProperty), null, box, 6, 6);
            if (inside > 0 && box.Width > 30)
            {
                dc.PushOpacity(inside);
                double x = box.X + 16, line = box.Width - 24, mid = box.Y + box.Height / 2;
                dc.DrawEllipse((Brush?)GetValue(InkProperty), null, new Point(box.X + 9, mid), 2.4, 2.4);
                dc.DrawRoundedRectangle((Brush?)GetValue(TrackProperty), null, new Rect(x, mid - 1.5, line, 3), 1.5, 1.5);
                dc.DrawRoundedRectangle((Brush?)GetValue(InkProperty), null, new Rect(x, mid - 1.5, line * 0.62, 3), 1.5, 1.5);
                dc.Pop();
            }
            dc.Pop();
            dc.Pop();
        }
    }
}
