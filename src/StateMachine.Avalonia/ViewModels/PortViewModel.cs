using Avalonia;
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

    public double OffsetX { get; set; }
    public double OffsetY { get; set; }

    public double MarkerLeft => OffsetX - NodeLayout.PortRadius;
    public double MarkerTop => OffsetY - NodeLayout.PortRadius;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillHex))]
    private bool _isConnected;

    public string FillHex => IsInput ? "#8899AA" : "#4FA3E3";
}