using Avalonia.Collections;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class TransitionViewModel : ObservableObject
{
    public required PortViewModel SourcePort { get; init; }
    public required PortViewModel TargetPort { get; init; }

    /// <summary>Raw port string from the definition; null means the default "Next" port.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayPortName), nameof(ConnectionLabel))]
    private string? _portName;

    /// <summary>
    /// Manual routing points (canvas coordinates). Null/empty means automatic obstacle-aware routing.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<RoutePoint>? _waypoints;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeDashArray))]
    private LineStyle _lineStyle = LineStyle.Solid;

    [ObservableProperty]
    private ConnectionCurveStyle _curveStyle = ConnectionCurveStyle.Orthogonal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeBrush), nameof(EffectiveStrokeColor))]
    private string? _strokeColor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeThicknessPx))]
    private double? _customStrokeThickness;

    [ObservableProperty]
    private AnchorSide? _sourceAnchor;

    [ObservableProperty]
    private AnchorSide? _targetAnchor;

    public AvaloniaList<double>? StrokeDashArray => LineStyle switch
    {
        LineStyle.Dashed => DashedArray,
        LineStyle.Dotted => DottedArray,
        _ => null,
    };

    public string DisplayPortName => PortName ?? "Next";

    /// <summary>
    /// Returns the port display name only when it carries a meaningful branch/outcome name
    /// (not null and not the default "Next" flow).
    /// </summary>
    public string? ConnectionLabel =>
        !string.IsNullOrWhiteSpace(PortName) && !string.Equals(PortName, "Next", StringComparison.Ordinal)
            ? PortName
            : null;

    public SemanticTone SemanticTone { get; init; } = SemanticTone.Normal;

    public IBrush StrokeBrush => IsSelected
        ? SelectedStroke
        : TryCustomBrush(StrokeColor) ?? SemanticTone switch
        {
            SemanticTone.Positive => PositiveStroke,
            SemanticTone.Negative => NegativeStroke,
            _ => NormalStroke,
        };

    public Color EffectiveStrokeColor => ParseOrDefault(StrokeColor, SemanticTone switch
    {
        SemanticTone.Positive => "#2ECC71",
        SemanticTone.Negative => "#E74C3C",
        _ => "#9AA5B1",
    });

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeBrush), nameof(StrokeThicknessPx))]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeThicknessPx))]
    private bool _isRecentlyTaken;

    public double StrokeThicknessPx =>
        IsRecentlyTaken ? Math.Max(4, (CustomStrokeThickness ?? 2) + 1.5)
        : IsSelected ? Math.Max(3.5, (CustomStrokeThickness ?? 2) + 1.0)
        : CustomStrokeThickness ?? 2;

    private static readonly IBrush NormalStroke = Frozen("#9AA5B1");
    private static readonly IBrush PositiveStroke = Frozen("#2ECC71");
    private static readonly IBrush NegativeStroke = Frozen("#E74C3C");
    private static readonly IBrush SelectedStroke = Frozen("#38BDF8");
    private static readonly AvaloniaList<double> DashedArray = [6, 4];
    private static readonly AvaloniaList<double> DottedArray = [2, 3];

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    private static IBrush? TryCustomBrush(string? hex) =>
        !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c)
            ? new ImmutableSolidColorBrush(c)
            : null;

    private static Color ParseOrDefault(string? hex, string fallback) =>
        !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c)
            ? c
            : Color.Parse(fallback);
}