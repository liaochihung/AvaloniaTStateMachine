using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class PortViewModel : ObservableObject
{
    private Point _anchor;

    public required string NodeId { get; init; }
    public required string Name { get; init; }
    public required bool IsInput { get; init; }

    public Point Anchor
    {
        get => _anchor;
        set => SetProperty(ref _anchor, value);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MarkerLeft))]
    private double _offsetX;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MarkerTop))]
    private double _offsetY;

    public double MarkerLeft => OffsetX - NodeLayout.PortRadius;
    public double MarkerTop => OffsetY - NodeLayout.PortRadius;

    [ObservableProperty]
    private bool _isConnected;

    /// <summary>Shows the exit-name label (True/False/Timeout/...) beside the port dot.</summary>
    [ObservableProperty]
    private bool _showNameLabel;

    public IBrush FillBrush => IsInput ? InputFill : OutputFill;

    private static readonly IBrush InputFill = Frozen("#8899AA");
    private static readonly IBrush OutputFill = Frozen("#4FA3E3");

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}