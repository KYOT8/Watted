using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Watted.Core
{
    /// <summary>
    /// Układ z edytora spisany jako zasady dla Watted.Start.dll: który element menu, która właściwość, jaka wartość.
    /// Zmieniane jest tylko to, co różni się od menu Windows; reszta i stany po najechaniu zostają z Windows.
    /// Nazwy elementów i wymiary pochodzą z menu Start wydań 26200 i 26300 (native/start, dziennik "tree").
    /// Starsze menu ma inne nazwy - tam działają same kolory i zaokrąglenia.
    /// </summary>
    public static partial class StartMenuRules
    {
        public const string Host = "StartMenuExperienceHost.exe";

        /// <summary>Numer biblioteki (native/start); menu z inną uruchamia się od nowa.</summary>
        public const int Library = 5;

        /// <summary>Liczniki w dzienniku: nowe menu Start i przypięte aplikacje.</summary>
        public const string NewMenu = "new", Pins = "pins";

        private const string Xaml = "Windows.UI.Xaml.";
        private const string Border = Xaml + "Controls.Border.";
        private const string Control = Xaml + "Controls.Control.";
        private const string Element = Xaml + "FrameworkElement.";
        private const string Grid = Xaml + "Controls.Grid.";
        private const string Brush = Xaml + "Media.SolidColorBrush";
        private const string Radius = Xaml + "CornerRadius";
        private const string Thickness = Xaml + "Thickness";
        private const string Visible = Xaml + "Visibility";

        /// <summary>Wysokość wiersza z wyszukiwarką i wiersza na dole.</summary>
        private const int Strip = 64;

        /// <param name="categories">Lista wszystkich aplikacji pokazuje kategorie (a nie siatkę albo zwykłą listę).</param>
        public static string Build(AppStyle style, StartDesign d, bool categories = true)
        {
            var lines = new List<string>();
            void Rule(string element, string property, string type, string value, bool keep = false) =>
                lines.Add(element + "\t" + property + "\t" + type + "\t" + value + (keep ? "\tkeep" : ""));
            void Number(string element, string property, int value, bool keep = false) => Rule(element, property, "Double", Text(value), keep);
            void Hide(string element) => Rule(element, Xaml + "UIElement.Visibility", Visible, "Collapsed", true);

            Look(Rule, Hide, style, d);
            Layout(Rule, Number, Hide, d, categories);
            Tiles(Rule, Number, Hide, style, d);

            var head = new[] { "#count\t" + NewMenu + "\tStartMenu.StartBlendedFlexFrame", "#count\t" + Pins + "\tStartMenu.PinnedListTile" };
            string body = string.Join("\n", head.Concat(lines)) + "\n";
            return "#host\t" + Host + "\n#id\t" + Id(body) + "\n" + body;
        }

        // ------------------------------------------------------------------ kolory i zaokrąglenia

        private delegate void Put(string element, string property, string type, string value, bool keep = false);

        private static void Look(Put rule, Action<string> hide, AppStyle style, StartDesign d)
        {
            bool colors = d.Back != StartDesign.WindowsBack, round = d.Radius != StartDesign.Windows.Radius;
            string panel = Text(d.Radius), inner = Text(Inner(d)), row = Text(Row(d));
            var c = Palette(style, d);

            void Round(string element, string radius) { if (round) rule(element, Border + "CornerRadius", Radius, radius); }
            void Box(string element, string back, string radius)
            {
                if (colors)
                {
                    rule(element, Border + "Background", Brush, back);
                    rule(element, Border + "BorderBrush", Brush, c.Edge);
                    rule(element, Border + "BorderThickness", Thickness, "1");
                }
                Round(element, radius);
            }
            void Theme(string element) { if (colors) rule(element, Element + "RequestedTheme", Xaml + "ElementTheme", c.Light ? "Light" : "Dark"); }

            // jasny albo ciemny tekst razem z tłem, niezależnie od trybu Windows
            Theme("StartMenu.StartBlendedFlexFrame > Grid#FrameRoot");
            Theme("StartDocked.StartSizingFrame");

            // całe okienko
            if (colors)
            {
                var (kind, fill) = PanelFill(c, d);
                rule("Border#AcrylicBorder", Border + "Background", kind, fill, true);
                rule("Border#AcrylicBorder", Border + "BorderBrush", Brush, c.Edge, true);
                rule("Border#AcrylicBorder", Border + "BorderThickness", Thickness, "1", true);
            }
            // jaśniejszy pas za listą aplikacji zakrywałby własne tło, a przy innej kolejności stałby w złym miejscu
            if (colors || !d.Order.Where(d.Shown).SequenceEqual(StartDesign.Windows.Order)) hide("Border#AcrylicOverlay");
            Round("Border#AcrylicBorder", panel);
            foreach (var shadow in new[] { "StartDropShadow", "RootGridDropShadow", "DropShadow", "dropshadow", "RightCompanionDropShadow" })
                Round("Border#" + shadow, panel);

            // wyszukiwanie, kategorie i foldery
            foreach (var search in new[] { "StartMenu.SearchBoxToggleButton", "StartDocked.SearchBoxToggleButton" })
                Box(search + " > Grid > Border#BorderElement", c.Tile, row);
            Box("StartMenu.CategoryControl > Grid > Border", c.Tile, inner);
            Box("StartMenu.ExpandedFolderList > Grid > Border", c.Solid, inner);
            Box("StartMenu.FolderModal > Grid > Border", c.Solid, inner);

            // podświetlenie aplikacji, listy i przycisków na dole
            Round("Border#BackgroundBorder", row);
            foreach (var item in new[] { "StartDocked.AllAppsZoomListViewItem", "StartDocked.NavigationPaneButton" })
                Round(item + " > Grid > Border", row);

            // menu pod prawym przyciskiem, zasilanie i konto
            foreach (var flyout in new[] { "MenuFlyoutPresenter", "FlyoutPresenter" })
            {
                Theme(flyout);
                if (colors)
                {
                    rule(flyout, Control + "Background", Brush, c.Solid);
                    rule(flyout, Control + "BorderBrush", Brush, c.Edge);
                }
                if (round) rule(flyout, Control + "CornerRadius", Radius, inner);
                Round(flyout + " > Border", inner);
            }
        }

        /// <summary>Tło okienka: jednolite albo przezroczyste z rozmytym pulpitem.</summary>
        private static (string Type, string Value) PanelFill(Colors c, StartDesign d)
        {
            if (d.Opacity >= 100) return (Brush, c.Back);
            // Backdrop, nie HostBackdrop: aktywne okno należy do wyszukiwarki, a wtedy HostBackdrop maluje sam FallbackColor
            string tint = (d.Opacity / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
            return (Xaml + "Media.AcrylicBrush", "TintColor=" + c.Back + "|TintOpacity=" + tint + "|?TintLuminosityOpacity=" + tint + "|BackgroundSource=Backdrop|FallbackColor=" + c.Back);
        }

        /// <summary>Zaokrąglenie elementów w okienku i podświetlenia pozycji, dobrane do rogów okienka.</summary>
        private static int Inner(StartDesign d) => Math.Max(0, d.Radius - 6);
        private static int Row(StartDesign d) => d.Radius / 2;

        /// <summary>Kolory okienka: tło, tło list rozwijanych, pola i ramki dobrane do jasności tła.</summary>
        public readonly record struct Colors(string Back, string Solid, string Tile, string Edge, bool Light);

        public static Colors Palette(AppStyle style, StartDesign d)
        {
            bool own = StartDesign.IsColor(d.Back), clear = d.Opacity < 100;
            string back = own ? d.Back : style.Popup;
            bool light = own ? Luminance(back) > 0.45 : style.Light;
            // przez przezroczyste tło mają prześwitywać także pola
            string tile = clear ? light ? "#8CFFFFFF" : "#1AFFFFFF" : own ? Color(Mix(back, light ? 0 : 255, 0.07)) : Color(style.Button);
            string edge = clear ? light ? "#1F000000" : "#29FFFFFF" : own ? Color(Mix(back, light ? 0 : 255, 0.16)) : Color(style.Border);
            return new Colors(Color(back), Color(back), tile, edge, light);
        }

        // ------------------------------------------------------------------ kolejność, rozmiar, miejsce

        private static void Layout(Put rule, Action<string, string, int, bool> number, Action<string> hide, StartDesign d, bool categories)
        {
            const string root = "StartMenu.StartBlendedFlexFrame > Grid#FrameRoot", main = "Grid#MainMenu > Grid#MainContent > ";
            var w = StartDesign.Windows;
            void Cell(string element, int row, int span)
            {
                rule(element, Grid + "Row", "Int32", Text(row), true);
                if (span != 1) rule(element, Grid + "RowSpan", "Int32", Text(span), true);
            }
            void Margin(string element, string value) => rule(element, Element + "Margin", Thickness, value, true);

            if (d.Height != 0)
            {
                // Windows rozciąga menu niewidocznym prostokątem aż do MaxHeight
                number(root, Element + "MaxHeight", d.Height + 2 * StartDesign.Gap, true);
                number("Rectangle#MaxHeightEnforcer", Element + "Height", d.Height + 2 * StartDesign.Gap, true);
            }
            if (d.Columns != w.Columns)
            {
                number("Grid#MainMenu", Element + "Width", d.Width, true);
                // Windows liczy wysokość listy i przycisk "więcej" dla ośmiu kolumn
                rule("StartMenu.PinnedList#StartMenuPinnedList", Element + "Height", "Double", "rows:" + Text(d.Columns) + ":84", true);
                hide("Grid#ShowMorePinnedGrid");
                if (categories)
                {
                    int n = d.Categories, side = Math.Max(0, (d.Width - 2 - (n * 183 - 27)) / 2);
                    rule(AllApps, Xaml + "Controls.ItemsWrapGrid.MaximumRowsOrColumns", "Int32", Text(n), true);
                    Margin(AllApps, Text(side) + ",0,0,11");
                }
            }
            if (d.Place != StartPlace.Windows)
            {
                string side = d.Place switch { StartPlace.Left => "Left", StartPlace.Right => "Right", _ => "Center" };
                rule(root, Element + "HorizontalAlignment", Xaml + "HorizontalAlignment", side, true);
                if (d.Place == StartPlace.Middle)
                {
                    rule(root, Element + "VerticalAlignment", Xaml + "VerticalAlignment", "Center", true);
                    Margin(root, "0");
                }
            }

            // wiersze nad i pod aplikacjami
            var shown = d.Order.Where(d.Shown).ToList();
            int first = shown.FindIndex(StartDesign.Scrolls);
            var above = shown.Take(first).ToList();
            var below = shown.Skip(first).Where(b => !StartDesign.Scrolls(b)).ToList();
            if (!above.SequenceEqual(new[] { StartBlock.Search }) || !below.SequenceEqual(new[] { StartBlock.Bar }))
            {
                Cell(main + "Frame#StartFrame", 0, 3);
                Margin(main + "Frame#StartFrame", "0," + Text(Strip * above.Count) + ",0," + Text(Strip * below.Count));
                foreach (var b in new[] { StartBlock.Search, StartBlock.Bar }.Where(d.Shown))
                {
                    bool search = b == StartBlock.Search, top = above.Contains(b);
                    string element = main + (search ? "Grid#" : "Grid#NavPanePlaceholder");
                    int size = search ? Strip : 40, side = (Strip - size) / 2;
                    int far = side + Strip * (top ? above.IndexOf(b) : below.Count - 1 - below.IndexOf(b));
                    Cell(element, 0, 3);
                    rule(element, Element + "VerticalAlignment", Xaml + "VerticalAlignment", top ? "Top" : "Bottom", true);
                    if (search) number(element, Element + "Height", Strip, true);
                    string left = search ? "32" : "52", right = search ? "28" : "52";
                    Margin(element, left + "," + Text(top ? far : 0) + "," + right + "," + Text(top ? 0 : far));
                }
            }

            // przypięte i polecane to wiersze nagłówka listy wszystkich aplikacji
            if (d.Order.ToList().IndexOf(StartBlock.Recommended) < d.Order.ToList().IndexOf(StartBlock.Pinned))
            {
                rule("Grid#TopLevelSuggestionsRoot", Grid + "Row", "Int32", "0", true);
                rule("Grid#PinnedListHeaderGrid", Grid + "Row", "Int32", "1", true);
                rule("Grid#ShowMorePinnedGrid", Grid + "Row", "Int32", "1", true);
                rule("StartMenu.PinnedList#StartMenuPinnedList", Grid + "Row", "Int32", "2", true);
            }

            foreach (var element in new (StartBlock Block, string Name)[]
            {
                (StartBlock.Search, main + "Grid#"),
                (StartBlock.Pinned, "Grid#PinnedListHeaderGrid"),
                (StartBlock.Pinned, "StartMenu.PinnedList#StartMenuPinnedList"),
                (StartBlock.Pinned, "Grid#ShowMorePinnedGrid"),
                (StartBlock.Recommended, "Grid#TopLevelSuggestionsRoot"),
                (StartBlock.All, "Grid#AllListHeading"),
                (StartBlock.All, AllApps),
                (StartBlock.Bar, main + "Grid#NavPanePlaceholder"),
            })
                if (d.Hidden(element.Block) && !(element.Name == "Grid#ShowMorePinnedGrid" && d.Columns != w.Columns)) hide(element.Name);
        }

        /// <summary>Panel z pozycjami wszystkich aplikacji (kategorie mają w środku własne, o innych rodzicach).</summary>
        private const string AllApps = "GridView#AllAppsGrid > Border > ScrollViewer > Border > Grid > ScrollContentPresenter > ItemsPresenter > ItemsWrapGrid";

        // ------------------------------------------------------------------ kafelki

        private static void Tiles(Put rule, Action<string, string, int, bool> number, Action<string> hide, AppStyle style, StartDesign d)
        {
            const string tile = "StartMenu.PinnedListTile > Grid#Root", list = "GridView#PinnedList >> GridViewItem > Border#ContentBorder";
            int gap = d.Plates ? 3 : 0;
            if (d.Plates)
            {
                // ramka bez koloru to odstęp między kafelkami; tło nie wchodzi pod ramkę
                var c = Palette(style, d);
                rule(list, Border + "BorderThickness", Thickness, Text(gap), true);
                rule(list, Border + "BorderBrush", Brush, "#00000000", true);
                rule(list, Border + "Background", Brush, d.Back == StartDesign.WindowsBack ? "#14808080" : c.Tile, true);
                rule(list, Border + "CornerRadius", Radius, Text(Math.Max(4, d.Radius - 6)), true);
                rule("GridView#PinnedList >> Border#BackgroundBorder", Border + "CornerRadius", Radius, Text(Math.Max(3, d.Radius - 8)));
                const string cell = "GridView#PinnedList >> ContentPresenter#ContentPresenter > Grid#";
                number(cell, Element + "Width", 96 - 2 * gap, false);
                number(cell, Element + "Height", 84 - 2 * gap, false);
            }
            if (d.Icon != 32)
                foreach (var part in new[] { tile + " > Grid#LogoContainer", tile + " > Grid#LogoContainer > Image#Logo" })
                {
                    number(part, Element + "Width", d.Icon, false);
                    number(part, Element + "Height", d.Icon, false);
                }
            if (!d.Names) hide(tile + " > Grid#DisplayNameAndDownloadIconContainer");
            if (d.Icon != 32 || !d.Names || d.Plates)
                rule(tile, Grid + "Padding", Thickness, "0," + Text(IconTop(d)) + ",0,0");
        }

        /// <summary>Odstęp nad ikoną w kafelku o wysokości 84 (z tłem 78): z nazwą ikona i tekst razem na środku, bez nazwy sama ikona.</summary>
        public static int IconTop(StartDesign d)
        {
            int height = d.Plates ? 78 : 84;
            return d.Names ? Math.Max(4, (height - d.Icon - 28) / 2) : (height - d.Icon) / 2;
        }

        // ------------------------------------------------------------------ pomocnicze

        /// <summary>Skrót zasad: po nim widać, czy w menu działa już ten sam styl.</summary>
        public static string IdOf(string rules)
        {
            foreach (var line in rules.Split('\n'))
                if (line.StartsWith("#id\t", StringComparison.Ordinal)) return line[4..].Trim();
            return "";
        }

        private static string Id(string body) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..16];

        private static string Text(int v) => v.ToString(CultureInfo.InvariantCulture);
        private static string Color(string hex) => hex.Length == 7 ? "#FF" + hex[1..].ToUpperInvariant() : hex.ToUpperInvariant();

        private static int Channel(string hex, int i) => int.Parse(hex.AsSpan(1 + 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        private static double Luminance(string hex) => (0.299 * Channel(hex, 0) + 0.587 * Channel(hex, 1) + 0.114 * Channel(hex, 2)) / 255;

        private static string Mix(string hex, int to, double part) =>
            "#" + string.Concat(Enumerable.Range(0, 3).Select(i => ((int)Math.Round(Channel(hex, i) + (to - Channel(hex, i)) * part)).ToString("X2", CultureInfo.InvariantCulture)));
    }
}
