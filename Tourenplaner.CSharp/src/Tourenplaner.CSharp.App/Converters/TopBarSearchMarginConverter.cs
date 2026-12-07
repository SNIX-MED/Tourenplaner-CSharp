using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Tourenplaner.CSharp.App.Converters;

public sealed class TopBarSearchMarginConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        const double searchWidth = 300;
        const double targetOffset = 454;
        const double rightGap = 12;
        var reservedWidth = double.TryParse(parameter as string, CultureInfo.InvariantCulture, out var reserved)
            ? reserved
            : 0;
        var offset = value is double availableWidth
            ? Math.Clamp(availableWidth - searchWidth - reservedWidth - rightGap, 0, targetOffset)
            : 0;
        return new Thickness(offset, 0, rightGap, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
