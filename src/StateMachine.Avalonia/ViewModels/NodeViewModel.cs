using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class NodeViewModel : ObservableObject
{
    private Point _location;

    public required string Id { get; init; }
    public required NodeKind Kind { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    private string? _title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimeoutEnabled), nameof(TimeoutProgress))]
    private int? _timeoutMs;

    [ObservableProperty]
    private string? _stopOutcome;

    [ObservableProperty]
    private string? _subMachineRef;

    [ObservableProperty]
    private string? _linkTarget;

    partial void OnTimeoutMsChanged(int? value) =>
        TimeoutProgress = value is > 0 ? Math.Clamp(StepElapsedMs / value.Value, 0, 1) : 0;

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

    public IBrush NodeBackground => Kind switch
    {
        NodeKind.Start => StartBackground,
        NodeKind.Stop => StopBackground,
        NodeKind.Step => StepBackground,
        NodeKind.Decision => TransparentBrush,
        NodeKind.SubMachine => SubMachineBackground,
        NodeKind.Link => TransparentBrush,
        _ => StepBackground,
    };

    public IBrush NodeBorderBrush => Kind switch
    {
        NodeKind.Start => StartBorder,
        NodeKind.Stop => StopBorder,
        NodeKind.Step => StepBorder,
        NodeKind.Decision => TransparentBrush,
        NodeKind.SubMachine => SubMachineBorder,
        NodeKind.Link => TransparentBrush,
        _ => StepBorder,
    };

    public CornerRadius NodeCornerRadius => Kind switch
    {
        NodeKind.Start => CapsuleRadius,
        NodeKind.Stop => CapsuleRadius,
        NodeKind.Step => CardRadius,
        NodeKind.Decision => ZeroRadius,
        NodeKind.SubMachine => SubMachineRadius,
        NodeKind.Link => ZeroRadius,
        _ => CardRadius,
    };

    public Thickness NodeBorderThickness =>
        Kind is NodeKind.Stop or NodeKind.SubMachine ? BorderThick
        : Kind is NodeKind.Decision or NodeKind.Link ? ThicknessZero
        : BorderThin;

    public PortViewModel? InputPort { get; internal set; }

    public ObservableCollection<PortViewModel> OutputPorts { get; } = [];

    public ObservableCollection<PortViewModel> AllPorts { get; } = [];

    public bool IsTimeoutEnabled => TimeoutMs is > 0;

    public bool IsDraggable => Owner is null || Owner.EditorMode == EditorMode.Design;

    internal void RaiseDraggabilityChanged() => OnPropertyChanged(nameof(IsDraggable));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrush), nameof(HighlightThickness), nameof(RuntimeStatusBadge), nameof(HasRuntimeStatusBadge))]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrush), nameof(HighlightThickness), nameof(RuntimeStatusBadge), nameof(HasRuntimeStatusBadge))]
    private bool _isPaused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrush), nameof(HighlightThickness), nameof(RuntimeStatusBadge), nameof(HasRuntimeStatusBadge))]
    private bool _isFaulted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HighlightBrush), nameof(HighlightThickness), nameof(RuntimeStatusBadge), nameof(HasRuntimeStatusBadge))]
    private bool _isAborted;

    public string? RuntimeStatusBadge =>
        IsAborted ? "ABORT"
        : IsFaulted ? "FAULT"
        : IsPaused ? "PAUSED"
        : IsActive ? "ACTIVE"
        : null;

    public bool HasRuntimeStatusBadge => RuntimeStatusBadge is not null;

    public IBrush? HighlightBrush =>
        IsAborted ? AbortedHighlight
        : IsFaulted ? FaultedHighlight
        : IsPaused ? PausedHighlight
        : IsActive ? ActiveHighlight
        : null;

    public Thickness HighlightThickness => HighlightBrush is null ? ThicknessZero : HighlightThick;

    [ObservableProperty]
    private double _stepElapsedMs;

    [ObservableProperty]
    private double _timeoutProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubActiveStep))]
    private string? _subMachineActiveNodeTitle;

    public bool HasSubActiveStep => !string.IsNullOrEmpty(SubMachineActiveNodeTitle);

    private static readonly IBrush TransparentBrush = Frozen("#00000000");
    private static readonly IBrush StartBackground = Frozen("#1B7A43");
    private static readonly IBrush StopBackground = Frozen("#7A1B25");
    private static readonly IBrush StepBackground = Frozen("#223041");
    private static readonly IBrush SubMachineBackground = Frozen("#2B2350");
    private static readonly IBrush StartBorder = Frozen("#34C77B");
    private static readonly IBrush StopBorder = Frozen("#E74C3C");
    private static readonly IBrush StepBorder = Frozen("#3D5A80");
    private static readonly IBrush SubMachineBorder = Frozen("#7C6BD1");
    private static readonly IBrush ActiveHighlight = Frozen("#35D07F");
    private static readonly IBrush PausedHighlight = Frozen("#F5A623");
    private static readonly IBrush FaultedHighlight = Frozen("#E74C3C");
    private static readonly IBrush AbortedHighlight = Frozen("#FF2D55");

    private static readonly CornerRadius CapsuleRadius = new(999);
    private static readonly CornerRadius CardRadius = new(10);
    private static readonly CornerRadius SubMachineRadius = new(8);
    private static readonly CornerRadius ZeroRadius = new(0);
    private static readonly Thickness BorderThick = new(3);
    private static readonly Thickness BorderThin = new(2);
    private static readonly Thickness HighlightThick = new(3);
    private static readonly Thickness ThicknessZero = new(0);

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));
}