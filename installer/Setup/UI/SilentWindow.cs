using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Watted.Setup.UI
{
    /// <summary>Małe okno aktualizacji uruchomionej z Watted (/SILENT): tylko postęp, bez pytań.</summary>
    public sealed class SilentWindow : Window
    {
        private readonly ProgressRing _ring;
        private readonly TextBlock _percent;

        public SilentWindow()
        {
            Title = "Watted";
            Width = 440;
            Height = 150;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Topmost = true;
            SetResourceReference(BackgroundProperty, "BgBrush");
            SetResourceReference(ForegroundProperty, "TextBrush");
            FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
            UseLayoutRounding = true;
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 150, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(0), UseAeroCaptionButtons = false });
            try { Icon = new BitmapImage(new System.Uri("pack://application:,,,/icon.png")); } catch { }

            _ring = new ProgressRing { Width = 64, Height = 64, Thickness = 7 };
            _ring.SetResourceReference(ProgressRing.TrackProperty, "TrackBrush");
            _ring.SetResourceReference(ProgressRing.FillProperty, "AccentBrush");
            _percent = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Text = "0%" };
            var ringBox = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(26, 0, 20, 0) };
            ringBox.Children.Add(_ring);
            ringBox.Children.Add(_percent);

            var title = new TextBlock { Text = S.T("SilentTitle"), FontSize = 17, FontWeight = FontWeights.SemiBold };
            var lead = new TextBlock { Text = S.T("SilentLead"), FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            lead.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
            text.Children.Add(title);
            text.Children.Add(lead);

            var dock = new DockPanel();
            DockPanel.SetDock(ringBox, Dock.Left);
            dock.Children.Add(ringBox);
            dock.Children.Add(text);
            Content = dock;

            SourceInitialized += (_, __) => Native.RoundCorners(this, !Theme.IsLight);
            Loaded += (_, __) => Anim.In(dock, 0, 10, 380);
        }

        public void SetProgress(double fraction)
        {
            Anim.To(_ring, ProgressRing.ValueProperty, fraction, 300);
            _percent.Text = ((int)(fraction * 100)).ToString() + "%";
        }
    }
}
