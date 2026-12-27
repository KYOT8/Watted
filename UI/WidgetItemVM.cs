using System;
using System.Windows.Input;
using Watted.Core;

namespace Watted.UI
{
    public sealed class RelayCommand : ICommand
    {
        private readonly Action _run;
        private readonly Func<bool>? _can;

        public RelayCommand(Action run, Func<bool>? can = null) { _run = run; _can = can; }

        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => _can?.Invoke() ?? true;
        public void Execute(object? parameter) => _run();
        public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Jedna pozycja na liście wartości widżetu: włącz/wyłącz + przesuń w górę/w dół.</summary>
    public sealed class WidgetItemVM : ObservableObject
    {
        private readonly SettingsVM _owner;
        private bool _isOn;

        public WidgetItemVM(SettingsVM owner, string key, bool isOn)
        {
            _owner = owner;
            Key = key;
            _isOn = isOn;
            Up = new RelayCommand(() => _owner.MoveWidgetItem(this, -1), () => _owner.CanMove(this, -1));
            Down = new RelayCommand(() => _owner.MoveWidgetItem(this, 1), () => _owner.CanMove(this, 1));
            Loc.Changed += () => Raise(nameof(Name));
        }

        public string Key { get; }

        public string Name => Loc.T(Key switch
        {
            "total" => "ItemTotal",
            "cpu" => "ItemCpu",
            "gpu" => "ItemGpu",
            "cpuTemp" => "ItemCpuTemp",
            "gpuTemp" => "ItemGpuTemp",
            "cpuLoad" => "ItemCpuLoad",
            "gpuLoad" => "ItemGpuLoad",
            "battery" => "ItemBattery",
            "devices" => "ItemDevices",
            _ => Key,
        });

        internal void SyncFrom(AppSettings s)
        {
            _isOn = s.WidgetItems.Contains(Key);
            Raise(nameof(IsOn));
        }

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (!Set(ref _isOn, value)) return;
                _owner.OnWidgetItemToggled();
            }
        }

        /// <summary>Bateria laptopa tylko tam, gdzie jest bateria (na PC pozycja jest ukryta).</summary>
        public bool IsAvailable => Key != "battery" || _owner.HasLaptopBattery;
        internal void RaiseAvailable() => Raise(nameof(IsAvailable));

        public RelayCommand Up { get; }
        public RelayCommand Down { get; }
    }
}
