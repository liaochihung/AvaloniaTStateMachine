using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class TransitionViewModel : ObservableObject
{
    public required PortViewModel SourcePort { get; init; }
    public required PortViewModel TargetPort { get; init; }

    /// <summary>Raw port string from the definition; null means the default "Next" port.</summary>
    public string? PortName { get; init; }

    public string DisplayPortName => PortName ?? "Next";

    /// <summary>
    /// Returns the port display name only when it carries a meaningful branch/outcome name
    /// (not null and not the default "Next" flow).
    /// </summary>
    public string? ConnectionLabel =>
        PortName is not null && !string.Equals(PortName, "Next", StringComparison.Ordinal)
            ? PortName
            : null;

    public SemanticTone SemanticTone { get; init; } = SemanticTone.Normal;

    public IBrush StrokeBrush => SemanticTone switch
    {
        SemanticTone.Positive => PositiveStroke,
        SemanticTone.Negative => NegativeStroke,
        _ => NormalStroke,
    };

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeThicknessPx))]
    private bool _isRecentlyTaken;

    public double StrokeThicknessPx => IsRecentlyTaken ? 4 : 2;

    private static readonly IBrush NormalStroke = Frozen("#9AA5B1");
    private static readonly IBrush PositiveStroke = Frozen("#2ECC71");
    private static readonly IBrush NegativeStroke = Frozen("#E74C3C");

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}