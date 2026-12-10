using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace StateMachine.Avalonia.Converters;

public sealed class EnumToBoolConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && parameter is string name && value.ToString() == name;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string name && Enum.IsDefined(targetType, name)
            ? Enum.Parse(targetType, name)
            : AvaloniaProperty.UnsetValue;
}

public sealed class NullableIntConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i ? i.ToString(culture) : string.Empty;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return null;
            if (int.TryParse(s, NumberStyles.Integer, culture, out var parsed))
                return parsed;
        }
        return AvaloniaProperty.UnsetValue;
    }
}