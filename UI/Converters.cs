using System;
using System.Globalization;
using System.Windows.Data;

namespace Watted.UI
{
    /// <summary>
    /// Wiąże grupę przycisków-opcji z jedną właściwością:
    /// IsChecked = (wartość == parametr), a zaznaczenie ustawia wartość na parametr.
    /// </summary>
    public sealed class EqualsConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not true || parameter == null) return Binding.DoNothing;
            var t = Nullable.GetUnderlyingType(targetType) ?? targetType;
            return t == typeof(string) ? parameter.ToString() : System.Convert.ChangeType(parameter.ToString(), t, CultureInfo.InvariantCulture);
        }
    }
}

namespace Watted.UI
{
    /// <summary>Visible, gdy wartość równa się parametrowi (np. aktywna zakładka).</summary>
    public sealed class EqualsToVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            string.Equals(value?.ToString(), parameter?.ToString(), System.StringComparison.OrdinalIgnoreCase)
                ? System.Windows.Visibility.Visible
                : System.Windows.Visibility.Collapsed;

        public object ConvertBack(object? value, System.Type targetType, object? parameter, System.Globalization.CultureInfo culture) =>
            System.Windows.Data.Binding.DoNothing;
    }
}
