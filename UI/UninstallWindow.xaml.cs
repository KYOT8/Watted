using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Okno odinstalowania: co jeszcze posprzątać → usuwanie z paskiem → gotowe.
    /// Na końcu można (nie trzeba) zostawić opinię - otwiera się GitHub z gotowym tekstem, który wysyła sam użytkownik.
    /// </summary>
    public partial class UninstallWindow : Window
    {
        private const string IssuesUrl = "https://github.com/KYOT8/Watted/issues/new";

        private readonly Func<Uninstaller.Choice, Action<string>, Uninstaller.DriverState> _work;
        private readonly CheckBox _data;
        private readonly CheckBox? _plans, _tweaks, _driver;
        private readonly List<(string Key, CheckBox Box)> _reasons = new();
        private bool _busy;

        /// <summary>Usuwanie zostało wykonane (zamknięcie wcześniej = anulowanie).</summary>
        public bool Removed { get; private set; }

        internal UninstallWindow(int planCount, bool driverPresent, bool hasTweaks, Func<Uninstaller.Choice, Action<string>, Uninstaller.DriverState> work)
        {
            _work = work;
            InitializeComponent();
            SourceInitialized += (_, _) => DarkTitleBar();

            AskTitle.Text = Loc.T("UnAskTitle");
            AskLead.Text = Loc.T("UnAskLead");
            AlwaysText.Text = Loc.T("UnAlwaysShort");
            CancelBtn.Content = Loc.T("UnCancel");
            RemoveBtn.Content = Loc.T("UnRemove");

            _data = Option(Loc.T("UnOptData"), Loc.T("UnOptDataHint"), true, first: true);
            if (planCount > 0) _plans = Option(Loc.F("UnOptPlans", planCount), Loc.T("UnOptPlansHint"), true);
            if (hasTweaks) _tweaks = Option(Loc.T("UnOptTweaks"), Loc.T("UnOptTweaksHint"), true);
            if (driverPresent) _driver = Option(Loc.T("UnOptDriver"), Loc.T("UnOptDriverHint"), false);

            Closing += (_, e) => { if (_busy) e.Cancel = true; };   // w trakcie usuwania okno zostaje
            Loaded += (_, _) => Anim.Play(PageAsk);
        }

        /// <summary>Wiersz z przełącznikiem: krótka nazwa, opis w kółku (i).</summary>
        private CheckBox Option(string title, string hint, bool on, bool first = false)
        {
            if (!first) Options.Children.Add(new Border { Height = 1, Margin = new Thickness(0, 2, 0, 2), Background = (Brush)FindResource("DividerBrush") });
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(new InfoTip { Text = hint });
            var box = new CheckBox { Content = label, IsChecked = on, Margin = new Thickness(0, 12, 0, 12) };
            box.Style = (Style)FindResource("ToggleSwitch");
            Options.Children.Add(box);
            return box;
        }

        // ------------------------------------------------------------------ przyciski

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        private async void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            var choice = new Uninstaller.Choice(_data.IsChecked == true, _plans?.IsChecked == true, _driver?.IsChecked == true, _tweaks?.IsChecked == true);

            WorkTitle.Text = Loc.T("UnWorking");
            WorkStep.Text = "";
            Show(PageWork);

            // usuwanie w tle - okno odpowiada i pasek płynie
            void Step(string key) => Dispatcher.BeginInvoke(new Action(() => WorkStep.Text = Loc.T(key)));
            var driver = Uninstaller.DriverState.Ok;
            try { driver = await Task.Run(() => _work(choice, Step)); }
            catch (Exception ex) { Log.Write("Uninstall", ex); }

            Removed = true;
            _busy = false;
            ShowDone(driver);
        }

        private void ShowDone(Uninstaller.DriverState driver)
        {
            DoneTitle.Text = Loc.T("UnDoneTitle");
            DoneLead.Text = Loc.T("UnDoneLead");
            if (driver != Uninstaller.DriverState.Ok)
            {
                DriverWarnText.Text = Loc.T(driver == Uninstaller.DriverState.Failed ? "UnDriverFail" : "UnDriverRestart");
                DriverWarn.Visibility = Visibility.Visible;
            }
            FbTitle.Text = Loc.T("FbTitle");
            FbOptional.Text = Loc.T("FbOptional");
            FbPlaceholder.Text = Loc.T("FbPlaceholder");
            FbSendText.Text = Loc.T("FbSend");
            FbNote.Text = Loc.T("FbNote");
            CloseBtn.Content = Loc.T("UnClose");

            var chip = (Style)FindResource("Chip");
            foreach (var key in new[] { "FbNeed", "FbBug", "FbHeavy", "FbFeatures", "FbLook", "FbOther" })
            {
                var box = new CheckBox { Content = Loc.T(key), Style = chip };
                _reasons.Add((key, box));
                FbReasons.Children.Add(box);
            }

            Show(PageDone);
            PopMark();
            CloseBtn.Focus();
        }

        private void FbText_TextChanged(object sender, TextChangedEventArgs e) =>
            FbPlaceholder.Visibility = FbText.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Otwiera GitHuba z gotowym zgłoszeniem (wersja, Windows, zaznaczone powody, tekst). Nic nie jest wysyłane
        /// automatycznie - użytkownik sam decyduje na stronie, czy je wysłać.
        /// </summary>
        private void FbSend_Click(object sender, RoutedEventArgs e)
        {
            var reasons = _reasons.Where(r => r.Box.IsChecked == true).Select(r => Loc.T(r.Key)).ToList();
            string ver = UpdateChecker.Current.ToString(3);
            string body =
                $"**{Loc.T("FbBodyVersion")}:** {ver}\n" +
                $"**Windows:** {Environment.OSVersion.Version}\n" +
                (reasons.Count > 0 ? $"**{Loc.T("FbBodyReasons")}:** {string.Join(", ", reasons)}\n" : "") +
                $"\n{FbText.Text.Trim()}\n";
            string title = Loc.F("FbIssueTitle", ver);
            string url = $"{IssuesUrl}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
            try
            {
                // przez Eksplorator: przeglądarka otwiera się jako zwykły użytkownik, nie z uprawnieniami administratora
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + url + "\"") { UseShellExecute = true });
            }
            catch
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            }
            FbNote.Text = Loc.T("FbThanks");
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        // ------------------------------------------------------------------ wygląd

        private void Show(FrameworkElement page)
        {
            foreach (var p in new FrameworkElement[] { PageAsk, PageWork, PageDone })
                p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
            Anim.Play(page);
        }

        private void PopMark()
        {
            if (!Anim.Enabled) return;
            DoneMark.RenderTransformOrigin = new Point(0.5, 0.5);
            var s = new ScaleTransform(0.5, 0.5);
            DoneMark.RenderTransform = s;
            var back = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
            var pop = new DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(480)) { EasingFunction = back };
            s.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            DoneTick.StrokeDashArray = new DoubleCollection { 10, 10 };
            DoneTick.StrokeDashOffset = 10;
            DoneTick.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(520))
            {
                BeginTime = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
        }

        private void DarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int dark = ThemeManager.IsLight ? 0 : 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));
            }
            catch { /* tylko kosmetyka */ }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    }
}
