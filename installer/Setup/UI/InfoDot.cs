using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Watted.Setup.UI
{
    /// <summary>
    /// Kółko (i): po najechaniu albo kliknięciu pokazuje dymek z wyjaśnieniem - zamiast długiego tekstu na ekranie.
    /// </summary>
    public sealed class InfoDot : Button
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(InfoDot), new PropertyMetadata("", (d, e) => ((InfoDot)d)._text.Text = e.NewValue as string ?? ""));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }

        private readonly Popup _popup;
        private readonly Border _card;
        private readonly TextBlock _text = new TextBlock();
        private readonly DispatcherTimer _hover;

        public InfoDot()
        {
            _hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            Width = 20;
            Height = 20;
            Cursor = Cursors.Hand;
            Focusable = true;
            FocusVisualStyle = null;
            VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetIsEnabled(this, false);

            var ring = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.4) };
            ring.SetResourceReference(Border.BorderBrushProperty, "MutedBrush");
            var glyph = new TextBlock
            {
                Text = "i",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0),
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            ring.Child = glyph;
            var template = new ControlTemplate(typeof(InfoDot)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
            Template = template;
            Content = ring;
            MouseEnter += (_, __) =>
            {
                ring.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                _hover.Start();
            };
            MouseLeave += (_, __) =>
            {
                ring.SetResourceReference(Border.BorderBrushProperty, "MutedBrush");
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                _hover.Stop();
                if (!_pinned) Hide();
            };

            _text.TextWrapping = TextWrapping.Wrap;
            _text.FontSize = 12.5;
            _text.LineHeight = 18;
            _text.MaxWidth = 290;
            _text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            _card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 11),
                Margin = new Thickness(8, 6, 8, 14),
                Child = _text,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.35, Direction = 270 },
            };
            _card.SetResourceReference(Border.BackgroundProperty, "CardHoverBrush");
            _card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            _popup = new Popup
            {
                Child = _card,
                AllowsTransparency = true,
                PlacementTarget = this,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = -14,
                StaysOpen = true,
                PopupAnimation = PopupAnimation.None,
            };
            _popup.Closed += (_, __) => _pinned = false;
            _hover.Tick += (_, __) => { _hover.Stop(); Show(); };
            LostKeyboardFocus += (_, __) => { _pinned = false; Hide(); };
            Unloaded += (_, __) => { _popup.IsOpen = false; _hover.Stop(); };
            IsVisibleChanged += (_, __) => { if (!IsVisible) _popup.IsOpen = false; };
        }

        private bool _pinned;

        protected override void OnClick()
        {
            // kliknięcie przypina dymek (drugie zamyka); kafelek pod spodem nie jest przełączany
            _pinned = !_pinned || !_popup.IsOpen;
            if (_pinned) Show(); else Hide();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _popup.IsOpen) { _pinned = false; Hide(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        private void Show()
        {
            if (string.IsNullOrEmpty(Text) || _popup.IsOpen) return;
            _popup.IsOpen = true;
            Anim.In(_card, 0, -6, 260);
        }

        private void Hide()
        {
            if (!_popup.IsOpen) return;
            Anim.Out(_card, 0, -4, 140, () => { if (!_pinned) _popup.IsOpen = false; _card.Visibility = Visibility.Visible; });
        }
    }
}
