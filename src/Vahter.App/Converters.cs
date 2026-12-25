using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Vahter.App;

public sealed class IndentMarginConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new Thickness(value is double indent ? indent : 0, 0, 0, 0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Ширина меньше предела: true, а для видимости Collapsed.</summary>
public sealed class NarrowerThanConverter : IValueConverter
{
    public double Limit { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var isNarrow = value is double width && width < Limit;
        return targetType != typeof(Visibility) ? isNarrow : isNarrow ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class VisibleWhenConverter : IValueConverter
{
    public bool Expected { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool flag && flag == Expected ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
