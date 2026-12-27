using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watted.Core;
using static Watted.UI.Motion;

namespace Watted.UI
{
    /// <summary>Widżet "Notatka": pisze się prosto na pulpicie, zapisuje się sama.</summary>
    internal sealed class NoteView : Grid
    {
        private readonly AppSettings _s;
        private readonly TextBox _text;
        private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(900) };

        /// <param name="activate">Okno widżetu normalnie nie bierze klawiatury - tu na chwilę musi.</param>
        public NoteView(AppSettings s, Action activate)
        {
            _s = s;
            MinHeight = 96;
            _text = new TextBox
            {
                Text = s.DeskNote, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = AppSettings.MaxNote, FontSize = 14.5, MaxHeight = 380, Padding = new Thickness(0),
                BorderThickness = new Thickness(0), Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Top, VerticalAlignment = VerticalAlignment.Stretch, Cursor = Cursors.IBeam,
            };
            var hint = new TextBlock { Text = Loc.T("DkNoteHint"), FontSize = 14.5, Margin = new Thickness(2, 0, 0, 0), IsHitTestVisible = false, Visibility = s.DeskNote.Length == 0 ? Visibility.Visible : Visibility.Collapsed };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Children.Add(_text);
            Children.Add(hint);
            _text.PreviewMouseLeftButtonDown += (_, _) => { if (!_text.IsKeyboardFocused) { activate(); _text.Focus(); } };
            _text.TextChanged += (_, _) =>
            {
                hint.Visibility = _text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _s.DeskNote = _text.Text;
                _save.Stop();
                _save.Start();
            };
            _text.LostKeyboardFocus += (_, _) => Flush();
            _text.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Keyboard.ClearFocus(); e.Handled = true; } };
            _save.Tick += (_, _) => Flush();
            Unloaded += (_, _) => Flush();
        }

        public void Flush()
        {
            if (!_save.IsEnabled) return;
            _save.Stop();
            _s.Save();
        }
    }

    /// <summary>Widżet "Odliczanie": ile dni zostało do wybranej daty.</summary>
    internal sealed class CountdownView : StackPanel
    {
        private readonly AppSettings _s;
        private readonly TextBlock _name, _number, _unit, _date;

        public CountdownView(AppSettings s, Func<double, string, bool, TextBlock> text)
        {
            _s = s;
            _name = text(15, "TextBrush", false);
            _name.FontWeight = FontWeights.SemiBold;
            _name.TextWrapping = TextWrapping.Wrap;
            _number = text(48, "AccentBrush", true);
            _number.FontWeight = FontWeights.SemiBold;
            _unit = text(15, "TextBrush", false);
            _unit.VerticalAlignment = VerticalAlignment.Bottom;
            _unit.Margin = new Thickness(10, 0, 0, 10);
            _date = text(13, "MutedBrush", false);
            Children.Add(_name);
            Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-2, -4, 0, -2), Children = { _number, _unit } });
            Children.Add(_date);
            Update(DateTime.Now);
        }

        public void Update(DateTime now)
        {
            var c = Loc.Culture;
            var day = Countdown.Parse(_s.DeskCountDate);
            _name.Text = _s.DeskCountName.Length > 0 ? _s.DeskCountName : Loc.T("DkCountdown");
            if (day is not { } d)
            {
                _number.Visibility = _unit.Visibility = Visibility.Collapsed;
                _date.Text = Loc.T("DkPickDate");
                return;
            }
            var (n, unit) = Countdown.Left(d, now);
            _number.Visibility = n == 0 ? Visibility.Collapsed : Visibility.Visible;
            _number.Text = Math.Abs(n).ToString("0", c);
            _unit.Visibility = Visibility.Visible;
            _unit.Text = Loc.T(unit);
            _unit.FontSize = n == 0 ? 34 : 15;
            _unit.Margin = n == 0 ? new Thickness(2, 6, 0, 4) : new Thickness(10, 0, 0, 10);
            _date.Text = d.ToString("D", c);
        }
    }

    /// <summary>Widżet "Zdjęcie": jeden obraz w ramce o jego proporcjach.</summary>
    internal sealed class PhotoView : Border
    {
        public const double Low = 110, High = 420;

        private readonly AppSettings _s;
        private readonly double _width;
        private readonly Action<bool> _filled;
        private int _turn;

        /// <param name="filled">true: zdjęcie zajmuje cały widżet, bez odstępów.</param>
        public PhotoView(AppSettings s, double width, Action<bool> filled)
        {
            (_s, _width, _filled) = (s, width, filled);
            Load();
        }

        public void Load()
        {
            int turn = ++_turn;
            string path = _s.DeskPhoto;
            if (path.Length == 0) { Say("DkPhotoEmpty"); return; }
            int pixels = (int)Math.Ceiling(_width * _s.DeskScale / 100.0 * 1.5);
            Task.Run(() => Photo(path, pixels)).ContinueWith(t =>
            {
                if (turn != _turn) return;
                if (t.IsFaulted || t.Result == null) { if (t.Exception?.InnerException is { } ex) Log.Write("Photo: " + ex.Message); Say("DkPhotoFail"); return; }
                Show(t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void Say(string key)
        {
            _filled(false);
            Background = null;
            Height = double.NaN;
            var text = new TextBlock { Text = Loc.T(key), FontSize = 13.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            var icon = new IconView { Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0), Data = Application.Current?.TryFindResource("IcoPhoto") as Geometry };
            icon.SetResourceReference(IconView.StrokeProperty, "AccentBrush");
            var row = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Children = { icon, text } };
            row.MouseLeftButtonDown += (_, e) => { e.Handled = true; Dispatcher.BeginInvoke(Pick); };
            Child = row;
        }

        private void Show(BitmapSource picture)
        {
            _filled(true);
            Child = null;
            CornerRadius = new CornerRadius(15);
            Height = Math.Clamp(_width * picture.PixelHeight / picture.PixelWidth, Low, High);
            Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public event Action? Picked;

        public void Pick()
        {
            if (PickFile() is { } file) Use(file);
        }

        public static string? PickFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = Loc.T("DkPhotoPick"), Filter = Loc.T("DkPhotoFilter") + "|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.heic;*.avif;*.tif;*.tiff" };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        }

        public void Use(string file)
        {
            _s.DeskPhoto = file;
            _s.Save();
            Load();
            Picked?.Invoke();
        }

        /// <summary>Zdjęcie zmniejszone do szerokości widżetu i obrócone tak, jak trzymano telefon.</summary>
        public static BitmapSource Photo(string path, int width)
        {
            int turn = 0;
            double ratio = 1;
            using (var f = File.OpenRead(path))
            {
                var frame = BitmapDecoder.Create(f, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
                ratio = frame.PixelHeight / (double)Math.Max(1, frame.PixelWidth);
                try { if ((frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort o) turn = o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 }; }
                catch (NotSupportedException) { }       // format bez takich danych
            }
            using var again = File.OpenRead(path);
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            // na boku szerokość widżetu to wysokość pliku
            if (turn is 90 or 270) b.DecodePixelHeight = width; else b.DecodePixelWidth = width;
            // bardzo wysokie i bardzo szerokie zdjęcia są przycinane - nie schodzą poniżej potrzebnej wysokości
            if (turn is 0 or 180 && ratio * width < Low * 1.5) { b.DecodePixelWidth = 0; b.DecodePixelHeight = (int)(Low * 2); }
            b.StreamSource = again;
            b.EndInit();
            b.Freeze();
            if (turn == 0) return b;
            var t = new TransformedBitmap(b, new RotateTransform(turn));
            t.Freeze();
            return t;
        }
    }
}
