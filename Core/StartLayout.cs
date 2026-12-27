using System;
using System.Collections.Generic;
using System.Linq;

namespace Watted.Core
{
    /// <summary>Prostokąt w jednostkach ekranu Windows.</summary>
    public readonly record struct StartBox(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;
    }

    /// <summary>
    /// Położenie menu Start i jego części na ekranie dla wybranego układu, w jednostkach Windows (przed skalowaniem ekranu).
    /// Wymiary takie jak w menu Windows 11 - podgląd w edytorze ma pokazywać to, co wyjdzie naprawdę.
    /// </summary>
    public sealed class StartLayout
    {
        public const double Taskbar = 48, Strip = 64, Heading = 55, Cell = 96, RowHeight = 84, Recommended = 128, CategoryRow = 204;
        private const double TopMargin = 36, PinnedPadding = 17, AllMin = 96;

        public StartBox Menu { get; private init; }
        /// <summary>Część przewijana (przypięte, polecane, wszystkie), względem menu.</summary>
        public StartBox Scroll { get; private init; }
        /// <summary>Wszystkie części względem menu; ukryte mają zerową wysokość w miejscu, w którym by stały.</summary>
        public IReadOnlyDictionary<StartBlock, StartBox> Blocks { get; private init; } = new Dictionary<StartBlock, StartBox>();

        public static int MaxColumns(double screenWidth) =>
            Math.Clamp((int)((screenWidth - 2 * StartDesign.Gap - StartDesign.WidthOf(0)) / Cell), StartDesign.MinColumns, StartDesign.MaxColumns);

        public static int MaxHeight(double screenHeight) =>
            Math.Max(StartDesign.MinHeight, (int)(screenHeight - Taskbar - TopMargin - 2 * StartDesign.Gap));

        /// <summary>Układ zmieszczony na tym ekranie (profil wyglądu mógł powstać na większym).</summary>
        public static StartDesign Fit(StartDesign d, double screenWidth, double screenHeight) => d with
        {
            Columns = Math.Min(d.Columns, Math.Max(MaxColumns(screenWidth), Math.Min(StartDesign.Windows.Columns, d.Columns))),
            Height = d.Height == 0 ? 0 : Math.Min(d.Height, MaxHeight(screenHeight)),
        };

        /// <param name="pins">Ile aplikacji jest przypiętych.</param>
        /// <param name="left">Ikony paska zadań stoją po lewej - wtedy Windows otwiera menu przy lewej krawędzi.</param>
        public static StartLayout Of(StartDesign d, double screenWidth, double screenHeight, int pins, bool left)
        {
            double w = d.Width, h = Math.Min(d.Height == 0 ? StartDesign.WindowsHeight : d.Height, MaxHeight(screenHeight));
            double bottom = screenHeight - Taskbar - StartDesign.Gap;
            var place = d.Place == StartPlace.Windows ? left ? StartPlace.Left : StartPlace.Center : d.Place;
            double x = place switch { StartPlace.Left => StartDesign.Gap, StartPlace.Right => screenWidth - StartDesign.Gap - w, _ => (screenWidth - w) / 2 };
            double y = place == StartPlace.Middle ? (screenHeight - Taskbar - h) / 2 : bottom - h;

            var shown = d.Order.Where(d.Shown).ToList();
            int first = shown.FindIndex(StartDesign.Scrolls);
            double top = Strip * first, end = h - Strip * (shown.Count - first - shown.Count(StartDesign.Scrolls));

            // długie listy przewijają się; w podglądzie każda część dostaje chociaż kawałek miejsca
            double pinned = Heading + PinnedPadding + RowHeight * Math.Max(1, Math.Ceiling(pins / (double)d.Columns));
            double left0 = end - top - (d.Shown(StartBlock.Recommended) ? Recommended : 0) - (d.Shown(StartBlock.All) ? AllMin : 0);
            if (d.Shown(StartBlock.All) || d.Shown(StartBlock.Recommended))
                pinned = Math.Min(pinned, Math.Max(Heading + PinnedPadding + RowHeight, Heading + PinnedPadding + RowHeight * Math.Floor((left0 - Heading - PinnedPadding) / RowHeight)));

            var blocks = new Dictionary<StartBlock, StartBox>();
            double at = 0;
            bool inScroll = false;
            foreach (var b in d.Order)
            {
                if (StartDesign.Scrolls(b)) inScroll = true;
                else if (inScroll) { at = Math.Max(at, end); inScroll = false; }
                double size = d.Hidden(b) ? 0 : b switch
                {
                    StartBlock.Pinned => pinned,
                    StartBlock.Recommended => Recommended,
                    StartBlock.All => Math.Max(0, end - at),
                    _ => Strip,
                };
                if (StartDesign.Scrolls(b)) size = Math.Max(0, Math.Min(size, end - at));
                blocks[b] = new StartBox(0, at, w, size);
                at += size;
            }
            return new StartLayout { Menu = new StartBox(x, y, w, h), Scroll = new StartBox(0, top, w, Math.Max(0, end - top)), Blocks = blocks };
        }
    }
}
