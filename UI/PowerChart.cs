using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    public sealed class ChartSeries : INotifyPropertyChanged
    {
        public ChartSeries(string key, string name, Color color, bool dashed, int capacity)
        {
            Key = key;
            Name = name;
            Dashed = dashed;
            Values = new double?[capacity];
            SetColor(color);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Key { get; }
        private string _name = "";
        public string Name
        {
            get => _name;
            set
            {
                if (_name == value) return;
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
        public bool Dashed { get; }
        public Color Color { get; private set; }
        public SolidColorBrush Brush { get; private set; } = null!;
        public Pen Pen { get; private set; } = null!;
        public double?[] Values { get; private set; }

        public void SetColor(Color color)
        {
            Color = color;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, Dashed ? 1.5 : 2.0)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            if (Dashed) pen.DashStyle = new DashStyle(new double[] { 3, 3 }, 0);
            pen.Freeze();
            Brush = brush;
            Pen = pen;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Brush)));
        }

        /// <summary>Zmienia długość historii, zachowując najnowsze próbki.</summary>
        public void Resize(int capacity)
        {
            if (capacity == Values.Length) return;
            var n = new double?[capacity];
            int copy = Math.Min(capacity, Values.Length);
            Array.Copy(Values, Values.Length - copy, n, capacity - copy, copy);
            Values = n;
        }
    }

    /// <summary>
    /// Lekki wykres liniowy rysowany bezpośrednio (bez zewnętrznych bibliotek).
    /// Liczba próbek = zakres / odświeżanie. Brak danych = przerwa w linii.
    /// </summary>
    public sealed class PowerChart : FrameworkElement
    {
        public ObservableCollection<ChartSeries> Series { get; } = new();

        /// <summary>Liczba próbek w historii.</summary>
        public int Capacity { get; private set; } = 300;

        /// <summary>Zakres osi czasu w minutach (do podpisów).</summary>
        public int WindowMinutes { get; private set; } = 5;

        private static readonly Typeface LabelFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static CultureInfo Pl => Loc.Culture;

        /// <summary>Ustawia zakres (minuty) i odświeżanie (sekundy); istniejąca historia jest zachowana.</summary>
        public void Configure(int minutes, int refreshSeconds)
        {
            WindowMinutes = minutes;
            Capacity = Math.Max(10, minutes * 60 / Math.Max(1, refreshSeconds));
            foreach (var s in Series) s.Resize(Capacity);
            InvalidateVisual();
        }

        public ChartSeries GetOrAdd(string key, string name, Color color, bool dashed = false)
        {
            var s = Series.FirstOrDefault(x => x.Key == key);
            if (s != null)
            {
                s.Name = name;
                return s;
            }
            s = new ChartSeries(key, name, color, dashed, Capacity);
            // "Łącznie" zawsze na końcu legendy
            var totalIdx = Series.ToList().FindIndex(x => x.Key == "total");
            if (totalIdx >= 0 && key != "total") Series.Insert(totalIdx, s);
            else Series.Add(s);
            return s;
        }

        public void SetSeriesColor(string key, Color color)
        {
            Series.FirstOrDefault(x => x.Key == key)?.SetColor(color);
            InvalidateVisual();
        }

        /// <summary>
        /// Przesuwa wszystkie serie i dopisuje nowe wartości. Rzadszy odczyt (okno schowane) zajmuje tyle próbek,
        /// ile trwał; po uśpieniu komputera zostaje przerwa.
        /// </summary>
        public void Push(IReadOnlyDictionary<string, double?> values, bool redraw = true, int steps = 1, bool gap = false)
        {
            foreach (var s in Series)
            {
                var arr = s.Values;
                int n = Math.Clamp(steps, 1, arr.Length);
                double? now = values.TryGetValue(s.Key, out var v) ? v : null;
                Array.Copy(arr, n, arr, 0, arr.Length - n);
                Array.Fill(arr, gap ? null : now, arr.Length - n, n);
                arr[^1] = now;
            }

            // Usuń serie bez żadnej wartości w całym zakresie (np. "reszta" po podłączeniu ładowarki)
            for (int i = Series.Count - 1; i >= 0; i--)
            {
                if (Array.TrueForAll(Series[i].Values, v => v == null)) Series.RemoveAt(i);
            }

            if (redraw) InvalidateVisual(); // okno ukryte = nie rysujemy
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 60) return;

            double ppd = 1.0;
            try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }

            var gridBrush = (TryFindResource("ChartGridBrush") as Brush) ?? Brushes.Gray;
            var labelBrush = (TryFindResource("ChartLabelBrush") as Brush) ?? Brushes.Gray;
            var gridPen = new Pen(gridBrush, 1);
            gridPen.Freeze();

            const double left = 56, right = 8, top = 8, bottom = 26;
            var plot = new Rect(left, top, Math.Max(10, w - left - right), Math.Max(10, h - top - bottom));

            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            double max = 0;
            foreach (var s in Series)
                foreach (var v in s.Values)
                    if (v.HasValue && v.Value > max) max = v.Value;

            double yMax = NiceCeiling(Math.Max(max * 1.1, 10));
            const int lines = 4;

            for (int i = 0; i <= lines; i++)
            {
                double y = Math.Round(plot.Bottom - plot.Height * i / lines) + 0.5;
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text((yMax * i / lines).ToString("0.#", Pl) + " W", ppd, labelBrush);
                dc.DrawText(label, new Point(plot.Left - 8 - label.Width, y - label.Height / 2));
            }

            // podpisy osi czasu: 1 min → co 15 s, 5 min → co minutę, 15 min → co 3 minuty
            int steps = 4;
            double stepMin = WindowMinutes / (double)steps;
            if (WindowMinutes == 5) { steps = 5; stepMin = 1; }
            double free = plot.Right;   // od prawej do lewej: podpis, który wszedłby na sąsiada, znika
            for (int k = 0; k <= steps; k++)
            {
                double ago = k * stepMin;
                double x = plot.Left + plot.Width * (1 - ago / WindowMinutes);
                string txt = k == 0 ? Loc.T("ChartNow")
                           : ago < 1 ? $"−{ago * 60:0} s"
                           : $"−{ago:0.#} min";
                var label = Text(txt, ppd, labelBrush);
                double lx = k == 0 ? x - label.Width : (k == steps ? x : x - label.Width / 2);
                if (k > 0 && lx + label.Width > free - 10) continue;
                free = lx;
                dc.DrawText(label, new Point(lx, plot.Bottom + 6));
            }

            dc.PushClip(new RectangleGeometry(new Rect(plot.Left, plot.Top - 2, plot.Width, plot.Height + 4)));
            foreach (var s in Series)
            {
                var vals = s.Values;
                int n = vals.Length;
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    bool inFigure = false;
                    for (int i = 0; i < n; i++)
                    {
                        var v = vals[i];
                        if (!v.HasValue) { inFigure = false; continue; }
                        var p = new Point(plot.Left + plot.Width * i / (n - 1),
                                          plot.Bottom - plot.Height * Math.Min(v.Value, yMax) / yMax);
                        if (!inFigure)
                        {
                            ctx.BeginFigure(p, false, false);
                            inFigure = true;
                        }
                        else
                        {
                            ctx.LineTo(p, true, true);
                        }
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, s.Pen, geo);
            }
            dc.Pop();
        }

        private static FormattedText Text(string s, double ppd, Brush brush) =>
            new(s, Pl, FlowDirection.LeftToRight, LabelFace, 11, brush, ppd);

        private static double NiceCeiling(double v)
        {
            double exp = Math.Pow(10, Math.Floor(Math.Log10(v)));
            double f = v / exp;
            double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
            return nice * exp;
        }
    }
}
