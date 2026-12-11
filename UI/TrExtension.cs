using System;
using System.Windows.Data;
using System.Windows.Markup;
using Watted.Core;

namespace Watted.UI
{
    /// <summary>
    /// Tłumaczenie w XAML: Text="{ui:Tr Klucz}". Wiązanie do Loc.Instance[Klucz] odświeża się
    /// automatycznie po zmianie języka.
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public sealed class TrExtension : MarkupExtension
    {
        public TrExtension() { }
        public TrExtension(string key) { Key = key; }

        [ConstructorArgument("key")]
        public string Key { get; set; } = "";

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            var binding = new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
            return binding.ProvideValue(serviceProvider);
        }
    }
}
