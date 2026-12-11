using System;
using System.Collections.Generic;

namespace Watted.Core
{
    public enum ComponentKind { Cpu, Gpu, Rest }

    /// <summary>Jedna pozycja rozbicia (np. "Rdzenie 42 W").</summary>
    public sealed record DetailReading(string Label, double? Watts);

    /// <summary>Odczyt jednego komponentu w danej sekundzie.</summary>
    public sealed class ComponentReading
    {
        public string Id { get; init; } = "";
        public ComponentKind Kind { get; init; }
        public string TypeLabel { get; init; } = "";
        public string Name { get; init; } = "";
        public double? Watts { get; set; }
        public double? TemperatureC { get; set; }
        public double? LoadPercent { get; set; }

        /// <summary>Czy wliczać do sumy (zintegrowana grafika jest już w poborze CPU).</summary>
        public bool CountsToTotal { get; init; } = true;
        public bool IsIntegratedGpu { get; init; }
        public bool IsEstimate { get; init; }
        public string? Note { get; set; }
        public List<DetailReading> Details { get; } = new();
    }

    public sealed class BatteryReading
    {
        public string? Name { get; set; }
        public double? DesignWh { get; set; }
        public double? FullChargeWh { get; set; }
        public double? RemainingWh { get; set; }
        public double? HealthPercent { get; set; }
        public int? CycleCount { get; set; }
        public double? ChargePercent { get; set; }

        public bool OnAcPower { get; set; }
        public bool IsCharging { get; set; }
        public bool IsDischarging { get; set; }

        /// <summary>Moc rozładowania (gdy na baterii) w W.</summary>
        public double? DischargeW { get; set; }

        /// <summary>Moc ładowania w W.</summary>
        public double? ChargeW { get; set; }

        public TimeSpan? TimeEstimate { get; set; }
        public string TimeLabel { get; set; } = "";
    }

    public sealed class Snapshot
    {
        public DateTime Time { get; init; } = DateTime.Now;
        public List<ComponentReading> Components { get; init; } = new();
        public double? TotalWatts { get; set; }
        public string TotalLabel { get; set; } = "";
        public bool TotalIsPartial { get; set; }
        public bool OnBattery { get; set; }
        public BatteryReading? Battery { get; set; }

        /// <summary>Urządzenia Bluetooth z baterią (mysz, klawiatura, słuchawki...).</summary>
        public List<PeripheralReading> Peripherals { get; set; } = new();
        public bool CpuPowerMissing { get; set; }

        /// <summary>Wczesny odczyt (tylko bateria), zanim czujniki CPU/GPU zostaną wykryte.</summary>
        public bool Initializing { get; init; }
        public string? HardwareError { get; set; }
    }
}
