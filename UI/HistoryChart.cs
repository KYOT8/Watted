using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Wykres historii: tryb dnia (linie, oś 0-24 h) albo tryb dni (słupki zużycia energii).
    /// </summary>
    public sealed class HistoryChart : FrameworkElement
    {
        public sealed class Line
        {
            public string Name = "";
            public Color Color;
            public bool Dashed;
            /// <summary>1440 wartości - po jednej na minutę doby.</summary>
            public double?[] Minutes = new double?[1440];
        }

        public sealed class Bar
        {
            public string Label = "";
            public double Value;
        }

        private List<Line> _lines = new();
        private List<Bar> _bars = new();
        private bool _barMode;
        private bool _trendMode;
        private double _trendMin;
        private string _barUnit = "kWh";

        public void ShowDay(List<Line> lines)
        {
            _lines = lines;
            _barMode = false;
            _trendMode = false;
            InvalidateVisual();
        }

        public void ShowBars(List<Bar> bars, string unit)
        {
            _bars = bars;
            _barUnit = unit;
            _barMode = true;
            _trendMode = false;
            InvalidateVisual();
        }

        /// <summary>Linia z wartościami kolejnych dni (np. kondycja baterii w %), oś Y zaczyna się od min.</summary>
        public void ShowTrend(List<Bar> points, string unit)
        {
            _bars = points;
            _barUnit = unit;
            _barMode = false;
            _trendMode = true;
            double min = points.Count > 0 ? points.Min(p => p.Value) : 0;
            _trendMin = Math.Max(0, Math.Floor((min - 5) / 5) * 5);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 80 || h < 60) return;
            double ppd = 1.0;
            try { ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }

            var gridBrush = (TryFindResource("ChartGridBrush") as Brush) ?? Brushes.Gray;
            var labelBrush = (TryFindResource("ChartLabelBrush") as Brush) ?? Brushes.Gray;
            var accent = (TryFindResource("AccentBrush") as Brush) ?? Brushes.Orange;
            var gridPen = new Pen(gridBrush, 1);
            gridPen.Freeze();

            const double left = 60, right = 8, top = 8, bottom = 26;
            var plot = new Rect(left, top, Math.Max(10, w - left - right), Math.Max(10, h - top - bottom));
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

            if (_trendMode)
            {
                RenderTrend(dc, plot, ppd, gridPen, labelBrush, accent);
                return;
            }

            double max = 0;
            if (_barMode) foreach (var b in _bars) max = Math.Max(max, b.Value);
            else foreach (var l in _lines) foreach (var v in l.Minutes) if (v is { } x && x > max) max = x;

            string unit = _barMode ? _barUnit : "W";
            double yMax = NiceCeiling(Math.Max(max * 1.1, _barMode ? 0.1 : 10));
            const int lines = 4;
            for (int i = 0; i <= lines; i++)
            {
                double y = Math.Round(plot.Bottom - plot.Height * i / lines) + 0.5;
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text((yMax * i / lines).ToString(_barMode ? "0.##" : "0.#", Loc.Culture) + " " + unit, ppd, labelBrush);
                dc.DrawText(label, new Point(plot.Left - 8 - label.Width, y - label.Height / 2));
            }

            if (_barMode) RenderBars(dc, plot, yMax, ppd, labelBrush, accent);
            else RenderDay(dc, plot, yMax, ppd, labelBrush);
        }

        private void RenderDay(DrawingContext dc, Rect plot, double yMax, double ppd, Brush labelBrush)
        {
            for (int hour = 0; hour <= 24; hour += 3)
            {
                double x = plot.Left + plot.Width * hour / 24.0;
                var label = Text($"{hour}:00", ppd, labelBrush);
                double lx = hour == 0 ? x : hour == 24 ? x - label.Width : x - label.Width / 2;
                dc.DrawText(label, new Point(lx, plot.Bottom + 6));
            }

            dc.PushClip(new RectangleGeometry(new Rect(plot.Left, plot.Top - 2, plot.Width, plot.Height + 4)));
            foreach (var l in _lines)
            {
                var brush = new SolidColorBrush(l.Color); brush.Freeze();
                var pen = new Pen(brush, l.Dashed ? 1.3 : 1.6) { LineJoin = PenLineJoin.Round };
                if (l.Dashed) pen.DashStyle = new DashStyle(new double[] { 3, 3 }, 0);
                pen.Freeze();

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    bool inFig = false;
                    int lastIdx = -10;
                    for (int i = 0; i < 1440; i++)
                    {
                        var v = l.Minutes[i];
                        if (!v.HasValue) continue;
                        var p = new Point(plot.Left + plot.Width * i / 1439.0, plot.Bottom - plot.Height * Math.Min(v.Value, yMax) / yMax);
                        // przerwa w zapisie dłuższa niż 2 minuty = przerwa w linii
                        if (!inFig || i - lastIdx > 2) { ctx.BeginFigure(p, false, false); inFig = true; }
                        else ctx.LineTo(p, true, true);
                        lastIdx = i;
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }
            dc.Pop();
        }

        private void RenderTrend(DrawingContext dc, Rect plot, double ppd, Pen gridPen, Brush labelBrush, Brush accent)
        {
            double yMin = _trendMin;
            double yMax = Math.Max(yMin + 5, Math.Ceiling(((_bars.Count > 0 ? _bars.Max(p => p.Value) : 100) + 2) / 5) * 5);
            const int lines = 4;
            for (int i = 0; i <= lines; i++)
            {
                double v = yMin + (yMax - yMin) * i / lines;
                double y = Math.Round(plot.Bottom - plot.Height * i / lines) + 0.5;
                dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
                var label = Text(v.ToString("0.#", Loc.Culture) + " " + _barUnit, ppd, labelBrush);
                dc.DrawText(label, new Point(plot.Left - 8 - label.Width, y - label.Height / 2));
            }
            if (_bars.Count == 0) return;

            int n = _bars.Count;
            Point P(int i) => new(n == 1 ? plot.Left + plot.Width / 2 : plot.Left + plot.Width * i / (n - 1),
                                  plot.Bottom - plot.Height * (Math.Clamp(_bars[i].Value, yMin, yMax) - yMin) / (yMax - yMin));

            var pen = new Pen(accent, 2) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(P(0), false, false);
                for (int i = 1; i < n; i++) ctx.LineTo(P(i), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
            if (n <= 60)
                for (int i = 0; i < n; i++) dc.DrawEllipse(accent, null, P(i), 3, 3);

            int every = Math.Max(1, (int)Math.Ceiling(n / 8.0));
            for (int i = 0; i < n; i += every)
            {
                var label = Text(_bars[i].Label, ppd, labelBrush);
                var p = P(i);
                double lx = Math.Clamp(p.X - label.Width / 2, plot.Left, plot.Right - label.Width);
                dc.DrawText(label, new Point(lx, plot.Bottom + 6));
            }
        }

        private void RenderBars(DrawingContext dc, Rect plot, double yMax, double ppd, Brush labelBrush, Brush accent)
        {
            int n = Math.Max(1, _bars.Count);
            double slot = plot.Width / n;
            double bw = Math.Max(2, slot * 0.62);
            int labelEvery = n > 16 ? (int)Math.Ceiling(n / 10.0) : 1;
            for (int i = 0; i < _bars.Count; i++)
            {
                var b = _bars[i];
                double x = plot.Left + slot * i + (slot - bw) / 2;
                double bh = plot.Height * Math.Min(b.Value, yMax) / yMax;
                if (bh > 0.5)
                    dc.DrawRoundedRectangle(accent, null, new Rect(x, plot.Bottom - bh, bw, bh), Math.Min(4, bw / 3), Math.Min(4, bw / 3));
                if (i % labelEvery == 0)
                {
                    var label = Text(b.Label, ppd, labelBrush);
                    dc.DrawText(label, new Point(x + bw / 2 - label.Width / 2, plot.Bottom + 6));
                }
            }
        }

        private static FormattedText Text(string s, double ppd, Brush brush) =>
            new(s, Loc.Culture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 11, brush, ppd);

        private static double NiceCeiling(double v)
        {
            double exp = Math.Pow(10, Math.Floor(Math.Log10(v)));
            double f = v / exp;
            double nice = f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10;
            return nice * exp;
        }
    }
}
