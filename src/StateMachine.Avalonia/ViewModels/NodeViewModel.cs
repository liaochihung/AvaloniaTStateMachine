using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class NodeViewModel : ObservableObject
{
    private Point _location;

    public required string Id { get; init; }
    public required NodeKind Kind { get; init; }
    public string? Title { get; init; }
    public int? TimeoutMs { get; init; }
    public string? StopOutcome { get; init; }
    public string? SubMachineRef { get; init; }
    public string? LinkTarget { get; init; }

    public string DisplayName => Title ?? Id;

    internal GraphDocumentViewModel? Owner { get; set; }

    public Point Location
    {
        get => _location;
        set
        {
            if (!SetProperty(ref _location, value))
                return;
            OnPropertyChanged(nameof(X));
            OnPropertyChanged(nameof(Y));
            Owner?.OnNodeMoved(this);
        }
    }

    public double X
    {
        get => _location.X;
        set
        {
            if (_location.X != value)
                Location = new Point(value, _location.Y);
        }
    }

    public double Y
    {
        get => _location.Y;
        set
        {
            if (_location.Y != value)
                Location = new Point(_location.X, value);
        }
    }

    public double NodeWidth => NodeLayout.SizeOf(Kind).Width;
    public double NodeHeight => NodeLayout.SizeOf(Kind).Height;

    public bool IsStart => Kind == NodeKind.Start;
    public bool IsStop => Kind == NodeKind.Stop;
    public bool IsStep => Kind == NodeKind.Step;
    public bool IsDecision => Kind == NodeKind.Decision;
    public bool IsSubMachine => Kind == NodeKind.SubMachine;
    public bool IsLink => Kind == NodeKind.Link;

    public string NodeBackgroundHex => Kind switch
    {
        NodeKind.Start => "#1B7A43",
        NodeKind.Stop => "#7A1B25",
        NodeKind.Step => "#223041",
        NodeKind.Decision => "Transparent",
        NodeKind.SubMachine => "#2B2350",
        NodeKind.Link => "Transparent",
        _ => "#223041",
    };

    public string NodeBorderHex => Kind switch
    {
        NodeKind.Start => "#34C77B",
        NodeKind.Stop => "#E74C3C",
        NodeKind.Step => "#3D5A80",
        NodeKind.Decision => "Transparent",
        NodeKind.SubMachine => "#7C6BD1",
        NodeKind.Link => "Transparent",
        _ => "#3D5A80",
    };


    public double NodeCornerRadius => Kind switch
    {
        NodeKind.Start => 999,
        NodeKind.Stop => 999,
        NodeKind.Step => 10,
        NodeKind.Decision => 0,
        NodeKind.SubMachine => 8,
        NodeKind.Link => 0,
        _ => 10,
    };

    public double NodeBorderThickness => Kind is NodeKind.Stop or NodeKind.SubMachine ? 3 : Kind is NodeKind.Decision or NodeKind.Link ? 0 : 2;

    public PortViewModel? InputPort { get; internal set; }

    public ObservableCollection<PortViewModel> OutputPorts { get; } = [];

    public ObservableCollection<PortViewModel> AllPorts { get; } = [];

    public bool IsTimeoutEnabled => TimeoutMs is > 0;

    public bool IsDraggable => Owner is null || Owner.EditorMode == EditorMode.Design;

    internal void RaiseDraggabilityChanged() => OnPropertyChanged(nameof(IsDraggable));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrushHex), nameof(HighlightThickness))]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrushHex), nameof(HighlightThickness))]
    private bool _isPaused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrushHex), nameof(HighlightThickness))]
    private bool _isFaulted;

    public string? HighlightBrushHex =>
        IsFaulted ? "#E74C3C" : IsPaused ? "#F5A623" : IsActive ? "#35D07F" : null;

    public double HighlightThickness => HighlightBrushHex is null ? 0 : 3;

    [ObservableProperty]
    private double _stepElapsedMs;

    [ObservableProperty]
    private double _timeoutProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubActiveStep))]
    private string? _subMachineActiveNodeTitle;

    public bool HasSubActiveStep => !string.IsNullOrEmpty(SubMachineActiveNodeTitle);
}