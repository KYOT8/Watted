using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Watted.UI
{
    /// <summary>
    /// Wspólny układ stron z działami (Wygląd, Testy, Narzędzia, Ustawienia): lista działów z lewej
    /// (<see cref="SideNav"/> w Header), treść z prawej. W wąskim oknie lista zwija się do samych ikon.
    /// Szablon: App.xaml.
    /// </summary>
    public sealed class SidePage : HeaderedContentControl
    {
        /// <summary>Poniżej tej szerokości strony lista pokazuje same ikony.</summary>
        public const double CompactBelow = 800;

        /// <summary>Dziedziczone w dół drzewa: lista w wersji z samymi ikonami.</summary>
        public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
            "Compact", typeof(bool), typeof(SidePage), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
        public static bool GetCompact(DependencyObject d) => (bool)d.GetValue(CompactProperty);
        public static void SetCompact(DependencyObject d, bool v) => d.SetValue(CompactProperty, v);

        /// <summary>Dziedziczone w dół drzewa: niższe pozycje, żeby w tym oknie zmieściła się cała lista działów.</summary>
        public static readonly DependencyProperty DenseProperty = DependencyProperty.RegisterAttached(
            "Dense", typeof(bool), typeof(SidePage), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
        public static bool GetDense(DependencyObject d) => (bool)d.GetValue(DenseProperty);
        public static void SetDense(DependencyObject d, bool v) => d.SetValue(DenseProperty, v);

        /// <summary>Największa szerokość treści; szersze okno zostawia wolne miejsce z prawej.</summary>
        public static readonly DependencyProperty BodyMaxProperty = DependencyProperty.Register(
            nameof(BodyMax), typeof(double), typeof(SidePage), new FrameworkPropertyMetadata(double.PositiveInfinity));
        public double BodyMax { get => (double)GetValue(BodyMaxProperty); set => SetValue(BodyMaxProperty, value); }

        private ScrollViewer? _scroll;

        public SidePage()
        {
            Focusable = false;
            IsTabStop = false;
            SizeChanged += (_, _) => Fold();
            // inny dział zawsze zaczyna się od góry
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) =>
            {
                if (e.OriginalSource is not SideItem it) return;
                _room = Math.Max(CompactBelow, it.Room);
                Fold();
                _scroll?.ScrollToTop();
            }));
        }

        private double _room = CompactBelow;

        private void Fold()
        {
            if (ActualWidth <= 0) return;
            bool c = ActualWidth < _room;
            if (GetCompact(this) != c) SetCompact(this, c);
            bool dense = Header is SideNav nav && nav.FullHeight(c) + Gap() > ActualHeight;
            if (GetDense(this) != dense) SetDense(this, dense);
        }

        private double Gap() => TryFindResource("SideNavMargin") is Thickness t ? t.Top + t.Bottom : 0;

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _scroll = GetTemplateChild("PART_Scroll") as ScrollViewer;
        }
    }

    /// <summary>Lista działów z jednym znacznikiem, który przesuwa się do wybranej pozycji.</summary>
    public sealed class SideNav : StackPanel
    {
        private static readonly DependencyProperty PillProperty = DependencyProperty.Register(
            "Pill", typeof(Rect), typeof(SideNav), new FrameworkPropertyMetadata(new Rect(), FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty PillBrushProperty = DependencyProperty.Register(
            nameof(PillBrush), typeof(Brush), typeof(SideNav), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(nameof(Current), typeof(string), typeof(SideNav),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SideNav)d).Sync()));

        public Brush? PillBrush { get => (Brush?)GetValue(PillBrushProperty); set => SetValue(PillBrushProperty, value); }
        /// <summary>Klucz wybranego działu.</summary>
        public string Current { get => (string)GetValue(CurrentProperty); set => SetValue(CurrentProperty, value); }

        private SideItem? _last;
        private Rect _target;
        private bool _syncing;

        public SideNav()
        {
            SetResourceReference(PillBrushProperty, "NavSelectedBrush");
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, e) =>
            {
                if (e.OriginalSource is not SideItem it) return;
                if (!_syncing) SetCurrentValue(CurrentProperty, it.Key);
                InvalidateArrange();
            }));
            Loaded += (_, _) => Sync();
        }

        /// <summary>Wysokość listy przy zwykłych odstępach (szablony w App.xaml): pozycja 42, podpis grupy 41, a sama kreska 21.</summary>
        internal double FullHeight(bool compact)
        {
            double h = 0;
            foreach (UIElement c in InternalChildren)
                if (c.Visibility == Visibility.Visible) h += c is SideItem ? 42 : c is SideGroup { Tag: "first" } ? compact ? 0 : 27 : compact ? 21 : 41;
            return h;
        }

        private void Sync()
        {
            _syncing = true;
            try
            {
                foreach (UIElement c in InternalChildren)
                    if (c is SideItem it) it.SetCurrentValue(ToggleButton.IsCheckedProperty, string.Equals(it.Key, Current, StringComparison.Ordinal));
            }
            finally { _syncing = false; }
            InvalidateArrange();
        }

        protected override Size ArrangeOverride(Size arrangeSize)
        {
            var size = base.ArrangeOverride(arrangeSize);
            SideItem? sel = null;
            foreach (UIElement c in InternalChildren)
                if (c is SideItem { IsChecked: true, Visibility: Visibility.Visible } t) { sel = t; break; }
            if (sel == null)
            {
                _last = null;
                Place(new Rect(), animate: false);
                return size;
            }
            var slot = LayoutInformation.GetLayoutSlot(sel);
            var m = sel.Margin;
            var r = new Rect(slot.X + m.Left, slot.Y + m.Top, Math.Max(0, slot.Width - m.Left - m.Right), Math.Max(0, slot.Height - m.Top - m.Bottom));
            bool moved = !ReferenceEquals(sel, _last);
            if (moved || r != _target)
            {
                bool animate = _last != null && _target.Width > 0 && (moved || HasAnimatedProperties);
                _last = sel;
                Place(r, animate);
            }
            return size;
        }

        private void Place(Rect r, bool animate)
        {
            if (r == _target && !HasAnimatedProperties) return;
            _target = r;
            if (!animate || !Anim.Enabled || !IsVisible)
            {
                BeginAnimation(PillProperty, null);
                SetValue(PillProperty, r);
                return;
            }
            var a = new RectAnimation(r, TimeSpan.FromMilliseconds(280)) { EasingFunction = Motion.Out };
            a.Completed += (_, _) =>
            {
                if (_target != r) return;
                BeginAnimation(PillProperty, null);
                SetValue(PillProperty, r);
            };
            BeginAnimation(PillProperty, a);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var r = (Rect)GetValue(PillProperty);
            if (PillBrush != null && r.Width > 0 && r.Height > 0) dc.DrawRoundedRectangle(PillBrush, null, r, 8, 8);
        }
    }

    /// <summary>Pozycja listy działów: ikona, nazwa i kropka, gdy w dziale coś trwa.</summary>
    public sealed class SideItem : RadioButton
    {
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(SideItem));
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SideItem), new PropertyMetadata(""));
        public static readonly DependencyProperty BusyProperty = DependencyProperty.Register(nameof(Busy), typeof(bool), typeof(SideItem), new PropertyMetadata(false));

        public string Key { get; set; } = "";
        /// <summary>Dział z dużym podglądem: w węższej stronie lista działów oddaje mu miejsce.</summary>
        public double Room { get; set; }
        public Geometry? Icon { get => (Geometry?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public bool Busy { get => (bool)GetValue(BusyProperty); set => SetValue(BusyProperty, value); }
    }

    /// <summary>Podpis grupy na liście działów; w wersji z ikonami zostaje sam odstęp.</summary>
    public sealed class SideGroup : Control
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(SideGroup), new PropertyMetadata(""));
        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public SideGroup() { Focusable = false; IsTabStop = false; }
    }

    /// <summary>
    /// Treść jednego działu: nagłówek i karta. Widoczna, gdy <see cref="Key"/> zgadza się z <see cref="Current"/>;
    /// ukryta nie buduje szablonu, więc zawartość powstaje dopiero przy pierwszym otwarciu.
    /// </summary>
    public sealed class Pane : ContentControl
    {
        private static DependencyProperty Reg(string name, Type type, object? def, PropertyChangedCallback? cb = null) =>
            DependencyProperty.Register(name, type, typeof(Pane), new FrameworkPropertyMetadata(def, cb));

        public static readonly DependencyProperty TitleProperty = Reg(nameof(Title), typeof(string), "");
        public static readonly DependencyProperty SubProperty = Reg(nameof(Sub), typeof(string), "");
        public static readonly DependencyProperty InfoProperty = Reg(nameof(Info), typeof(string), "");
        public static readonly DependencyProperty InfoMoreProperty = Reg(nameof(InfoMore), typeof(string), "");
        public static readonly DependencyProperty ActionsProperty = Reg(nameof(Actions), typeof(DataTemplate), null);
        public static readonly DependencyProperty HideCardProperty = Reg(nameof(HideCard), typeof(bool), false);
        public static readonly DependencyProperty BareProperty = Reg(nameof(Bare), typeof(bool), false);
        public static readonly DependencyProperty KeyProperty = Reg(nameof(Key), typeof(string), "", (d, _) => ((Pane)d).Sync());
        public static readonly DependencyProperty CurrentProperty = Reg(nameof(Current), typeof(string), "", (d, _) => ((Pane)d).Sync());

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public string Sub { get => (string)GetValue(SubProperty); set => SetValue(SubProperty, value); }
        /// <summary>Wyjaśnienie pod "i" przy tytule.</summary>
        public string Info { get => (string)GetValue(InfoProperty); set => SetValue(InfoProperty, value); }
        public string InfoMore { get => (string)GetValue(InfoMoreProperty); set => SetValue(InfoMoreProperty, value); }
        /// <summary>Przyciski z prawej strony nagłówka (dane jak w Content).</summary>
        public DataTemplate? Actions { get => (DataTemplate?)GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }
        /// <summary>Sam nagłówek (na razie nie ma czego pokazać).</summary>
        public bool HideCard { get => (bool)GetValue(HideCardProperty); set => SetValue(HideCardProperty, value); }
        /// <summary>Bez wspólnej karty - dział sam układa swoje karty.</summary>
        public bool Bare { get => (bool)GetValue(BareProperty); set => SetValue(BareProperty, value); }
        public string Key { get => (string)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
        public string Current { get => (string)GetValue(CurrentProperty); set => SetValue(CurrentProperty, value); }

        public Pane()
        {
            Focusable = false;
            IsTabStop = false;
            Visibility = Visibility.Collapsed;
        }

        private void Sync() =>
            Visibility = Key.Length > 0 && string.Equals(Key, Current, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Dział bez nagłówka: jego treść (ContentTemplate) powstaje dopiero przy pierwszym otwarciu.
    /// Strona z wieloma działami otwiera się przez to tak szybko, jakby miała jeden.
    /// </summary>
    public sealed class Section : ContentControl
    {
        public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(
            nameof(Key), typeof(string), typeof(Section), new FrameworkPropertyMetadata("", (d, _) => ((Section)d).Sync()));
        public static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(
            nameof(Current), typeof(string), typeof(Section), new FrameworkPropertyMetadata("", (d, _) => ((Section)d).Sync()));

        public string Key { get => (string)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
        public string Current { get => (string)GetValue(CurrentProperty); set => SetValue(CurrentProperty, value); }

        public Section()
        {
            Focusable = false;
            IsTabStop = false;
            Visibility = Visibility.Collapsed;
        }

        private void Sync() =>
            Visibility = Key.Length > 0 && string.Equals(Key, Current, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
    }
}
