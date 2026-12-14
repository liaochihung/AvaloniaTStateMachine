using System.Collections.Concurrent;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using StateMachine.Core;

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

public sealed class DiagnosticSeverityToBrushConverter : IValueConverter
{
    private static readonly IBrush ErrorBrush = new ImmutableSolidColorBrush(Color.Parse("#EF4444"));
    private static readonly IBrush WarningBrush = new ImmutableSolidColorBrush(Color.Parse("#F59E0B"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is GraphDiagnosticSeverity.Warning ? WarningBrush : ErrorBrush;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        AvaloniaProperty.UnsetValue;
}

public sealed class DiagnosticSeverityToBadgeConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is GraphDiagnosticSeverity.Warning ? "WARN" : "ERR";

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        AvaloniaProperty.UnsetValue;
}

public sealed class StringToGeometryConverter : IValueConverter
{
    public static StringToGeometryConverter Instance { get; } = new();
    private static readonly ConcurrentDictionary<string, Geometry> Cache = new(StringComparer.Ordinal);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
            return null;

        return Cache.GetOrAdd(path, static p => Geometry.Parse(p));
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}