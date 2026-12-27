using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Własne powiadomienie Watted: karta w prawym dolnym rogu ekranu (nad paskiem zadań).
    /// Nie zależy od ustawień powiadomień Windows ani trybu "Nie przeszkadzać", nie kradnie fokusu.
    /// </summary>
    public sealed class NotificationPopup : Window
    {
        private static readonly List<NotificationPopup> Open = new();
        private const double W = 360, Gap = 10, Edge = 14;

        private readonly DispatcherTimer _timer;
        public event Action? Clicked;

        public static void Notify(string title, string text, Action onClick)
        {
            var p = new NotificationPopup(title, text);
            p.Clicked += onClick;
            Open.Add(p);
            p.Closed += (_, _) => { Open.Remove(p); Arrange(); };
            p.Show();
            Arrange();
        }

        private NotificationPopup(string title, string text)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Width = W;
            SizeToContent = SizeToContent.Height;
            Opacity = 0;

            var card = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 12, 14),
                Margin = new Thickness(10),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35 },
                Cursor = Cursors.Hand,
            };
            card.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var logo = new Image
            {
                Width = 32, Height = 32, Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top,
                Source = new BitmapImage(new Uri("pack://application:,,,/Assets/watted.ico")),
            };
            grid.Children.Add(logo);

            var texts = new StackPanel();
            var app = new TextBlock { Text = "Watted", FontSize = 11, Margin = new Thickness(0, 0, 0, 2) };
            app.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var t = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            var b = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
            b.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            texts.Children.Add(app);
            texts.Children.Add(t);
            texts.Children.Add(b);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var close = new Button
            {
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10 },
                Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6, -4, 0, 0),
                Cursor = Cursors.Hand, ToolTip = Loc.T("Close"),
            };
            close.SetResourceReference(StyleProperty, "FlatButton");
            close.Padding = new Thickness(0);
            close.Click += (_, e) => { e.Handled = true; FadeOut(); };
            Grid.SetColumn(close, 2);
            grid.Children.Add(close);

            card.Child = grid;
            card.MouseLeftButtonUp += (_, _) => { Clicked?.Invoke(); FadeOut(); };
            Content = card;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _timer.Tick += (_, _) => FadeOut();
            MouseEnter += (_, _) => _timer.Stop();
            MouseLeave += (_, _) => _timer.Start();

            SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(this).Handle;
                long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            };
            Loaded += (_, _) =>
            {
                BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
                _timer.Start();
            };
        }

        private bool _closing;
        private void FadeOut()
        {
            if (_closing) return;
            _closing = true;
            _timer.Stop();
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
            a.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, a);
        }

        /// <summary>Układa otwarte powiadomienia od dołu ekranu w górę (najnowsze na dole).</summary>
        private static void Arrange()
        {
            var area = SystemParameters.WorkArea;
            double bottom = area.Bottom - Edge + 10;
            for (int i = Open.Count - 1; i >= 0; i--)
            {
                var p = Open[i];
                p.UpdateLayout();
                double h = p.ActualHeight > 0 ? p.ActualHeight : 110;
                p.Left = area.Right - W - Edge + 10;
                p.Top = bottom - h;
                bottom -= h - 10 + Gap;
            }
            // za dużo naraz - najstarsze znikają
            for (int i = 0; i < Open.Count - 4; i++) Open[i].FadeOut();
        }

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    }
}
