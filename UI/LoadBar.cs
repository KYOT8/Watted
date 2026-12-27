using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.UI
{
    /// <summary>
    /// Pasek ładowania bez znanego postępu: płynący odcinek w kolorze akcentu (jak na ekranie powitalnym i w instalatorze).
    /// Animacja działa tylko wtedy, gdy pasek widać.
    /// </summary>
    public sealed class LoadBar : Grid
    {
        private const double RunWidth = 120;
        private readonly Border _run;
        private readonly TranslateTransform _move = new(-RunWidth, 0);

        public LoadBar()
        {
            Height = 4;
            ClipToBounds = true;
            var track = new Border { CornerRadius = new CornerRadius(2) };
            track.SetResourceReference(Border.BackgroundProperty, "TrackOffBrush");
            Children.Add(track);
            _run = new Border { Width = RunWidth, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), RenderTransform = _move };
            _run.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            Children.Add(_run);
            IsVisibleChanged += (_, _) => Restart();
            SizeChanged += (_, _) => Restart();
        }

        private void Restart()
        {
            if (!IsVisible || ActualWidth <= 0 || !Anim.Enabled)
            {
                _move.BeginAnimation(TranslateTransform.XProperty, null);
                _move.X = Anim.Enabled ? -RunWidth : Math.Max(0, (ActualWidth - RunWidth) / 2);
                return;
            }
            _move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-RunWidth, ActualWidth, TimeSpan.FromMilliseconds(1300))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }
    }
}
