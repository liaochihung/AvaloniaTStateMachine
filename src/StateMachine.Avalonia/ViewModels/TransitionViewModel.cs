using CommunityToolkit.Mvvm.ComponentModel;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class TransitionViewModel : ObservableObject
{
    public required PortViewModel SourcePort { get; init; }
    public required PortViewModel TargetPort { get; init; }

    /// <summary>Raw port string from the definition; null means the default "Next" port.</summary>
    public string? PortName { get; init; }

    public string DisplayPortName => PortName ?? "Next";

    public SemanticTone SemanticTone { get; init; } = SemanticTone.Normal;

    public string ConnectionStrokeHex => SemanticTone switch
    {
        SemanticTone.Positive => "#2ECC71",
        SemanticTone.Negative => "#E74C3C",
        _ => "#9AA5B1",
    };

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StrokeThicknessPx))]
    private bool _isRecentlyTaken;

    public double StrokeThicknessPx => IsRecentlyTaken ? 4 : 2;
}