using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Watted.Core
{
    /// <summary>
    /// Okno wyszukiwania z paska zadań (SearchHost.exe) w tym samym wyglądzie co menu Start: tło, przezroczystość, zaokrąglenia
    /// i kolor tekstu. Ramka i pole do pisania to zwykłe okno, a lista wyników to strona w WebView2 - dostaje arkusz stylów.
    /// Układ okna i wyniki zostają z Windows.
    /// </summary>
    public static partial class StartMenuRules
    {
        public const string SearchHost = "SearchHost.exe";

        /// <summary>Liczniki w dzienniku: strona wyszukiwania i jej tło. Bez tła kolor dostaje siatka pod nim (<c>bare</c>).</summary>
        public const string SearchPage = "page", SearchPanel = "panel";

        private const string Results = "WebView2Standalone.Controls.WebView2";

        /// <param name="bare">W tym wydaniu Windows okno nie ma osobnego elementu z tłem.</param>
        /// <param name="tree">Do dziennika ma trafić pełny opis układu okna.</param>
        /// <returns>null - okno ma wyglądać jak w Windows.</returns>
        public static string? BuildSearch(AppStyle style, StartDesign d, bool bare = false, bool tree = false)
        {
            if (!d.StylesSearch) return null;
            const string page = "Cortana.UI.Views.TaskbarSearchPage", root = page + " > Grid#RootGrid";
            bool colors = d.Back != StartDesign.WindowsBack, round = d.Radius != StartDesign.Windows.Radius;
            string panel = Text(d.Radius), inner = Text(Inner(d)), row = Text(Row(d));
            var c = Palette(style, d);

            var lines = new List<string>();
            void Rule(string element, string property, string type, string value) => lines.Add(element + "\t" + property + "\t" + type + "\t" + value + "\tkeep");
            // okno zmienia te same właściwości, gdy pole przechodzi z góry na dół - stąd wszędzie "keep"
            void Paint(string element, string owner, string back, string edge, string radius, string? brush = null)
            {
                if (colors)
                {
                    Rule(element, owner == Grid ? Xaml + "Controls.Panel.Background" : owner + "Background", brush ?? Brush, back);
                    Rule(element, owner + "BorderBrush", Brush, edge);
                }
                if (round) Rule(element, owner + "CornerRadius", Radius, radius);
            }

            var (kind, fill) = PanelFill(c, d);
            if (colors) Rule(root, Element + "RequestedTheme", Xaml + "ElementTheme", c.Light ? "Light" : "Dark");
            foreach (var back in new[] { "Border#AppBorder", "Border#AccentAppBorder" }) Paint(back, Border, fill, c.Edge, panel, kind);
            if (bare) Paint(root + " > Grid#OuterBorderGrid", Grid, fill, c.Edge, panel, kind);
            // warstwa na tle: przezroczysta, a nie ukryta - trzyma zaokrąglone rogi
            foreach (var layer in new[] { "Border#LayerBorder", "Border#AccentLayerBorder" }) Paint(layer, Border, Clear, Clear, panel);
            if (round) Rule("Border#dropshadow", Border + "CornerRadius", Radius, panel);
            Paint("Border#TaskbarSearchBackground", Border, c.Tile, c.Edge, row);
            if (colors) Rule("Grid#WebViewGrid", Xaml + "Controls.Panel.Background", Brush, Clear);
            foreach (var flyout in new[] { "MenuFlyoutPresenter", "FlyoutPresenter" }) Paint(flyout, Control, c.Solid, c.Edge, inner);
            Rule(Results, "Watted.Page", "Page", Sheet(c, colors, round, inner, row));

            var head = new List<string> { "#count\t" + SearchPage + "\t" + page, "#count\t" + SearchPanel + "\tBorder#AppBorder", "#count\t" + SearchPanel + "\tBorder#AccentAppBorder" };
            if (tree) head.Add("#full\t1");
            string body = string.Join("\n", head.Concat(lines)) + "\n";
            return "#host\t" + SearchHost + "\n#id\t" + Id(body) + "\n" + body;
        }

        private const string Clear = "#00000000";

        /// <summary>Arkusz dla listy wyników. Klasa darkTheme albo lightTheme na stronie idzie za trybem aplikacji w Windows.</summary>
        private static string Sheet(Colors c, bool colors, bool round, string inner, string row)
        {
            const string cards = ".previewContainer,#root .topItemsGroup>.group>.suggsListContainer,#root .curatedSettingsGroup>.group>.suggsListContainer>.suggsList";
            string css = "";
            if (round)
                css += "#root .suggContainer,#root .suggestion:not(.groupHeader),#root .scope-tile>div{border-radius:" + row + "px!important}"
                     + "#root " + cards + ",#root .contextMenu,#menuContainer{border-radius:" + inner + "px!important}";
            if (!colors) return css;

            string other = c.Light ? "darkTheme" : "lightTheme", own = "#root:not(." + other + ")";
            css += "html:has(#root),html:has(#root) body,#rootContainer,#root,#root .scr{background:transparent!important}"
                 + own + " " + cards.Replace("#root", own) + "{background:" + Css(c.Tile) + "!important}"
                 + own + " .contextMenu{background:" + Css(c.Solid) + "!important}";
            // Windows w trybie jasnym, a tło ciemne (albo odwrotnie): strona odwraca jasność, obrazki i ikony wracają do swoich kolorów
            const string flip = "{filter:invert(1) hue-rotate(180deg)}";
            css += "#root." + other + " " + cards.Replace("#root", "#root." + other) + "{background:" + (c.Light ? "rgba(255,255,255,0.05)" : "rgba(0,0,0,0.08)") + "!important}"
                 + "#root." + other + flip + "#root." + other + " :is(img,video,canvas,[style*=background-image])" + flip;
            return css;
        }

        /// <summary>#AARRGGBB z XAML jako kolor CSS.</summary>
        private static string Css(string argb) => argb.StartsWith("#FF", System.StringComparison.Ordinal)
            ? "#" + argb[3..]
            : string.Create(CultureInfo.InvariantCulture, $"rgba({Channel(argb, 1)},{Channel(argb, 2)},{Channel(argb, 3)},{Channel(argb, 0) / 255.0:0.##})");
    }
}
