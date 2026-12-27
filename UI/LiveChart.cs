using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Wykres na żywo dla testów: czas od startu testu na osi X, kilka serii z wypełnieniem,
    /// legenda z bieżącą wartością w prawym górnym rogu i opcjonalna linia limitu (np. temperatury).
    /// </summary>
    public sealed class LiveChart : FrameworkElement
    {
        public sealed class Series
        {
            public Series(string name, Color color)
            {
                Name = name;
                Color = color;
                var b = new SolidColorBrush(color);
                b.Freeze();
                Brush = b;
                Pen = new Pen(b, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                Pen.Freeze();
                var fill = new SolidColorBrush(Color.FromArgb(26, color.R, color.G, color.B));
                fill.Freeze();
                Fill = fill;
            }

            public string Name { get; set; }
            public Color Color { get; }
            public Brush Brush { get; }
            public Pen Pen { get; }
            public Brush Fill { get; }
            public List<double?> Values { get; } = new();
        }

        private readonly List<Series> _series = new();
        private readonly List<double> _times = new();

        /// <summary>Nowy wykres w miejscu starego (widok powstał na nowo): przejmuje dane i ustawienia.</summary>
        public void TakeFrom(LiveChart? old)
        {
            if (old == null || ReferenceEquals(old, this) || _times.Count > 0) return;
            _series.AddRange(old._series);
            _times.AddRange(old._times);
            foreach (var p in typeof(LiveChart).GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly))
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0) p.SetValue(this, p.GetValue(old));
            InvalidateVisual();
        }

        public LiveChart()
        {
            // w ukryciu nie rysujemy - po pokazaniu trzeba odświeżyć
            IsVisibleChanged += (_, e) => { if (e.NewValue is true) InvalidateVisual(); };
        }

        /// <summary>Jednostka na osi Y (np. "°C", "W").</summary>
        public string Unit { get; set; } = "";

        /// <summary>Format liczb (np. "0" albo "0.00").</summary>
        public string Format { get; set; } = "0";

        /// <summary>Dzielnik wartości przy podpisach (np. 1000: MHz → GHz).</summary>
        public double Scale { get; set; } = 1;

        /// <summary>Najmniejsza górna granica osi Y.</summary>
        public double MinTop { get; set; } = 10;

        /// <summary>Linia limitu (przerywana), np. temperatura zatrzymania testu.</summary>
        public double? Limit { get; set; }

        /// <summary>Ile ostatnich próbek pokazywać (przy 1 s: 15 minut).</summary>
        public int Capacity { get; set; } = 900;

        private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface FaceBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        public void Reset(params (string Name, Color Color)[] series)
        {
            _series.Clear();
            _times.Clear();
            foreach (var (n, c) in series) _series.Add(new Series(n, c));
            InvalidateVisual();
        }

        public void Rename(int index, string name)
        {
            if (index >= 0 && index < _series.Count) _series[index].Name = name;
        }

        /// <summary>Nowa próbka: czas od startu (s) i wartości w kolejności serii (null = brak odczytu).</summary>
        public void Push(double seconds, params double?[] values)
        {
            _times.Add(seconds);
            for (int i = 0; i < _series.Count; i++) _series[i].Values.Add(i < values.Length ? values[i] : null);
            if (_times.Count > Capacity)
            {
                int drop = _times.Count - Capacity;
                _times.RemoveRange(0, drop);
                foreach (var s in _series) s.Values.RemoveRange(0, drop);
            }
            if (IsVisible) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 60) return;
            double ppd = 1.0;
            try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var culture = Loc.Culture;

            var gridBrush = (TryFindResource("ChartGridBrush") as Brush) ?? Brushes.Gray;
            var labelBrush = (TryFindResource("ChartLabelBrush") as Brush) ?? Brushes.Gray;
            var textBrush = (TryFindResource("TextBrush") as Brush) ?? Brushes.White;
            var gridPen = new Pen(gridBrush, 1);
            gridPen.Freeze();

            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            // legenda: kropka, nazwa, bieżąca wartość
            double lx = w - 4;
            for (int i = _series.Count - 1; i >= 0; i--)
            {
                var s = _series[i];
                double? last = null;
                for (int k = s.Values.Count - 1; k >= 0 && k >= s.Values.Count - 5; k--)
                    if (s.Values[k].HasValue) { last = s.Values[k]; break; }
                var val = Text(last.HasValue ? (last.Value / Scale).ToString(Format, culture) + " " + Unit : "—", ppd, textBrush, 12, FaceBold);
                var name = Text(s.Name, ppd, labelBrush, 12, Face);
                lx -= val.Width;
                dc.DrawText(val, new Point(lx, 0));
                lx -= name.Width + 5;
                dc.DrawText(name, new Point(lx, 0));
                lx -= 12;
                dc.DrawEllipse(s.Brush, null, new Point(lx + 4, val.Height / 2), 4, 4);
                lx -= 16;
            }

            const double left = 50, right = 6, top = 26, bottom = 22;
            var plot = new Rect(left, top, Math.Max(10, w - left - right), Math.Max(10, h - top - bottom));

            double max = Limit ?? 0;
            foreach (var s in _series)
                foreach (var v in s.Values)
                    if (v.HasValue && v.Value > max) max = v.Value;
            double yMax = NiceCeiling(Math.Max(max * 1.08, MinTop));
            const int lines = 4;
            for (int i = 0; i <= lines; i++)
            {
                double y = Math.Round(plot.Bottom - plot.Height * i / lines) + 0.5;
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text((yMax * i / lines / Scale).ToString("0.#", culture) + " " + Unit, ppd, labelBrush, 11, Face);
                dc.DrawText(label, new Point(plot.Left - 6 - label.Width, y - label.Height / 2));
            }

            int n = _times.Count;
            if (n == 0) return;
            double t0 = _times[0], t1 = Math.Max(_times[^1], t0 + 60); // co najmniej minuta na osi
            double span = t1 - t0;

            // podpisy czasu: początek, środek, koniec zakresu
            for (int k = 0; k <= 2; k++)
            {
                double t = t0 + span * k / 2;
                var label = Text(Clock(t), ppd, labelBrush, 11, Face);
                double x = plot.Left + plot.Width * k / 2;
                double px = k == 0 ? x : k == 2 ? x - label.Width : x - label.Width / 2;
                dc.DrawText(label, new Point(px, plot.Bottom + 5));
            }

            double X(int i) => plot.Left + plot.Width * (_times[i] - t0) / span;
            double Y(double v) => plot.Bottom - plot.Height * Math.Min(v, yMax) / yMax;

            dc.PushClip(new RectangleGeometry(new Rect(plot.Left, plot.Top - 2, plot.Width + 2, plot.Height + 4)));
            if (Limit is { } lim && lim > 0)
            {
                var limPen = new Pen(TryFindResource("ErrTextBrush") as Brush ?? Brushes.IndianRed, 1) { DashStyle = new DashStyle(new double[] { 4, 4 }, 0) };
                limPen.Freeze();
                double y = Math.Round(Y(lim)) + 0.5;
                dc.DrawLine(limPen, new Point(plot.Left, y), new Point(plot.Right, y));
            }
            foreach (var s in _series)
            {
                // każdy ciągły fragment osobno (brak odczytu = przerwa)
                var line = new StreamGeometry();
                var area = new StreamGeometry();
                using (var lc = line.Open())
                using (var ac = area.Open())
                {
                    int start = -1;
                    for (int i = 0; i <= n; i++)
                    {
                        bool has = i < n && i < s.Values.Count && s.Values[i].HasValue;
                        if (has && start < 0) start = i;
                        if ((!has || i == n) && start >= 0)
                        {
                            int end = has ? i : i - 1;
                            var first = new Point(X(start), Y(s.Values[start]!.Value));
                            lc.BeginFigure(first, false, false);
                            ac.BeginFigure(new Point(first.X, plot.Bottom), true, true);
                            ac.LineTo(first, false, false);
                            for (int k = start + 1; k <= end; k++)
                            {
                                var p = new Point(X(k), Y(s.Values[k]!.Value));
                                lc.LineTo(p, true, true);
                                ac.LineTo(p, false, false);
                            }
                            ac.LineTo(new Point(X(end), plot.Bottom), false, false);
                            start = -1;
                        }
                    }
                }
                area.Freeze();
                line.Freeze();
                dc.DrawGeometry(s.Fill, null, area);
                dc.DrawGeometry(null, s.Pen, line);
            }
            dc.Pop();
        }

        private static string Clock(double seconds)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        private static FormattedText Text(string s, double ppd, Brush brush, double size, Typeface face) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, ppd);

        private static double NiceCeiling(double v)
        {
            double exp = Math.Pow(10, Math.Floor(Math.Log10(v)));
            double f = v / exp;
            double nice = f <= 1 ? 1 : f <= 1.5 ? 1.5 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 3 ? 3 : f <= 4 ? 4 : f <= 5 ? 5 : f <= 6 ? 6 : f <= 8 ? 8 : 10;
            return nice * exp;
        }
    }
}
