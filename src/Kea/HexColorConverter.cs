using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace Kea;

public sealed class HexColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hex = value as string;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return new SolidColorBrush(Color.FromRgb(0x4C, 0x8B, 0xF5));
        }

        try
        {
            var converted = ColorConverter.ConvertFromString(hex);
            if (converted is Color color)
            {
                return new SolidColorBrush(color);
            }
        }
        catch (FormatException)
        {
        }

        return new SolidColorBrush(Color.FromRgb(0x4C, 0x8B, 0xF5));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
