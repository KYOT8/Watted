using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>Wiersz dysku w karcie "Dyski".</summary>
    public sealed class DriveRowVM : ObservableObject
    {
        public DriveRowVM(int number) { Number = number; }
        public int Number { get; }

        private string _name = "", _sub = "", _state = "", _problems = "", _temp = "", _life = "", _written = "", _hours = "";
        private DriveState _kind;
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Sub { get => _sub; set => Set(ref _sub, value); }
        public string StateText { get => _state; set => Set(ref _state, value); }
        public DriveState State
        {
            get => _kind;
            set { if (Set(ref _kind, value)) { Raise(nameof(IsGood)); Raise(nameof(IsWarn)); Raise(nameof(IsBad)); Raise(nameof(IsUnknown)); } }
        }
        public bool IsGood => _kind == DriveState.Good;
        public bool IsWarn => _kind == DriveState.Warning;
        public bool IsBad => _kind == DriveState.Bad;
        public bool IsUnknown => _kind == DriveState.Unknown;
        public string Problems { get => _problems; set { if (Set(ref _problems, value)) Raise(nameof(HasProblems)); } }
        public bool HasProblems => _problems.Length > 0;

        public string Temp { get => _temp; set { if (Set(ref _temp, value)) Raise(nameof(HasTemp)); } }
        public string Life { get => _life; set { if (Set(ref _life, value)) Raise(nameof(HasLife)); } }
        public string Written { get => _written; set { if (Set(ref _written, value)) Raise(nameof(HasWritten)); } }
        public string Hours { get => _hours; set { if (Set(ref _hours, value)) Raise(nameof(HasHours)); } }
        public bool HasTemp => _temp.Length > 0;
        public bool HasLife => _life.Length > 0;
        public bool HasWritten => _written.Length > 0;
        public bool HasHours => _hours.Length > 0;

        private double _lifeFraction;
        public double LifeFraction { get => _lifeFraction; set => Set(ref _lifeFraction, value); }

        // --- uszkodzenia i błędy (pokazywane tylko, gdy dysk je podaje)
        private string _bad = "", _badTip = "", _media = "", _spare = "", _unsafe = "", _crc = "";
        private bool _badWarn, _mediaWarn;
        /// <summary>Uszkodzone sektory razem (SATA / HDD).</summary>
        public string BadSectors { get => _bad; set { if (Set(ref _bad, value)) Raise(nameof(HasBadSectors)); } }
        public bool HasBadSectors => _bad.Length > 0;
        /// <summary>Rozbicie: przeniesione / niestabilne / nieczytelne.</summary>
        public string BadSectorsTip { get => _badTip; set => Set(ref _badTip, value); }
        public bool BadSectorsWarn { get => _badWarn; set => Set(ref _badWarn, value); }
        /// <summary>NVMe: błędy nośnika.</summary>
        public string MediaErrors { get => _media; set { if (Set(ref _media, value)) Raise(nameof(HasMediaErrors)); } }
        public bool HasMediaErrors => _media.Length > 0;
        public bool MediaErrorsWarn { get => _mediaWarn; set => Set(ref _mediaWarn, value); }
        /// <summary>NVMe: zapas komórek.</summary>
        public string Spare { get => _spare; set { if (Set(ref _spare, value)) Raise(nameof(HasSpare)); } }
        public bool HasSpare => _spare.Length > 0;
        /// <summary>NVMe: nagłe wyłączenia (bez zamknięcia systemu).</summary>
        public string Unsafe { get => _unsafe; set { if (Set(ref _unsafe, value)) Raise(nameof(HasUnsafe)); } }
        public bool HasUnsafe => _unsafe.Length > 0;
        /// <summary>SATA: błędy transmisji - tylko gdy są.</summary>
        public string Crc { get => _crc; set { if (Set(ref _crc, value)) Raise(nameof(HasCrc)); } }
        public bool HasCrc => _crc.Length > 0;
    }

    /// <summary>Karta "Dyski" (zdrowie SMART) na stronie Start.</summary>
    public sealed class DrivesVM : ObservableObject
    {
        public ObservableCollection<DriveRowVM> Rows { get; } = new();
        public bool HasRows => Rows.Count > 0;
        private List<DriveHealthInfo> _last = new();
        public IReadOnlyList<DriveHealthInfo> Last => _last;

        private string _updated = "";
        public string Updated { get => _updated; private set => Set(ref _updated, value); }

        public void Update(List<DriveHealthInfo> drives)
        {
            // dysk talerzowy odczytany bez liczników (żeby go nie budzić) - zostawiamy poprzednie wartości
            foreach (var d in drives)
            {
                var old = _last.FirstOrDefault(o => o.Number == d.Number);
                if (old == null || !d.IsHdd || d.TempC != null || d.PowerOnHours != null) continue;
                d.TempC = old.TempC;
                d.PowerOnHours = old.PowerOnHours;
                d.WearPercent ??= old.WearPercent;
                d.ReadErrors ??= old.ReadErrors;
                d.ReallocatedSectors ??= old.ReallocatedSectors;
                d.PendingSectors ??= old.PendingSectors;
                d.UncorrectableSectors ??= old.UncorrectableSectors;
                d.ReportedUncorrectable ??= old.ReportedUncorrectable;
                d.CrcErrors ??= old.CrcErrors;
                // ocena z liczników zostaje do następnego pełnego odczytu (inaczej stan "skakałby"
                // między ostrzeżeniem a dobrym i powiadomienie o pogorszeniu wracałoby za każdym razem)
                if (old.State > d.State) d.State = old.State;
                foreach (var p in old.Problems)
                    if (!d.Problems.Contains(p)) d.Problems.Add(p);
            }
            _last = drives;
            for (int i = Rows.Count - 1; i >= 0; i--)
                if (drives.All(d => d.Number != Rows[i].Number)) Rows.RemoveAt(i);
            foreach (var d in drives)
            {
                var row = Rows.FirstOrDefault(r => r.Number == d.Number);
                if (row == null)
                {
                    row = new DriveRowVM(d.Number);
                    Rows.Add(row);
                }
                Fill(row, d);
            }
            Updated = Loc.F("DrUpdated", DateTime.Now.ToString("t", Loc.Culture));
            Raise(nameof(HasRows));
        }

        public void Relocalize()
        {
            foreach (var d in _last)
                if (Rows.FirstOrDefault(r => r.Number == d.Number) is { } row) Fill(row, d);
        }

        private static void Fill(DriveRowVM row, DriveHealthInfo d)
        {
            row.Name = d.Name.Length > 0 ? d.Name : Loc.F("DrDisk", d.Number);
            var sub = new List<string>();
            if (d.Type.Length > 0) sub.Add(d.Type);
            if (d.SizeBytes > 0) sub.Add(SpecFmt.DiskSize(d.SizeBytes));
            row.Sub = string.Join(" · ", sub);
            row.State = d.State;
            row.StateText = Loc.T(d.State switch
            {
                DriveState.Good => "DrGood",
                DriveState.Warning => "DrWarn",
                DriveState.Bad => "DrBad",
                _ => "DrUnknown",
            });
            row.Problems = string.Join(" · ", d.Problems.Select(Loc.T));
            row.Temp = d.TempC is { } t ? $"{t:0} °C" : "";
            row.Life = d.LifePercent is { } l ? $"{l} %" : "";
            row.LifeFraction = (d.LifePercent ?? 0) / 100.0;
            row.Written = d.WrittenTB is { } w && w > 0
                ? (w >= 1 ? w.ToString("0.0", Loc.Culture) + " TB" : (w * 1000).ToString("0", Loc.Culture) + " GB")
                : "";
            row.Hours = d.PowerOnHours is { } h ? Loc.F("DrHoursValue", h.ToString("N0", Loc.Culture)) : "";

            string N(long v) => v.ToString("N0", Loc.Culture);
            row.BadSectors = d.BadSectors is { } bad ? N(bad) : "";
            row.BadSectorsWarn = d.BadSectors is > 0;
            row.BadSectorsTip = d.BadSectors == null ? "" : Loc.F("DrBadTip",
                N(d.ReallocatedSectors ?? 0), N(d.PendingSectors ?? 0), N(d.UncorrectableSectors ?? 0));
            row.MediaErrors = d.IsNvme && d.MediaErrors is { } me ? N(me) : "";
            row.MediaErrorsWarn = d.MediaErrors is > 0;
            row.Spare = d.IsNvme && d.AvailableSpare is { } sp && sp <= 100 ? $"{sp} %" : "";
            row.Unsafe = d.IsNvme && d.UnsafeShutdowns is { } us ? N(us) : "";
            row.Crc = d.CrcErrors is > 0 ? N(d.CrcErrors.Value) : "";
        }
    }
}
