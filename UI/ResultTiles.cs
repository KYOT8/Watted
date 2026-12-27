using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Kafelek z wynikiem: ikona, tytuł, duża wartość, podpis i zmiana względem poprzedniego testu.
    /// State: "", "ok", "warn", "bad" (kolor wartości). DeltaState: "up" (lepiej), "down" (gorzej), "" (bez zmian).
    /// </summary>
    public sealed class TileVM : ObservableObject
    {
        public TileVM(string key, string icon)
        {
            Key = key;
            Icon = icon;
        }

        public string Key { get; }
        public string Icon { get; }
        private string _title = "", _value = "—", _sub = "", _state = "", _delta = "", _deltaState = "";
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Value { get => _value; set => Set(ref _value, value); }
        public string Sub { get => _sub; set => Set(ref _sub, value); }
        public string State { get => _state; set => Set(ref _state, value); }
        public string Delta { get => _delta; set { if (Set(ref _delta, value)) Raise(nameof(HasDelta)); } }
        public string DeltaState { get => _deltaState; set => Set(ref _deltaState, value); }
        public bool HasDelta => _delta.Length > 0;

        public void Clear()
        {
            Value = "—";
            Sub = "";
            State = "";
            Delta = "";
            DeltaState = "";
        }
    }

    /// <summary>Pozycja do wyboru (karta graficzna, dysk) jako duży kafelek.</summary>
    public sealed class ChoiceVM : ObservableObject
    {
        private readonly Action<ChoiceVM> _onSelect;

        public ChoiceVM(string id, string title, string sub, Action<ChoiceVM> onSelect)
        {
            Id = id;
            _title = title;
            _sub = sub;
            _onSelect = onSelect;
        }

        public string Id { get; }
        public int Index { get; init; }
        public object? Tag { get; init; }
        public string Icon { get; init; } = "IcoGpu";
        private string _title, _sub, _detail = "";
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Sub { get => _sub; set => Set(ref _sub, value); }
        public string Detail { get => _detail; set { if (Set(ref _detail, value)) Raise(nameof(HasDetail)); } }
        public bool HasDetail => _detail.Length > 0;

        private bool _selected;
        public bool IsSelected
        {
            get => _selected;
            set
            {
                if (!Set(ref _selected, value)) return;
                if (value) _onSelect(this);
            }
        }

        /// <summary>Zaznaczenie bez wywołania akcji wyboru (np. przy wczytaniu listy).</summary>
        public void Select(bool v) => Set(ref _selected, v, nameof(IsSelected));
    }

    /// <summary>Pasek porównania: nazwa, wartość i długość paska (0..1). IsYou = Twój sprzęt (wyróżniony).</summary>
    public sealed class BarVM
    {
        public string Label { get; init; } = "";
        public string ValueText { get; init; } = "";
        public double Fraction { get; init; }
        public bool IsYou { get; init; }
    }

    /// <summary>Wykres porównawczy "na tle innych".</summary>
    public sealed class CompareVM : ObservableObject
    {
        public ObservableCollection<BarVM> Bars { get; } = new();
        private string _title = "", _note = "";
        public string Title { get => _title; set => Set(ref _title, value); }
        public string Note { get => _note; set => Set(ref _note, value); }
        public bool HasBars => Bars.Count > 0;

        /// <summary>Ustawia paski posortowane rosnąco; długość względem największej wartości.</summary>
        public void Set(IEnumerable<(string Label, double Value, bool You)> items, Func<double, string> fmt)
        {
            var list = items.Where(i => i.Value > 0).OrderBy(i => i.Value).ToList();
            double max = list.Count > 0 ? list.Max(i => i.Value) : 1;
            Bars.Clear();
            foreach (var (label, value, you) in list)
                Bars.Add(new BarVM { Label = label, ValueText = fmt(value), Fraction = Math.Clamp(value / max, 0.015, 1), IsYou = you });
            Raise(nameof(HasBars));
        }

        public void Clear()
        {
            Bars.Clear();
            Raise(nameof(HasBars));
        }
    }

    /// <summary>Formatowanie wyników testów.</summary>
    public static class TFmt
    {
        private static System.Globalization.CultureInfo C => Loc.Culture;

        public static string Size(long bytes)
        {
            double gb = bytes / (double)(1L << 30);
            if (gb >= 1000) return (gb / 1024).ToString("0.#", C) + " TB";
            if (gb >= 1) return gb.ToString(gb >= 100 ? "0" : "0.#", C) + " GB";
            return (bytes >> 20).ToString(C) + " MB";
        }

        public static string Ghz(double? mhz) => mhz is { } m ? (m / 1000).ToString("0.00", C) + " GHz" : "—";
        public static string Temp(double? t) => t is { } v ? v.ToString("0", C) + " °C" : "—";
        public static string Watts(double? w) => w is { } v ? v.ToString(v < 100 ? "0.0" : "0", C) + " W" : "—";

        public static string Flops(double gflops) =>
            gflops <= 0 ? "—" : gflops >= 1000 ? (gflops / 1000).ToString("0.00", C) + " TFLOPS" : gflops.ToString(gflops >= 100 ? "0" : "0.0", C) + " GFLOPS";

        public static string Tflops(double tflops) => tflops <= 0 ? "—" : tflops.ToString(tflops >= 100 ? "0" : "0.0", C) + " TFLOPS";

        /// <summary>Szybkość w MB/s, od 1000 w GB/s.</summary>
        public static string Speed(double mbs) =>
            mbs <= 0 ? "—" : mbs >= 1000 ? (mbs / 1000).ToString(mbs >= 100_000 ? "0" : "0.0", C) + " GB/s" : mbs.ToString(mbs >= 100 ? "0" : mbs >= 10 ? "0.0" : "0.00", C) + " MB/s";

        public static string Gbs(double v) => v <= 0 ? "—" : v.ToString(v >= 100 ? "0" : "0.0", C) + " GB/s";

        /// <summary>Miliardy operacji na sekundę z MOPS.</summary>
        public static string Gops(double mops) => mops <= 0 ? "—" : (mops / 1000).ToString(mops >= 100_000 ? "0" : "0.0", C) + " " + Loc.T("TsUnitGops");

        public static string Ns(double v) => v <= 0 ? "—" : v.ToString("0.0", C) + " ns";

        public static string Percent(double v) => v.ToString("0", C) + " %";

        public static string Duration(TimeSpan t) =>
            t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

        /// <summary>"1 GB w 2,1 s" - czas przerobienia 1 GB danych przy danej szybkości.</summary>
        public static string PerGb(double mbs)
        {
            if (mbs <= 0) return "";
            double sec = 1000 / mbs;
            return Loc.F("TsPerGb", sec.ToString(sec >= 10 ? "0" : sec >= 1 ? "0.0" : "0.00", C));
        }

        /// <summary>Zmiana względem poprzedniego wyniku: "▲ 4 %" (lepiej) / "▼ 6 %" (gorzej); różnice poniżej 2 % pomijamy.</summary>
        public static (string Text, string State) Delta(double now, double? last, bool lowerIsBetter = false)
        {
            if (now <= 0 || last is not { } l || l <= 0) return ("", "");
            double change = (now / l - 1) * 100;
            if (Math.Abs(change) < 2) return (Loc.T("TsDeltaSame"), "");
            bool better = lowerIsBetter ? change < 0 : change > 0;
            return ((change > 0 ? "▲ " : "▼ ") + Math.Abs(change).ToString("0", C) + " %", better ? "up" : "down");
        }

    }
}
