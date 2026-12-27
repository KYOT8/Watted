using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Liczba do wyboru z kilku podświetlanych pól. Values: "80,90,100" albo z nazwą z tłumaczeń: "40=PzRadiusFull".
    /// Wartość spoza listy (np. ze starszej wersji) dostaje własne pole na swoim miejscu, więc nic nie zmienia się samo.
    /// </summary>
    public sealed class Steps : WrapPanel
    {
        public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(string), typeof(Steps),
            new PropertyMetadata("", (d, _) => ((Steps)d).Build()));
        public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(Steps),
            new PropertyMetadata("", (d, _) => ((Steps)d).Build()));
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(Steps),
            new FrameworkPropertyMetadata(int.MinValue, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((Steps)d).Mark()));

        public string Values { get => (string)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
        /// <summary>Dopisek po liczbie, np. " %".</summary>
        public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
        public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

        private readonly string _group = "steps" + Guid.NewGuid().ToString("N");
        private bool _marking;

        private void Build()
        {
            Children.Clear();
            foreach (var (value, name) in NumberChoices.Parse(Values, Value))
            {
                var b = new RadioButton { GroupName = _group, Tag = value, MinWidth = 42 };
                b.SetResourceReference(StyleProperty, "Segment");
                if (name != null) b.SetBinding(ContentControl.ContentProperty, new Binding($"[{name}]") { Source = Loc.Instance, Mode = BindingMode.OneWay });
                else b.Content = value.ToString(CultureInfo.InvariantCulture) + Unit;
                b.Checked += (_, _) => { if (!_marking) SetCurrentValue(ValueProperty, value); };
                Children.Add(b);
            }
            Check();
        }

        private void Mark()
        {
            if (Children.OfType<RadioButton>().All(b => (int)b.Tag != Value)) Build();
            else Check();
        }

        private void Check()
        {
            _marking = true;
            try { foreach (var b in Children.OfType<RadioButton>()) b.IsChecked = (int)b.Tag == Value; }
            finally { _marking = false; }
        }
    }

    /// <summary>Opcja do włączenia jako podświetlany kafelek: nazwa, wyjaśnienie pod "i" i ptaszek z prawej.</summary>
    public sealed class PickBox : CheckBox
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(PickBox),
            new PropertyMetadata("", (d, e) => ((PickBox)d).Say((string)e.NewValue)));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(PickBox),
            new PropertyMetadata("", (d, e) => ((PickBox)d).Explain((string)e.NewValue)));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }

        private readonly TextBlock _text = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly Beside _row = new();
        private InfoTip? _tip;

        public PickBox()
        {
            SetResourceReference(StyleProperty, "Pick");
            _row.Children.Add(_text);
            Content = _row;
        }

        private void Say(string text)
        {
            _text.Text = text;
            AutomationProperties.SetName(this, text);
        }

        private void Explain(string text)
        {
            if (_tip == null) _row.Children.Add(_tip = new InfoTip());
            _tip.Text = text;
        }
    }

    /// <summary>Wiersz ustawienia: nazwa z lewej, wybór z prawej, a gdy razem się nie mieszczą - wybór pod nazwą.</summary>
    public sealed class SplitRow : Panel
    {
        private const double Gap = 16;
        private bool _under;

        protected override Size MeasureOverride(Size available)
        {
            if (InternalChildren.Count < 2) return new Size();
            UIElement name = InternalChildren[0], pick = InternalChildren[1];
            var free = new Size(double.PositiveInfinity, double.PositiveInfinity);
            name.Measure(free);
            pick.Measure(free);
            _under = name.DesiredSize.Width + Gap + pick.DesiredSize.Width > available.Width;
            if (_under)
            {
                name.Measure(new Size(available.Width, double.PositiveInfinity));
                pick.Measure(new Size(available.Width, double.PositiveInfinity));
                return new Size(Math.Max(name.DesiredSize.Width, pick.DesiredSize.Width), name.DesiredSize.Height + pick.DesiredSize.Height);
            }
            double w = name.DesiredSize.Width + Gap + pick.DesiredSize.Width;
            return new Size(double.IsInfinity(available.Width) ? w : available.Width, Math.Max(name.DesiredSize.Height, pick.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            if (InternalChildren.Count < 2) return final;
            UIElement name = InternalChildren[0], pick = InternalChildren[1];
            if (_under)
            {
                name.Arrange(new Rect(0, 0, final.Width, name.DesiredSize.Height));
                pick.Arrange(new Rect(0, name.DesiredSize.Height, final.Width, pick.DesiredSize.Height));
            }
            else
            {
                name.Arrange(new Rect(0, 0, name.DesiredSize.Width, final.Height));
                pick.Arrange(new Rect(final.Width - pick.DesiredSize.Width, 0, pick.DesiredSize.Width, final.Height));
            }
            return final;
        }
    }

    /// <summary>Tekst, a zaraz za nim jego "i". Za długi tekst zawija się, zamiast wypychać znaczek.</summary>
    public sealed class Beside : Panel
    {
        protected override Size MeasureOverride(Size available)
        {
            double after = 0, h = 0;
            for (int i = InternalChildren.Count - 1; i > 0; i--)
            {
                InternalChildren[i].Measure(available);
                after += InternalChildren[i].DesiredSize.Width;
                h = Math.Max(h, InternalChildren[i].DesiredSize.Height);
            }
            if (InternalChildren.Count == 0) return new Size();
            InternalChildren[0].Measure(new Size(Math.Max(0, available.Width - after), available.Height));
            var first = InternalChildren[0].DesiredSize;
            return new Size(first.Width + after, Math.Max(h, first.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            double x = 0;
            foreach (UIElement e in InternalChildren)
            {
                e.Arrange(new Rect(x, 0, e.DesiredSize.Width, final.Height));
                x += e.DesiredSize.Width;
            }
            return final;
        }
    }
}
