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

        /// <summary>Taktowanie (MHz): dla procesora średnia z rdzeni, dla karty - rdzeń graficzny.</summary>
        public double? ClockMHz { get; set; }

        /// <summary>Temperatura z zapasowego źródła (strefa termiczna ACPI) - przybliżona, nie z samego procesora.</summary>
        public bool TempApprox { get; set; }

        /// <summary>Biblioteka czujników nie dała temperatury procesora (zwykle brak albo niedziałający sterownik PawnIO).</summary>
        public bool CpuSensorsLimited { get; set; }

        /// <summary>Czy wliczać do sumy (zintegrowana grafika jest już w poborze CPU).</summary>
        public bool CountsToTotal { get; init; } = true;
        public bool IsIntegratedGpu { get; init; }
        public bool IsEstimate { get; init; }
        public string? Note { get; set; }
        public List<DetailReading> Details { get; } = new();
    }

    /// <summary>Wentylator (płyta główna albo karta graficzna).</summary>
    public sealed class FanReading
    {
        public string Id { get; init; } = "";
        public string Name { get; init; } = "";
        public double Rpm { get; init; }
        /// <summary>Ustawienie sterowania w % (jeśli czujnik je podaje).</summary>
        public double? ControlPercent { get; init; }
        public bool IsGpu { get; init; }
        /// <summary>Wentylator procesora (nazwa ze sterownika płyty).</summary>
        public bool IsCpuFan { get; init; }
        /// <summary>Stoi, bo sterowanie jest ustawione prawie na 0 % (tryb półpasywny) - nie awaria.</summary>
        public bool IsIntentionalStop => Rpm < 1 && ControlPercent is < 10;
    }

    /// <summary>Temperatura z płyty głównej (chipset, sekcja zasilania, czujniki systemowe).</summary>
    public sealed record BoardTempReading(string Id, string Name, double Celsius);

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
        /// <summary>Zanim przyjdzie pierwszy odczyt.</summary>
        internal static readonly Snapshot Empty = new();

        public DateTime Time { get; init; } = DateTime.Now;

        /// <summary>Ile sekund minęło od poprzedniego odczytu (w tle i przy zgaszonym ekranie odczyty są rzadsze).</summary>
        public double Elapsed { get; set; } = 1;

        /// <summary>Tyle punktów wykresu zajmuje ten odczyt przy odświeżaniu z ustawień.</summary>
        public int Steps(int refreshSeconds) => (int)Math.Clamp(Math.Round(Elapsed / Math.Max(1, refreshSeconds)), 1, 4000);

        /// <summary>Przerwa dłuższa niż najrzadszy odczyt - komputer spał.</summary>
        public bool AfterGap => Elapsed > 90;

        public List<ComponentReading> Components { get; init; } = new();
        public double? TotalWatts { get; set; }
        public string TotalLabel { get; set; } = "";
        public bool TotalIsPartial { get; set; }
        public bool OnBattery { get; set; }
        public BatteryReading? Battery { get; set; }

        /// <summary>Wentylatory i temperatury płyty głównej (odczyt co 2 s; puste, gdy płyta ich nie podaje).</summary>
        public List<FanReading> Fans { get; set; } = new();
        public List<BoardTempReading> BoardTemps { get; set; } = new();
        public string BoardName { get; set; } = "";

        /// <summary>Urządzenia Bluetooth z baterią (mysz, klawiatura, słuchawki...).</summary>
        public List<PeripheralReading> Peripherals { get; set; } = new();
        public bool CpuPowerMissing { get; set; }

        /// <summary>Temperatura procesora niedostępna albo tylko przybliżona (bez sterownika PawnIO).</summary>
        public bool CpuSensorsLimited { get; set; }

        /// <summary>Wczesny odczyt (tylko bateria), zanim czujniki CPU/GPU zostaną wykryte.</summary>
        public bool Initializing { get; init; }
        public string? HardwareError { get; set; }
    }
}
