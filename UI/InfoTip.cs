using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Watted.UI
{
    /// <summary>
    /// Małe kółko "i" przy nazwie ustawienia - dłuższy opis pokazuje się po najechaniu (albo kliknięciu),
    /// zamiast stać pod każdym ustawieniem i zaśmiecać stronę.
    /// </summary>
    public sealed class InfoTip : Border
    {
        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register(nameof(Text), typeof(string), typeof(InfoTip), new PropertyMetadata("", (d, _) => ((InfoTip)d).Refresh()));

        public static readonly DependencyProperty MoreProperty =
            DependencyProperty.Register(nameof(More), typeof(string), typeof(InfoTip), new PropertyMetadata("", (d, _) => ((InfoTip)d).Refresh()));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

        /// <summary>Drugi akapit (np. uwaga), pokazywany pod pierwszym.</summary>
        public string More { get => (string)GetValue(MoreProperty); set => SetValue(MoreProperty, value); }

        private readonly ToolTip _tip;
        private readonly StackPanel _body;

        public InfoTip()
        {
            Width = 17;
            Height = 17;
            CornerRadius = new CornerRadius(8.5);
            BorderThickness = new Thickness(1.2);
            Margin = new Thickness(8, 0, 0, 0);
            VerticalAlignment = VerticalAlignment.Center;
            HorizontalAlignment = HorizontalAlignment.Left;
            Background = Brushes.Transparent;
            Cursor = Cursors.Help;
            Focusable = false;
            SetResourceReference(BorderBrushProperty, "MutedBrush");

            var i = new TextBlock
            {
                Text = "i",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0),
            };
            i.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Child = i;

            _body = new StackPanel { MaxWidth = 340 };
            _tip = new ToolTip { Content = _body, Placement = PlacementMode.Bottom, HorizontalOffset = -8, VerticalOffset = 6 };
            ToolTip = _tip;
            ToolTipService.SetInitialShowDelay(this, 120);
            ToolTipService.SetShowDuration(this, 60000);
            ToolTipService.SetBetweenShowDelay(this, 0);

            MouseEnter += (_, _) =>
            {
                SetResourceReference(BorderBrushProperty, "AccentBrush");
                i.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            };
            MouseLeave += (_, _) =>
            {
                SetResourceReference(BorderBrushProperty, "MutedBrush");
                i.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            };
            // klik w kółko nie przełącza ustawienia, przy którym stoi (np. przełącznika), tylko pokazuje opis
            PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                _tip.PlacementTarget = this;
                _tip.IsOpen = !_tip.IsOpen;
            };
            PreviewMouseLeftButtonUp += (_, e) => e.Handled = true;
        }

        private void Refresh()
        {
            _body.Children.Clear();
            foreach (var t in new[] { Text, More })
            {
                if (string.IsNullOrWhiteSpace(t)) continue;
                _body.Children.Add(new TextBlock
                {
                    Text = t,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5,
                    Margin = new Thickness(0, _body.Children.Count > 0 ? 8 : 0, 0, 0),
                });
            }
            Visibility = _body.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
