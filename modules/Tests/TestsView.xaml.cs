using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Watted.Core.Modules;
using Watted.UI;

namespace Watted.Module.Tests
{
    public partial class TestsView : UserControl
    {
        private readonly TestsVM _vm;
        private readonly IModuleHost _host;

        public TestsView(TestsVM vm, IModuleHost host)
        {
            _vm = vm;
            _host = host;
            InitializeComponent();
            TestsRoot.DataContext = vm;
            // inna strona Watted: test klawiatury i mikrofon od razu się wyłączają
            IsVisibleChanged += (_, e) => { if (e.NewValue is false) vm.OnHidden(); };

            // przełączenie sekcji: nowa sekcja pojawia się płynnie (tylko ona - bez animowania całej strony)
            Loaded += (_, _) => { vm.PropertyChanged -= OnVm; vm.PropertyChanged += OnVm; };
            Unloaded += (_, _) => vm.PropertyChanged -= OnVm;
        }

        private void OnVm(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(TestsVM.Section)) return;
            FrameworkElement sec = _vm.Section switch
            {
                "cpu" => TestSecCpu,
                "ram" => TestSecRam,
                "gpu" => TestSecGpu,
                "disk" => TestSecDisk,
                "monitor" => TestSecMonitor,
                "input" => TestSecInput,
                "audio" => TestSecAudio,
                "battery" => TestSecBattery,
                "report" => TestSecReport,
                _ => TestSecStability,
            };
            Dispatcher.BeginInvoke(new Action(() => Anim.Play(sec)), DispatcherPriority.Loaded);
        }

        /// <summary>Sekcje powstają dopiero przy pierwszym otwarciu (szablony), więc wykresy zgłaszają się same.</summary>
        private void Chart_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not LiveChart c) return;
            switch (c.Name)
            {
                case "TestTempChart": c.TakeFrom(_vm.Stability.TempChart); _vm.Stability.TempChart = c; break;
                case "TestPowerChart": c.TakeFrom(_vm.Stability.PowerChart); _vm.Stability.PowerChart = c; break;
                case "TestClockChart": c.TakeFrom(_vm.Stability.ClockChart); _vm.Stability.ClockChart = c; break;
                case "BatteryChart": c.TakeFrom(_vm.Battery.Chart); _vm.Battery.Chart = c; break;
            }
        }

        private void InstallPawnIo_Click(object sender, RoutedEventArgs e) => _host.InstallPawnIo();

        // ------------------------------------------------------------------ test myszy: pole do klikania

        private static string? ButtonKey(MouseButton b) => b switch
        {
            MouseButton.Left => "left",
            MouseButton.Middle => "middle",
            MouseButton.Right => "right",
            MouseButton.XButton1 => "x1",
            MouseButton.XButton2 => "x2",
            _ => null,
        };

        private void MouseArea_Down(object sender, MouseButtonEventArgs e)
        {
            if (ButtonKey(e.ChangedButton) is { } k) _vm.Input.MouseDown(k);
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) _vm.Input.DoubleClick();
            e.Handled = true;
        }

        private void MouseArea_Up(object sender, MouseButtonEventArgs e)
        {
            if (ButtonKey(e.ChangedButton) is { } k) _vm.Input.MouseUp(k);
            e.Handled = true;
        }

        private void MouseArea_Wheel(object sender, MouseWheelEventArgs e)
        {
            _vm.Input.Wheel(e.Delta);
            e.Handled = true;
        }
    }
}
