using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Watted.UI;

namespace Watted.Module.Tools
{
    public partial class ToolsView : UserControl
    {
        private readonly ToolsVM _vm;

        public ToolsView(ToolsVM vm)
        {
            _vm = vm;
            InitializeComponent();
            ToolsRoot.DataContext = vm;
            // inna strona Watted: odświeżanie Wi-Fi staje
            IsVisibleChanged += (_, e) => { if (e.NewValue is false) vm.OnHidden(); };
        }

        // sekcje powstają przy pierwszym otwarciu (szablony) - wykresy zgłaszają się same
        private void PingChart_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is LiveChart c) { c.TakeFrom(_vm.Network.Chart); _vm.Network.Chart = c; }
        }

        private void SpeedChart_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is LiveChart c) { c.TakeFrom(_vm.Speed.Chart); _vm.Speed.Chart = c; }
        }

        private void SpaceRow_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is SpaceRowVM row) _vm.Space.Open(row);
        }

        private void File_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is CleanFile f) SpaceVM.Reveal(f.Path);
        }

        private void DupReveal_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is DupFileVM f) SpaceVM.Reveal(f.Path);
        }

        private void Reinstall_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is RemovedAppVM r) _vm.Apps.Reinstall(r);
        }

        private void Forget_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is RemovedAppVM r) _vm.Apps.Forget(r);
        }

        private void Gateway_Click(object sender, RoutedEventArgs e) => _vm.Network.UseGateway();
    }
}
