using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Collections;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeBackground), nameof(NodeBorderBrush), nameof(NodeTextBrush),
        nameof(DecisionFillBrush), nameof(DecisionStrokeBrush), nameof(LinkCircleBrush), nameof(LinkCircleStrokeBrush),
        nameof(EffectiveFillColor))]
    private string? _fillColor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeBackground), nameof(NodeBorderBrush), nameof(NodeTextBrush),
        nameof(DecisionFillBrush), nameof(DecisionStrokeBrush), nameof(LinkCircleBrush), nameof(LinkCircleStrokeBrush),
        nameof(EffectiveBorderColor))]
    private string? _borderColor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeTextBrush), nameof(DecisionFillBrush), nameof(DecisionStrokeBrush),
        nameof(LinkCircleBrush), nameof(LinkCircleStrokeBrush), nameof(EffectiveTextColor))]
    private string? _textColor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BorderDashArray), nameof(HasCustomBorderDash), nameof(CardBorderThickness), nameof(EffectiveBorderStyle))]
    private LineStyle? _borderStyle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveFontSize))]
    private double? _fontSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveIsBold), nameof(EffectiveFontWeight))]
    private bool? _isBold;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveIsItalic), nameof(EffectiveFontStyle))]
    private bool? _isItalic;

    public LineStyle EffectiveBorderStyle =>
        BorderStyle ?? Owner?.GetKindDefaultStyle(Kind)?.BorderStyle ?? LineStyle.Solid;

    public AvaloniaList<double>? BorderDashArray => EffectiveBorderStyle switch
    {
        LineStyle.Dashed => DashedArray,
        LineStyle.Dotted => DottedArray,
        _ => null,
    };

    public bool HasCustomBorderDash => EffectiveBorderStyle != LineStyle.Solid && !IsDecision && !IsLink;

    public Thickness CardBorderThickness => HasCustomBorderDash ? ThicknessZero : NodeBorderThickness;

    public double BorderStrokeThickness => NodeBorderThickness.Left > 0 ? NodeBorderThickness.Left : 2.0;

    public double BorderCornerRadiusValue => NodeCornerRadius.TopLeft > 50 ? NodeHeight / 2 : NodeCornerRadius.TopLeft;

    public double EffectiveFontSize =>
        FontSize ?? Owner?.GetKindDefaultStyle(Kind)?.FontSize ?? (Kind == NodeKind.Link ? 11.0 : 13.0);

    public bool EffectiveIsBold =>
        IsBold ?? Owner?.GetKindDefaultStyle(Kind)?.IsBold ?? (Kind != NodeKind.Link);

    public bool EffectiveIsItalic =>
        IsItalic ?? Owner?.GetKindDefaultStyle(Kind)?.IsItalic ?? false;

    public FontWeight EffectiveFontWeight => EffectiveIsBold ? FontWeight.Bold : FontWeight.Normal;

    public FontStyle EffectiveFontStyle => EffectiveIsItalic ? FontStyle.Italic : FontStyle.Normal;

    private string? EffectiveFillHex => FillColor ?? Owner?.GetKindDefaultStyle(Kind)?.FillColor;
    private string? EffectiveBorderHex => BorderColor ?? Owner?.GetKindDefaultStyle(Kind)?.BorderColor;
    private string? EffectiveTextHex => TextColor ?? Owner?.GetKindDefaultStyle(Kind)?.TextColor;

    public Color EffectiveFillColor => ParseOrDefault(EffectiveFillHex, Kind switch
    {
        NodeKind.Start => "#1B7A43",
        NodeKind.Stop => "#7A1B25",
        NodeKind.Decision => "#6B5518",
        NodeKind.SubMachine => "#2B2350",
        NodeKind.Link => "#0F5661",
        _ => "#223041",
    });

    public Color EffectiveBorderColor => ParseOrDefault(EffectiveBorderHex, Kind switch
    {
        NodeKind.Start => "#34C77B",
        NodeKind.Stop => "#E74C3C",
        NodeKind.Decision => "#E8B84B",
        NodeKind.SubMachine => "#7C6BD1",
        NodeKind.Link => "#2EC4B6",
        _ => "#3D5A80",
    });

    public Color EffectiveTextColor => ParseOrDefault(EffectiveTextHex, Kind == NodeKind.Link ? "#9FE8DF" : "#FFFFFF");

    internal void RaiseStylePropertiesChanged()
    {
        OnPropertyChanged(nameof(NodeBackground));
        OnPropertyChanged(nameof(NodeBorderBrush));
        OnPropertyChanged(nameof(NodeTextBrush));
        OnPropertyChanged(nameof(DecisionFillBrush));
        OnPropertyChanged(nameof(DecisionStrokeBrush));
        OnPropertyChanged(nameof(LinkCircleBrush));
        OnPropertyChanged(nameof(LinkCircleStrokeBrush));
        OnPropertyChanged(nameof(EffectiveFillColor));
        OnPropertyChanged(nameof(EffectiveBorderColor));
        OnPropertyChanged(nameof(EffectiveTextColor));
        OnPropertyChanged(nameof(EffectiveBorderStyle));
        OnPropertyChanged(nameof(BorderDashArray));
        OnPropertyChanged(nameof(HasCustomBorderDash));
        OnPropertyChanged(nameof(CardBorderThickness));
        OnPropertyChanged(nameof(EffectiveFontSize));
        OnPropertyChanged(nameof(EffectiveIsBold));
        OnPropertyChanged(nameof(EffectiveIsItalic));
        OnPropertyChanged(nameof(EffectiveFontWeight));
        OnPropertyChanged(nameof(EffectiveFontStyle));
    }

    public Point GetAnchorPoint(AnchorSide side) => side switch
    {
        AnchorSide.TopLeft => new Point(X, Y),
        AnchorSide.Top => new Point(X + NodeWidth / 2, Y),
        AnchorSide.TopRight => new Point(X + NodeWidth, Y),
        AnchorSide.Right => new Point(X + NodeWidth, Y + NodeHeight / 2),
        AnchorSide.BottomRight => new Point(X + NodeWidth, Y + NodeHeight),
        AnchorSide.Bottom => new Point(X + NodeWidth / 2, Y + NodeHeight),
        AnchorSide.BottomLeft => new Point(X, Y + NodeHeight),
        AnchorSide.Left => new Point(X, Y + NodeHeight / 2),
        _ => new Point(X + NodeWidth / 2, Y + NodeHeight / 2),
    };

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

    public IBrush NodeBackground => TryCustomBrush(EffectiveFillHex) ?? Kind switch
    {
        NodeKind.Start => StartBackground,
        NodeKind.Stop => StopBackground,
        NodeKind.Step => StepBackground,
        NodeKind.Decision => TransparentBrush,
        NodeKind.SubMachine => SubMachineBackground,
        NodeKind.Link => TransparentBrush,
        _ => StepBackground,
    };

    public IBrush NodeBorderBrush => TryCustomBrush(EffectiveBorderHex) ?? Kind switch
    {
        NodeKind.Start => StartBorder,
        NodeKind.Stop => StopBorder,
        NodeKind.Step => StepBorder,
        NodeKind.Decision => TransparentBrush,
        NodeKind.SubMachine => SubMachineBorder,
        NodeKind.Link => TransparentBrush,
        _ => StepBorder,
    };

    public IBrush NodeTextBrush => TryCustomBrush(EffectiveTextHex) ?? (Kind == NodeKind.Link ? LinkText : DefaultText);

    public IBrush DecisionFillBrush => TryCustomBrush(EffectiveFillHex) ?? DecisionFill;

    public IBrush DecisionStrokeBrush => TryCustomBrush(EffectiveBorderHex) ?? DecisionStroke;

    public IBrush LinkCircleBrush => TryCustomBrush(EffectiveFillHex) ?? LinkCircleFill;

    public IBrush LinkCircleStrokeBrush => TryCustomBrush(EffectiveBorderHex) ?? LinkCircleStroke;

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

    [ObservableProperty]
    private bool _showAnchorPoints;

    [ObservableProperty]
    private AnchorSide? _highlightedAnchor;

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
    private static readonly IBrush DecisionFill = Frozen("#6B5518");
    private static readonly IBrush DecisionStroke = Frozen("#E8B84B");
    private static readonly IBrush LinkCircleFill = Frozen("#0F5661");
    private static readonly IBrush LinkCircleStroke = Frozen("#2EC4B6");
    private static readonly IBrush LinkText = Frozen("#9FE8DF");
    private static readonly IBrush DefaultText = Frozen("#FFFFFF");

    private static readonly CornerRadius CapsuleRadius = new(999);
    private static readonly CornerRadius CardRadius = new(10);
    private static readonly CornerRadius SubMachineRadius = new(8);
    private static readonly CornerRadius ZeroRadius = new(0);
    private static readonly Thickness BorderThick = new(3);
    private static readonly Thickness BorderThin = new(2);
    private static readonly Thickness HighlightThick = new(3);
    private static readonly Thickness ThicknessZero = new(0);
    private static readonly AvaloniaList<double> DashedArray = [6, 4];
    private static readonly AvaloniaList<double> DottedArray = [2, 3];

    private static IBrush Frozen(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    private static Color ParseOrDefault(string? hex, string fallback)
    {
        if (!string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var parsed))
            return parsed;
        return Color.Parse(fallback);
    }

    private static IBrush? TryCustomBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return null;
        try
        {
            return new ImmutableSolidColorBrush(Color.Parse(hex));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}