using System.Collections.ObjectModel;
using System.IO;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed record NodeStyleDefaults(
    string? FillColor,
    string? BorderColor,
    string? TextColor,
    LineStyle? BorderStyle,
    double? FontSize,
    bool? IsBold,
    bool? IsItalic);

public sealed partial class GraphDocumentViewModel : ObservableObject
{
    private const int MaxUndoDepth = 100;

    private readonly record struct HistoryEntry(StateMachineDefinition Snapshot, int Revision);

    private readonly ISubMachineResolver? _resolver;
    private readonly List<HistoryEntry> _undoStack = [];
    private readonly List<HistoryEntry> _redoStack = [];
    private readonly Dictionary<NodeKind, NodeStyleDefaults> _kindDefaultStyles = [];
    private StateMachineDefinition? _pendingDragSnapshot;
    private StateMachineDefinition? _cleanSnapshot;
    private int _nextRevision = 1;
    private int _currentRevision;
    private int _savedRevision;

    public event EventHandler? StructureChanged;

    public string? GraphNamespace { get; set; }

    private string _name = string.Empty;

    /// <summary>狀態機名稱。唯一建立入口是 <see cref="FromDefinition"/> / <see cref="CreateBlank"/>；
    /// 之後的變更只經 <see cref="ApplyRename"/>（工作區層級的 RenameDocument 呼叫）。</summary>
    public string Name
    {
        get => _name;
        private set => SetProperty(ref _name, value);
    }

    [ObservableProperty]
    private int _version = 1;

    [ObservableProperty]
    private string? _sourceFilePath;

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<TransitionViewModel> Transitions { get; } = [];

    [ObservableProperty]
    private ObservableCollection<GraphDiagnostic> _diagnostics = [];

    [ObservableProperty]
    private EditorMode _editorMode;

    [ObservableProperty]
    private NodeViewModel? _selectedNode;

    [ObservableProperty]
    private TransitionViewModel? _selectedTransition;

    public IRelayCommand DeleteSelectedCommand { get; }
    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }
    public IRelayCommand ResetSelectedNodeStyleCommand { get; }
    public IRelayCommand SetSelectedNodeStyleAsKindDefaultCommand { get; }
    public IRelayCommand ResetSelectedTransitionWaypointsCommand { get; }
    public IRelayCommand ResetSelectedTransitionStyleCommand { get; }

    public static IReadOnlyList<LineStyle> LineStyleOptions { get; } =
        [LineStyle.Solid, LineStyle.Dashed, LineStyle.Dotted];

    public static IReadOnlyList<ConnectionCurveStyle> CurveStyleOptions { get; } =
        [ConnectionCurveStyle.Orthogonal, ConnectionCurveStyle.Bezier, ConnectionCurveStyle.Straight];

    public static IReadOnlyList<double> FontSizeOptions { get; } =
        [10, 11, 12, 13, 14, 16, 18, 20];

    public static IReadOnlyList<double> StrokeThicknessOptions { get; } =
        [1.5, 2.0, 3.0, 4.0];

    public bool IsDesignMode => EditorMode == EditorMode.Design;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool IsDirty => _currentRevision != _savedRevision;
    public string DisplayTitle => IsDirty ? $"{Name} *" : Name;

    public void MarkClean()
    {
        _savedRevision = _currentRevision;
        _cleanSnapshot = ToDefinition();
        NotifyDirtyChanged();
    }

    public bool DiscardChanges()
    {
        if (!IsDirty || _cleanSnapshot is null)
            return false;

        ResetToDefinition(_cleanSnapshot);
        return true;
    }

    public bool HasSelectedNode => SelectedNode is not null;
    public bool SelectedNodeSupportsTimeout => SelectedNode?.Kind is NodeKind.Step or NodeKind.SubMachine;
    public bool SelectedNodeIsStop => SelectedNode?.Kind == NodeKind.Stop;
    public bool SelectedNodeIsSubMachine => SelectedNode?.Kind == NodeKind.SubMachine;
    public bool SelectedNodeIsLink => SelectedNode?.Kind == NodeKind.Link;
    public bool HasInvalidSelectedTimeout => SelectedNodeSupportsTimeout && SelectedNode?.TimeoutMs is <= 0;

    public string? SelectedNodeTitle
    {
        get => SelectedNode?.Title;
        set
        {
            if (SelectedNode is { } node)
                SetNodeTitle(node, value);
        }
    }

    public int? SelectedNodeTimeoutMs
    {
        get => SelectedNode?.TimeoutMs;
        set
        {
            if (SelectedNode is { } node)
                SetNodeTimeoutMs(node, value);
        }
    }

    public string? SelectedNodeStopOutcome
    {
        get => SelectedNode?.StopOutcome;
        set
        {
            if (SelectedNode is { } node)
                SetNodeStopOutcome(node, value);
        }
    }

    public string? SelectedNodeSubMachineRef
    {
        get => SelectedNode?.SubMachineRef;
        set
        {
            if (SelectedNode is { } node)
                SetNodeSubMachineRef(node, value);
        }
    }

    public string? SelectedNodeLinkTarget
    {
        get => SelectedNode?.LinkTarget;
        set
        {
            if (SelectedNode is { } node)
                SetNodeLinkTarget(node, value);
        }
    }

    public string? SelectedNodeFillColor
    {
        get => SelectedNode?.FillColor;
        set
        {
            if (SelectedNode is { } node)
                SetNodeColors(node, value, node.BorderColor, node.TextColor);
        }
    }

    public string? SelectedNodeBorderColor
    {
        get => SelectedNode?.BorderColor;
        set
        {
            if (SelectedNode is { } node)
                SetNodeColors(node, node.FillColor, value, node.TextColor);
        }
    }

    public string? SelectedNodeTextColor
    {
        get => SelectedNode?.TextColor;
        set
        {
            if (SelectedNode is { } node)
                SetNodeColors(node, node.FillColor, node.BorderColor, value);
        }
    }

    public Color SelectedNodeFillAvaloniaColor
    {
        get => SelectedNode?.EffectiveFillColor ?? Colors.Transparent;
        set
        {
            if (SelectedNode is { } node && value != node.EffectiveFillColor)
                SetNodeColors(node, FormatHex(value), node.BorderColor, node.TextColor);
        }
    }

    public Color SelectedNodeBorderAvaloniaColor
    {
        get => SelectedNode?.EffectiveBorderColor ?? Colors.Transparent;
        set
        {
            if (SelectedNode is { } node && value != node.EffectiveBorderColor)
                SetNodeColors(node, node.FillColor, FormatHex(value), node.TextColor);
        }
    }

    public Color SelectedNodeTextAvaloniaColor
    {
        get => SelectedNode?.EffectiveTextColor ?? Colors.White;
        set
        {
            if (SelectedNode is { } node && value != node.EffectiveTextColor)
                SetNodeColors(node, node.FillColor, node.BorderColor, FormatHex(value));
        }
    }

    public LineStyle SelectedNodeBorderStyle
    {
        get => SelectedNode?.EffectiveBorderStyle ?? LineStyle.Solid;
        set
        {
            if (SelectedNode is { } node)
                SetNodeBorderStyle(node, value);
        }
    }

    public double SelectedNodeFontSize
    {
        get => SelectedNode?.EffectiveFontSize ?? 13.0;
        set
        {
            if (SelectedNode is { } node && Math.Abs(value - node.EffectiveFontSize) > 0.01)
                SetNodeFont(node, value, node.IsBold, node.IsItalic);
        }
    }

    public bool SelectedNodeIsBold
    {
        get => SelectedNode?.EffectiveIsBold ?? true;
        set
        {
            if (SelectedNode is { } node && value != node.EffectiveIsBold)
                SetNodeFont(node, node.FontSize, value, node.IsItalic);
        }
    }

    public bool SelectedNodeIsItalic
    {
        get => SelectedNode?.EffectiveIsItalic ?? false;
        set
        {
            if (SelectedNode is { } node && value != node.EffectiveIsItalic)
                SetNodeFont(node, node.FontSize, node.IsBold, value);
        }
    }

    public bool HasSelectedTransition => SelectedTransition is not null;

    public string? SelectedTransitionPortName
    {
        get => SelectedTransition?.PortName;
        set
        {
            if (SelectedTransition is { } transition)
                SetTransitionPortName(transition, value);
        }
    }

    public LineStyle SelectedTransitionLineStyle
    {
        get => SelectedTransition?.LineStyle ?? LineStyle.Solid;
        set
        {
            if (SelectedTransition is { } transition)
                SetTransitionLineStyle(transition, value);
        }
    }

    public ConnectionCurveStyle SelectedTransitionCurveStyle
    {
        get => SelectedTransition?.CurveStyle ?? ConnectionCurveStyle.Orthogonal;
        set
        {
            if (SelectedTransition is { } transition)
                SetTransitionCurveStyle(transition, value);
        }
    }

    public string? SelectedTransitionStrokeColor
    {
        get => SelectedTransition?.StrokeColor;
        set
        {
            if (SelectedTransition is { } transition)
                SetTransitionStyle(transition, value, transition.CustomStrokeThickness, transition.LineStyle);
        }
    }

    public Color SelectedTransitionStrokeAvaloniaColor
    {
        get => SelectedTransition?.EffectiveStrokeColor ?? Color.Parse("#9AA5B1");
        set
        {
            if (SelectedTransition is { } transition && value != transition.EffectiveStrokeColor)
                SetTransitionStyle(transition, FormatHex(value), transition.CustomStrokeThickness, transition.LineStyle);
        }
    }

    public double SelectedTransitionStrokeThickness
    {
        get => SelectedTransition?.CustomStrokeThickness ?? 2.0;
        set
        {
            if (SelectedTransition is { } transition && Math.Abs(value - (transition.CustomStrokeThickness ?? 2.0)) > 0.01)
                SetTransitionStyle(transition, transition.StrokeColor, value, transition.LineStyle);
        }
    }

    partial void OnEditorModeChanged(EditorMode value)
    {
        foreach (var node in Nodes)
            node.RaiseDraggabilityChanged();
        SyncSelectedNodeAnchorPoints();
        OnPropertyChanged(nameof(IsDesignMode));
    }

    partial void OnSelectedNodeChanged(NodeViewModel? value)
    {
        SyncSelectedNodeAnchorPoints();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        ResetSelectedNodeStyleCommand.NotifyCanExecuteChanged();
        SetSelectedNodeStyleAsKindDefaultCommand.NotifyCanExecuteChanged();
        NotifySelectedNodeInspectorProperties();
    }

    internal void SyncSelectedNodeAnchorPoints()
    {
        var isDesign = EditorMode == EditorMode.Design;
        foreach (var node in Nodes)
        {
            node.ShowAnchorPoints = isDesign
                && ReferenceEquals(node, SelectedNode)
                && node.Kind != NodeKind.Stop;
            node.HighlightedAnchor = null;
        }
    }

    partial void OnSelectedTransitionChanged(TransitionViewModel? oldValue, TransitionViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.IsSelected = false;
        if (newValue is not null)
            newValue.IsSelected = true;

        DeleteSelectedCommand.NotifyCanExecuteChanged();
        ResetSelectedTransitionWaypointsCommand.NotifyCanExecuteChanged();
        ResetSelectedTransitionStyleCommand.NotifyCanExecuteChanged();
        NotifySelectedTransitionInspectorProperties();
    }

    private GraphDocumentViewModel(ISubMachineResolver? resolver)
    {
        _resolver = resolver;
        DeleteSelectedCommand = new RelayCommand(() => DeleteSelected(), () => SelectedNode is not null || SelectedTransition is not null);
        UndoCommand = new RelayCommand(Undo, () => CanUndo);
        RedoCommand = new RelayCommand(Redo, () => CanRedo);
        ResetSelectedNodeStyleCommand = new RelayCommand(
            () => { if (SelectedNode is { } node) ResetNodeColors(node); },
            () => SelectedNode is not null);
        SetSelectedNodeStyleAsKindDefaultCommand = new RelayCommand(
            () => { if (SelectedNode is { } node) SetNodeStyleAsKindDefault(node); },
            () => SelectedNode is not null);
        ResetSelectedTransitionWaypointsCommand = new RelayCommand(
            () => { if (SelectedTransition is { } t) SetTransitionWaypoints(t, null); },
            () => SelectedTransition is not null);
        ResetSelectedTransitionStyleCommand = new RelayCommand(
            () => { if (SelectedTransition is { } t) ResetTransitionStyle(t); },
            () => SelectedTransition is not null);
    }

    public static GraphDocumentViewModel FromDefinition(
        StateMachineDefinition definition,
        ISubMachineResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var document = new GraphDocumentViewModel(resolver)
        {
            Name = definition.Name,
            GraphNamespace = definition.Namespace,
            Version = definition.Version,
        };
        document.BuildGraph(definition);
        document.MarkClean();
        return document;
    }

    public static GraphDocumentViewModel CreateBlank(string name, string? graphNamespace = null) =>
        FromDefinition(new StateMachineDefinition
        {
            Name = name,
            Namespace = graphNamespace,
            Nodes =
            [
                new NodeDefinition { Id = "Start", Kind = NodeKind.Start, X = 80, Y = 80 },
                new NodeDefinition { Id = "Stop", Kind = NodeKind.Stop, StopOutcome = StateMachineInstance.DefaultStopOutcome, X = 80, Y = 300 },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "Start", Target = "Stop" },
            ],
        });

    public StateMachineDefinition ToDefinition() => new()
    {
        Name = Name,
        Namespace = GraphNamespace,
        Version = Version,
        Nodes = Nodes.Select(n => new NodeDefinition
        {
            Id = n.Id,
            Kind = n.Kind,
            Title = n.Title,
            X = n.X,
            Y = n.Y,
            TimeoutMs = n.TimeoutMs,
            SubMachineRef = n.SubMachineRef,
            LinkTarget = n.LinkTarget,
            StopOutcome = n.StopOutcome,
            FillColor = n.FillColor,
            BorderColor = n.BorderColor,
            TextColor = n.TextColor,
            BorderStyle = n.BorderStyle,
            FontSize = n.FontSize,
            IsBold = n.IsBold,
            IsItalic = n.IsItalic,
        }).ToList(),
        Transitions = Transitions.Select(t => new TransitionDefinition
        {
            Source = t.SourcePort.NodeId,
            Port = t.PortName,
            Target = t.TargetPort.NodeId,
            Waypoints = t.Waypoints,
            LineStyle = t.LineStyle == LineStyle.Solid ? null : t.LineStyle,
            CurveStyle = t.CurveStyle == ConnectionCurveStyle.Orthogonal ? null : t.CurveStyle,
            StrokeColor = t.StrokeColor,
            StrokeThickness = t.CustomStrokeThickness,
            SourceAnchor = t.SourceAnchor,
            TargetAnchor = t.TargetAnchor,
        }).ToList(),
    };

    public GraphValidationResult Validate() =>
        GraphValidator.Validate(ToDefinition(), _resolver);

    // ------------------------------------------------------------
    // Design-mode editing (every mutation is undoable + refreshes diagnostics)
    // ------------------------------------------------------------

    public NodeViewModel AddNode(NodeKind kind, Point? location = null)
    {
        PushUndo();
        var node = new NodeViewModel
        {
            Id = GenerateId(kind),
            Kind = kind,
            Owner = this,
        };
        node.Location = location ?? new Point(60 + Nodes.Count * 30, 60 + Nodes.Count * 30);

        if (kind != NodeKind.Start)
            EnsureInputPort(node);
        switch (kind)
        {
            // WinForms 式拖放：新節點直接自帶可拉線的預設出口
            case NodeKind.Start:
            case NodeKind.Step:
            case NodeKind.SubMachine:
                AddOutputPort(node, "Next");
                break;
            case NodeKind.Decision:
                AddOutputPort(node, "True");
                AddOutputPort(node, "False");
                break;
        }

        Nodes.Add(node);
        RecomputePortLabels(node);
        UpdatePortAnchors(node);
        SelectedNode = node;
        RefreshDiagnostics();
        StructureChanged?.Invoke(this, EventArgs.Empty);
        return node;
    }

    public bool RemoveNode(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!Nodes.Contains(node))
            return false;

        PushUndo();
        var doomed = Transitions
            .Where(t => string.Equals(t.SourcePort.NodeId, node.Id, StringComparison.Ordinal)
                     || string.Equals(t.TargetPort.NodeId, node.Id, StringComparison.Ordinal))
            .ToList();
        foreach (var transition in doomed)
            DetachTransition(transition);

        Nodes.Remove(node);
        if (ReferenceEquals(SelectedNode, node))
            SelectedNode = null;
        if (SelectedTransition is { } selected
            && (string.Equals(selected.SourcePort.NodeId, node.Id, StringComparison.Ordinal)
                || string.Equals(selected.TargetPort.NodeId, node.Id, StringComparison.Ordinal)))
            SelectedTransition = null;
        node.InputPort = null;
        node.OutputPorts.Clear();
        node.AllPorts.Clear();
        RefreshDiagnostics();
        StructureChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool AddTransition(
        NodeViewModel source,
        NodeViewModel target,
        string? portName = null,
        AnchorSide? sourceAnchor = null,
        AnchorSide? targetAnchor = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (!Nodes.Contains(source) || !Nodes.Contains(target))
            return false;

        PushUndo();
        var normalized = NormalizePort(portName);
        var output = source.OutputPorts.FirstOrDefault(p =>
            string.Equals(p.Name, normalized, StringComparison.Ordinal))
            ?? AddOutputPort(source, normalized);

        var existing = Transitions.FirstOrDefault(t => ReferenceEquals(t.SourcePort, output));
        if (existing is not null)
            DetachTransition(existing);

        var input = EnsureInputPort(target);
        var transition = new TransitionViewModel
        {
            SourcePort = output,
            TargetPort = input,
            PortName = portName,
            SourceAnchor = sourceAnchor,
            TargetAnchor = targetAnchor,
            SemanticTone = SemanticToneExtensions.FromPortName(normalized),
        };
        Transitions.Add(transition);
        output.IsConnected = true;
        input.IsConnected = true;
        RecomputePortLabels(source);
        UpdatePortAnchors(source);
        RefreshDiagnostics();
        return true;
    }

    public TransitionViewModel? AddTransitionFromAnchor(
        NodeViewModel source,
        NodeViewModel target,
        AnchorSide sourceAnchor,
        AnchorSide? targetAnchor = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        if (!Nodes.Contains(source) || !Nodes.Contains(target)
            || ReferenceEquals(source, target)
            || source.Kind == NodeKind.Stop)
            return null;

        var portName = ResolveAutoPortName(source);
        if (!AddTransition(source, target, portName, sourceAnchor, targetAnchor))
            return null;

        var created = Transitions[^1];
        SelectedNode = null;
        SelectedTransition = created;
        return created;
    }

    private static string? ResolveAutoPortName(NodeViewModel source)
    {
        var openPort = source.OutputPorts.FirstOrDefault(p => !p.IsConnected);
        if (openPort is not null)
            return string.Equals(openPort.Name, "Next", StringComparison.Ordinal) ? null : openPort.Name;

        bool HasPort(string name) =>
            source.OutputPorts.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal));

        if (source.Kind == NodeKind.Decision)
        {
            if (!HasPort("True"))
                return "True";
            if (!HasPort("False"))
                return "False";
        }
        else if (!HasPort("Next"))
        {
            return null;
        }

        if (source.TimeoutMs is > 0 && !HasPort("Timeout"))
            return "Timeout";

        var suffix = 2;
        while (HasPort($"Port{suffix}"))
            suffix++;
        return $"Port{suffix}";
    }

    /// <summary>
    /// Rewires an existing transition to a different source and/or target node (draw.io-style
    /// endpoint drag-and-drop). Passing <c>null</c> keeps the current source/target; when both
    /// endpoints would stay unchanged nothing happens and no undo entry is recorded.
    /// </summary>
    public bool RewireTransition(
        TransitionViewModel transition,
        NodeViewModel? newSource,
        string? newPort,
        NodeViewModel? newTarget,
        AnchorSide? sourceAnchor = null,
        AnchorSide? targetAnchor = null)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (!Transitions.Contains(transition))
            return false;

        var oldSource = FindNode(transition.SourcePort.NodeId);
        var oldTarget = FindNode(transition.TargetPort.NodeId);
        var source = newSource ?? oldSource;
        var target = newTarget ?? oldTarget;
        if (source is null || target is null || !Nodes.Contains(source) || !Nodes.Contains(target))
            return false;

        var effectivePort = newSource is not null ? newPort : (newPort ?? transition.PortName);
        var effectiveSourceAnchor = sourceAnchor ?? (newSource is null ? transition.SourceAnchor : null);
        var effectiveTargetAnchor = targetAnchor ?? (newTarget is null ? transition.TargetAnchor : null);

        var sameSource = ReferenceEquals(source, oldSource)
            && string.Equals(NormalizePort(effectivePort), NormalizePort(transition.PortName), StringComparison.Ordinal);
        var sameTarget = ReferenceEquals(target, oldTarget);
        var sameAnchors = effectiveSourceAnchor == transition.SourceAnchor
            && effectiveTargetAnchor == transition.TargetAnchor;

        if (sameSource && sameTarget && sameAnchors)
            return false;

        PushUndo();

        var oldOutput = transition.SourcePort;
        var oldLineStyle = transition.LineStyle;
        var oldCurveStyle = transition.CurveStyle;
        var oldStrokeColor = transition.StrokeColor;
        var oldStrokeThickness = transition.CustomStrokeThickness;
        Transitions.Remove(transition);
        if (ReferenceEquals(SelectedTransition, transition))
            SelectedTransition = null;

        RecomputePortLabels(oldSource);
        if (!Transitions.Any(t => ReferenceEquals(t.SourcePort, oldOutput)))
            oldOutput.IsConnected = false;
        if (!Transitions.Any(t => string.Equals(t.TargetPort.NodeId, oldTarget?.Id, StringComparison.Ordinal)))
            if (oldTarget?.InputPort is { } oldInputPort)
                oldInputPort.IsConnected = false;

        var normalized = NormalizePort(effectivePort);
        var output = source.OutputPorts.FirstOrDefault(p =>
            string.Equals(p.Name, normalized, StringComparison.Ordinal))
            ?? AddOutputPort(source, normalized);
        var input = EnsureInputPort(target);

        var rewired = new TransitionViewModel
        {
            SourcePort = output,
            TargetPort = input,
            PortName = effectivePort,
            LineStyle = oldLineStyle,
            CurveStyle = oldCurveStyle,
            StrokeColor = oldStrokeColor,
            CustomStrokeThickness = oldStrokeThickness,
            SourceAnchor = effectiveSourceAnchor,
            TargetAnchor = effectiveTargetAnchor,
            SemanticTone = SemanticToneExtensions.FromPortName(normalized),
        };
        Transitions.Add(rewired);
        output.IsConnected = true;
        input.IsConnected = true;
        RecomputePortLabels(source);
        UpdatePortAnchors(source);
        SelectedTransition = rewired;
        RefreshDiagnostics();
        StructureChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool AddTransitionById(string sourceId, string targetId, string? portName = null)
    {
        var source = FindNode(sourceId);
        var target = FindNode(targetId);
        return source is not null && target is not null && AddTransition(source, target, portName);
    }

    public bool RemoveTransition(TransitionViewModel transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (!Transitions.Contains(transition))
            return false;

        PushUndo();
        DetachTransition(transition);
        if (ReferenceEquals(SelectedTransition, transition))
            SelectedTransition = null;
        RefreshDiagnostics();
        return true;
    }

    public void UpdateNodeProperties(
        NodeViewModel node,
        string? title,
        int? timeoutMs,
        string? stopOutcome,
        string? subMachineRef,
        string? linkTarget)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (title is null && timeoutMs is null && stopOutcome is null
            && subMachineRef is null && linkTarget is null)
            return;
        if (!Nodes.Contains(node))
            return;

        var subRefChanged = subMachineRef is not null
            && !string.Equals(node.SubMachineRef, subMachineRef, StringComparison.Ordinal);

        PushUndo();
        if (title is not null)
            node.Title = title;
        if (timeoutMs is not null)
            node.TimeoutMs = timeoutMs;
        if (stopOutcome is not null)
            node.StopOutcome = stopOutcome;
        if (subMachineRef is not null)
            node.SubMachineRef = subMachineRef;
        if (linkTarget is not null)
            node.LinkTarget = linkTarget;
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedNode, node))
            NotifySelectedNodeInspectorProperties();
        if (subRefChanged)
            StructureChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetNodeTitle(NodeViewModel node, string? title) =>
        ApplyNodePropertyEdit(node, node.Title, title, static (n, v) => n.Title = v, nameof(SelectedNodeTitle));

    public void SetNodeTimeoutMs(NodeViewModel node, int? timeoutMs)
    {
        if (ApplyNodePropertyEdit(node, node.TimeoutMs, timeoutMs, static (n, v) => n.TimeoutMs = v, nameof(SelectedNodeTimeoutMs)))
            OnPropertyChanged(nameof(HasInvalidSelectedTimeout));
    }

    public void SetNodeStopOutcome(NodeViewModel node, string? stopOutcome) =>
        ApplyNodePropertyEdit(node, node.StopOutcome, stopOutcome, static (n, v) => n.StopOutcome = v, nameof(SelectedNodeStopOutcome));

    public void SetNodeSubMachineRef(NodeViewModel node, string? subMachineRef)
    {
        if (ApplyNodePropertyEdit(node, node.SubMachineRef, subMachineRef, static (n, v) => n.SubMachineRef = v, nameof(SelectedNodeSubMachineRef)))
            StructureChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetNodeLinkTarget(NodeViewModel node, string? linkTarget) =>
        ApplyNodePropertyEdit(node, node.LinkTarget, linkTarget, static (n, v) => n.LinkTarget = v, nameof(SelectedNodeLinkTarget));

    public void SetNodeColors(NodeViewModel node, string? fillColor, string? borderColor, string? textColor)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!Nodes.Contains(node)
            || (string.Equals(fillColor, node.FillColor, StringComparison.Ordinal)
                && string.Equals(borderColor, node.BorderColor, StringComparison.Ordinal)
                && string.Equals(textColor, node.TextColor, StringComparison.Ordinal)))
            return;

        PushUndo();
        node.FillColor = fillColor;
        node.BorderColor = borderColor;
        node.TextColor = textColor;
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedNode, node))
            NotifySelectedNodeInspectorProperties();
    }

    public void ResetNodeColors(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!Nodes.Contains(node)
            || (node.FillColor is null && node.BorderColor is null && node.TextColor is null
                && node.BorderStyle is null && node.FontSize is null && node.IsBold is null && node.IsItalic is null))
            return;

        PushUndo();
        node.FillColor = null;
        node.BorderColor = null;
        node.TextColor = null;
        node.BorderStyle = null;
        node.FontSize = null;
        node.IsBold = null;
        node.IsItalic = null;
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedNode, node))
            NotifySelectedNodeInspectorProperties();
    }

    public void SetNodeBorderStyle(NodeViewModel node, LineStyle borderStyle) =>
        ApplyNodePropertyEdit(node, node.BorderStyle, (LineStyle?)borderStyle, static (n, v) => n.BorderStyle = v, nameof(SelectedNodeBorderStyle));

    public void SetNodeFont(NodeViewModel node, double? fontSize, bool? isBold, bool? isItalic)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!Nodes.Contains(node)
            || (node.FontSize == fontSize && node.IsBold == isBold && node.IsItalic == isItalic))
            return;

        PushUndo();
        node.FontSize = fontSize;
        node.IsBold = isBold;
        node.IsItalic = isItalic;
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedNode, node))
            NotifySelectedNodeInspectorProperties();
    }

    public NodeStyleDefaults? GetKindDefaultStyle(NodeKind kind) =>
        _kindDefaultStyles.TryGetValue(kind, out var defaults) ? defaults : null;

    public void SetNodeStyleAsKindDefault(NodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!Nodes.Contains(node))
            return;

        var existing = GetKindDefaultStyle(node.Kind);
        var preset = new NodeStyleDefaults(
            FillColor: node.FillColor ?? existing?.FillColor,
            BorderColor: node.BorderColor ?? existing?.BorderColor,
            TextColor: node.TextColor ?? existing?.TextColor,
            BorderStyle: node.BorderStyle ?? existing?.BorderStyle,
            FontSize: node.FontSize ?? existing?.FontSize,
            IsBold: node.IsBold ?? existing?.IsBold,
            IsItalic: node.IsItalic ?? existing?.IsItalic);

        _kindDefaultStyles[node.Kind] = preset;

        // Clear per-node overrides on the source node so it cleanly inherits the kind default
        node.FillColor = null;
        node.BorderColor = null;
        node.TextColor = null;
        node.BorderStyle = null;
        node.FontSize = null;
        node.IsBold = null;
        node.IsItalic = null;

        foreach (var peer in Nodes)
        {
            if (peer.Kind == node.Kind)
                peer.RaiseStylePropertiesChanged();
        }

        if (ReferenceEquals(SelectedNode, node))
            NotifySelectedNodeInspectorProperties();
    }

    public void SetTransitionLineStyle(TransitionViewModel transition, LineStyle lineStyle) =>
        SetTransitionStyle(transition, transition.StrokeColor, transition.CustomStrokeThickness, lineStyle, transition.CurveStyle);

    public void SetTransitionCurveStyle(TransitionViewModel transition, ConnectionCurveStyle curveStyle) =>
        SetTransitionStyle(transition, transition.StrokeColor, transition.CustomStrokeThickness, transition.LineStyle, curveStyle);

    public void SetTransitionStyle(
        TransitionViewModel transition,
        string? strokeColor,
        double? strokeThickness,
        LineStyle lineStyle,
        ConnectionCurveStyle? curveStyle = null)
    {
        ArgumentNullException.ThrowIfNull(transition);
        var effectiveCurve = curveStyle ?? transition.CurveStyle;
        if (!Transitions.Contains(transition)
            || (string.Equals(transition.StrokeColor, strokeColor, StringComparison.Ordinal)
                && transition.CustomStrokeThickness == strokeThickness
                && transition.LineStyle == lineStyle
                && transition.CurveStyle == effectiveCurve))
            return;

        PushUndo();
        transition.StrokeColor = string.IsNullOrWhiteSpace(strokeColor) ? null : strokeColor;
        transition.CustomStrokeThickness = strokeThickness;
        transition.LineStyle = lineStyle;
        transition.CurveStyle = effectiveCurve;
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedTransition, transition))
            NotifySelectedTransitionInspectorProperties();
    }

    public void ResetTransitionStyle(TransitionViewModel transition) =>
        SetTransitionStyle(transition, null, null, LineStyle.Solid, ConnectionCurveStyle.Orthogonal);

    public void SetTransitionPortName(TransitionViewModel transition, string? portName)
    {
        ArgumentNullException.ThrowIfNull(transition);
        var normalized = string.IsNullOrWhiteSpace(portName) ? null : portName.Trim();
        if (!Transitions.Contains(transition) || string.Equals(transition.PortName, normalized, StringComparison.Ordinal))
            return;

        PushUndo();
        transition.PortName = normalized;
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedTransition, transition))
            NotifySelectedTransitionInspectorProperties();
    }

    private void NotifySelectedTransitionInspectorProperties()
    {
        OnPropertyChanged(nameof(HasSelectedTransition));
        OnPropertyChanged(nameof(SelectedTransitionPortName));
        OnPropertyChanged(nameof(SelectedTransitionLineStyle));
        OnPropertyChanged(nameof(SelectedTransitionCurveStyle));
        OnPropertyChanged(nameof(SelectedTransitionStrokeColor));
        OnPropertyChanged(nameof(SelectedTransitionStrokeAvaloniaColor));
        OnPropertyChanged(nameof(SelectedTransitionStrokeThickness));
    }

    public void SetTransitionWaypoints(TransitionViewModel transition, IReadOnlyList<RoutePoint>? waypoints)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (!Transitions.Contains(transition)
            || WaypointsEqual(transition.Waypoints, waypoints))
            return;

        PushUndo();
        transition.Waypoints = waypoints;
        RefreshDiagnostics();
    }

    public void BeginNodeDrag() =>
        _pendingDragSnapshot = EditorMode == EditorMode.Design ? ToDefinition() : null;

    public bool CommitNodeDrag()
    {
        if (_pendingDragSnapshot is not { } before)
            return false;

        _pendingDragSnapshot = null;
        if (!HasNodePositionsChanged(before))
            return false;

        _undoStack.Add(new HistoryEntry(before, _currentRevision));
        Trim(_undoStack);
        _currentRevision = _nextRevision++;
        _redoStack.Clear();
        RaiseHistoryChanged();
        return true;
    }

    public bool NudgeSelectedNode(double dx, double dy)
    {
        if (EditorMode != EditorMode.Design || SelectedNode is not { } node || (dx == 0 && dy == 0))
            return false;

        PushUndo();
        node.Location = new Point(node.X + dx, node.Y + dy);
        return true;
    }

    public bool DeleteSelected()
    {
        if (SelectedTransition is { } transition)
            return RemoveTransition(transition);
        if (SelectedNode is { } node)
            return RemoveNode(node);
        return false;
    }

    public bool SelectNodeById(string? nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || FindNode(nodeId) is not { } node)
            return false;

        SelectedTransition = null;
        SelectedNode = node;
        return true;
    }

    public void Undo()
    {
        if (_undoStack.Count == 0)
            return;

        _redoStack.Add(new HistoryEntry(ToDefinition(), _currentRevision));
        Trim(_redoStack);
        var previous = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        _currentRevision = previous.Revision;
        ReplaceGraph(previous.Snapshot);
        RaiseHistoryChanged();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0)
            return;

        _undoStack.Add(new HistoryEntry(ToDefinition(), _currentRevision));
        Trim(_undoStack);
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        _currentRevision = next.Revision;
        ReplaceGraph(next.Snapshot);
        RaiseHistoryChanged();
    }

    // ------------------------------------------------------------
    // Rename (workspace-level; intentionally excluded from per-document Undo)
    // ------------------------------------------------------------

    /// <summary>
    /// 改名：不推 Undo 棧（名稱屬工作區層級唯一性，納入單文件 Undo 會造成跨文件撞名與斷鏈）。
    /// 同時更新本文件中以自身舊名為 <c>SubMachineRef</c> 的節點。識別字與唯一性驗證由工作區層負責。
    /// </summary>
    internal void ApplyRename(string newName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        var oldName = Name;
        if (string.Equals(oldName, newName, StringComparison.Ordinal))
            return;

        Name = newName;
        _currentRevision = _nextRevision++;
        UpdateSubMachineReferences(oldName, newName);
        RefreshDiagnostics();
        NotifyDirtyChanged();
        StructureChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 將所有 <c>SubMachineRef == oldName</c> 的節點改指向 <c>newName</c>，回傳受影響節點數；
    /// 沒有任何引用時回傳 0，且不產生任何變化（不推 Undo、不觸發事件）。
    /// </summary>
    internal int ApplySubMachineRename(string oldName, string newName)
    {
        var affected = UpdateSubMachineReferences(oldName, newName);
        if (affected == 0)
            return 0;

        RefreshDiagnostics();
        StructureChanged?.Invoke(this, EventArgs.Empty);
        return affected;
    }

    private int UpdateSubMachineReferences(string oldName, string newName)
    {
        var affected = 0;
        var selectedAffected = false;
        foreach (var node in Nodes)
        {
            if (!string.Equals(node.SubMachineRef, oldName, StringComparison.Ordinal))
                continue;
            node.SubMachineRef = newName;
            affected++;
            if (ReferenceEquals(node, SelectedNode))
                selectedAffected = true;
        }

        if (affected == 0)
            return 0;

        if (selectedAffected && SelectedNode is not null)
            OnPropertyChanged(nameof(SelectedNodeSubMachineRef));

        return affected;
    }

    // ------------------------------------------------------------
    // JSON persistence
    // ------------------------------------------------------------

    public string ToJson() => StateMachineJsonSerializer.Serialize(ToDefinition());

    public void LoadFromJson(string json)
    {
        var result = StateMachineJsonSerializer.Deserialize(json);
        if (!result.Success || result.Definition is null)
        {
            var message = result.Diagnostics.Count > 0
                ? result.Diagnostics[0].Message
                : "JSON 載入失敗。";
            throw new InvalidDataException(message);
        }

        PushUndo();
        ReplaceGraph(result.Definition);
        RaiseHistoryChanged();
    }

    public void ResetToDefinition(StateMachineDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        GraphNamespace = definition.Namespace;
        Version = definition.Version;
        _undoStack.Clear();
        _redoStack.Clear();
        _currentRevision = 0;
        _savedRevision = 0;
        ReplaceGraph(definition);
        _cleanSnapshot = ToDefinition();
        RaiseHistoryChanged();
    }

    public void SaveToFile(string path)
    {
        File.WriteAllText(path, ToJson());
        SourceFilePath = path;
        MarkClean();
    }

    public void LoadFromFile(string path)
    {
        if (new FileInfo(path).Length > StateMachineJsonSerializer.MaxFileSizeBytes)
            throw new InvalidDataException($"檔案大小超過上限（{StateMachineJsonSerializer.MaxFileSizeBytes / (1024 * 1024)} MB）。");

        LoadFromJson(File.ReadAllText(path));
        SourceFilePath = path;
        MarkClean();
    }

    // ------------------------------------------------------------
    // Runtime snapshot
    // ------------------------------------------------------------

    public void ApplySnapshot(MachineRuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        ResetRuntimeFlags();

        if (snapshot.CurrentNodeId is { } currentId)
        {
            var node = FindNode(currentId);
            if (node is not null)
            {
                node.IsActive = snapshot.State is MachineRunState.Running
                    or MachineRunState.Paused
                    or MachineRunState.Completed;
                node.IsPaused = snapshot.State == MachineRunState.Paused;
                node.IsFaulted = snapshot.State == MachineRunState.Faulted;
                node.IsAborted = snapshot.State == MachineRunState.Aborted;
                node.StepElapsedMs = snapshot.StepElapsed?.TotalMilliseconds ?? 0;
                node.TimeoutProgress = node.TimeoutMs is > 0
                    ? Math.Clamp(node.StepElapsedMs / node.TimeoutMs.Value, 0, 1)
                    : 0;

                if (node.IsSubMachine)
                    node.SubMachineActiveNodeTitle = ResolveSubNodeTitle(
                        snapshot.ActiveSubMachine?.CurrentNodeId, node.SubMachineRef);
            }
        }

        foreach (var transition in Transitions)
            transition.IsRecentlyTaken = false;

        if (snapshot.History.Count > 0)
        {
            var last = snapshot.History[^1];
            var target = Transitions.FirstOrDefault(t =>
                t.SourcePort.NodeId == last.FromNodeId
                && string.Equals(t.DisplayPortName, NormalizePort(last.Port), StringComparison.Ordinal));
            if (target is not null)
                target.IsRecentlyTaken = true;
        }
    }

    public void ClearRuntimeHighlight()
    {
        ResetRuntimeFlags();
        foreach (var transition in Transitions)
            transition.IsRecentlyTaken = false;
    }

    private void ResetRuntimeFlags()
    {
        foreach (var node in Nodes)
        {
            node.IsActive = false;
            node.IsPaused = false;
            node.IsFaulted = false;
            node.IsAborted = false;
            node.StepElapsedMs = 0;
            node.TimeoutProgress = 0;
            node.SubMachineActiveNodeTitle = null;
        }
    }

    // ------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------

    internal void OnNodeMoved(NodeViewModel node) => UpdatePortAnchors(node);

    private NodeViewModel? FindNode(string id) =>
        Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    private string? ResolveSubNodeTitle(string? subNodeId, string? subMachineRef)
    {
        if (subNodeId is null)
            return null;
        if (subMachineRef is not null && _resolver?.Resolve(subMachineRef) is { } child)
            return child.NodeById(subNodeId) is { } node ? node.Title ?? node.Id : subNodeId;
        return subNodeId;
    }

    private void BuildGraph(StateMachineDefinition definition)
    {
        Nodes.Clear();
        Transitions.Clear();

        var nodeMap = new Dictionary<string, NodeViewModel>(StringComparer.Ordinal);
        foreach (var nodeDefinition in definition.Nodes)
        {
            var node = new NodeViewModel
            {
                Id = nodeDefinition.Id,
                Kind = nodeDefinition.Kind,
                Title = nodeDefinition.Title,
                TimeoutMs = nodeDefinition.TimeoutMs,
                StopOutcome = nodeDefinition.StopOutcome,
                SubMachineRef = nodeDefinition.SubMachineRef,
                LinkTarget = nodeDefinition.LinkTarget,
                FillColor = nodeDefinition.FillColor,
                BorderColor = nodeDefinition.BorderColor,
                TextColor = nodeDefinition.TextColor,
                BorderStyle = nodeDefinition.BorderStyle,
                FontSize = nodeDefinition.FontSize,
                IsBold = nodeDefinition.IsBold,
                IsItalic = nodeDefinition.IsItalic,
                Owner = this,
            };
            node.Location = new Point(nodeDefinition.X, nodeDefinition.Y);
            if (node.Kind == NodeKind.Start)
                AddOutputPort(node, "Next");
            Nodes.Add(node);
            nodeMap[node.Id] = node;
        }

        foreach (var transition in definition.Transitions)
        {
            if (!nodeMap.TryGetValue(transition.Source, out var source)
                || !nodeMap.TryGetValue(transition.Target, out var target))
                continue;

            var outputPort = source.OutputPorts.FirstOrDefault(p =>
                string.Equals(p.Name, NormalizePort(transition.Port), StringComparison.Ordinal))
                ?? AddOutputPort(source, NormalizePort(transition.Port));

            var inputPort = EnsureInputPort(target);

            Transitions.Add(new TransitionViewModel
            {
                SourcePort = outputPort,
                TargetPort = inputPort,
                PortName = transition.Port,
                Waypoints = transition.Waypoints,
                LineStyle = transition.LineStyle ?? LineStyle.Solid,
                CurveStyle = transition.CurveStyle ?? ConnectionCurveStyle.Orthogonal,
                StrokeColor = transition.StrokeColor,
                CustomStrokeThickness = transition.StrokeThickness,
                SourceAnchor = transition.SourceAnchor,
                TargetAnchor = transition.TargetAnchor,
                SemanticTone = SemanticToneExtensions.FromPortName(transition.Port),
            });
        }

        foreach (var node in Nodes)
        {
            if (node.InputPort is not null)
                node.InputPort.IsConnected = definition.HasIncoming(node.Id);

            RecomputePortLabels(node);
            UpdatePortAnchors(node);
        }

        RefreshDiagnostics();
    }

    /// <summary>
    /// Undo/Redo、ResetToDefinition、LoadFromJson 共用的圖形置換。<c>Name</c> 刻意不在此覆寫：
    /// 改名屬工作區層級操作，圖形歷史不應把名稱改回舊值。
    /// </summary>
    private void ReplaceGraph(StateMachineDefinition definition)
    {
        BuildGraph(definition);
        SelectedNode = null;
        SelectedTransition = null;
        NotifySelectedNodeInspectorProperties();
        StructureChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool ApplyNodePropertyEdit<T>(
        NodeViewModel node,
        T currentValue,
        T newValue,
        Action<NodeViewModel, T> assign,
        string proxyPropertyName)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!Nodes.Contains(node) || EqualityComparer<T>.Default.Equals(currentValue, newValue))
            return false;

        PushUndo();
        assign(node, newValue);
        RefreshDiagnostics();
        if (ReferenceEquals(SelectedNode, node))
            OnPropertyChanged(proxyPropertyName);
        return true;
    }

    private void NotifySelectedNodeInspectorProperties()
    {
        OnPropertyChanged(nameof(SelectedNodeTitle));
        OnPropertyChanged(nameof(SelectedNodeTimeoutMs));
        OnPropertyChanged(nameof(SelectedNodeStopOutcome));
        OnPropertyChanged(nameof(SelectedNodeSubMachineRef));
        OnPropertyChanged(nameof(SelectedNodeLinkTarget));
        OnPropertyChanged(nameof(SelectedNodeFillColor));
        OnPropertyChanged(nameof(SelectedNodeBorderColor));
        OnPropertyChanged(nameof(SelectedNodeTextColor));
        OnPropertyChanged(nameof(SelectedNodeFillAvaloniaColor));
        OnPropertyChanged(nameof(SelectedNodeBorderAvaloniaColor));
        OnPropertyChanged(nameof(SelectedNodeTextAvaloniaColor));
        OnPropertyChanged(nameof(SelectedNodeBorderStyle));
        OnPropertyChanged(nameof(SelectedNodeFontSize));
        OnPropertyChanged(nameof(SelectedNodeIsBold));
        OnPropertyChanged(nameof(SelectedNodeIsItalic));
        OnPropertyChanged(nameof(HasSelectedNode));
        OnPropertyChanged(nameof(SelectedNodeSupportsTimeout));
        OnPropertyChanged(nameof(SelectedNodeIsStop));
        OnPropertyChanged(nameof(SelectedNodeIsSubMachine));
        OnPropertyChanged(nameof(SelectedNodeIsLink));
        OnPropertyChanged(nameof(HasInvalidSelectedTimeout));
    }

    private bool HasNodePositionsChanged(StateMachineDefinition before)
    {
        if (before.Nodes.Count != Nodes.Count)
            return true;

        for (var i = 0; i < Nodes.Count; i++)
        {
            var current = Nodes[i];
            var prev = before.Nodes[i];
            if (!string.Equals(current.Id, prev.Id, StringComparison.Ordinal)
                || current.X != prev.X
                || current.Y != prev.Y)
                return true;
        }

        return false;
    }

    private PortViewModel EnsureInputPort(NodeViewModel node)
    {
        node.InputPort ??= new PortViewModel
        {
            NodeId = node.Id,
            Name = "In",
            IsInput = true,
        };
        if (!node.AllPorts.Contains(node.InputPort))
            node.AllPorts.Add(node.InputPort);
        return node.InputPort;
    }

    private PortViewModel AddOutputPort(NodeViewModel node, string name)
    {
        var port = new PortViewModel { NodeId = node.Id, Name = name, IsInput = false };
        node.OutputPorts.Add(port);
        node.AllPorts.Add(port);
        return port;
    }

    private void DetachTransition(TransitionViewModel transition)
    {
        Transitions.Remove(transition);
        transition.SourcePort.IsConnected = false;
        RecomputePortLabels(FindNode(transition.SourcePort.NodeId));

        var target = FindNode(transition.TargetPort.NodeId);
        if (target is not null && !Transitions.Any(t =>
                string.Equals(t.TargetPort.NodeId, target.Id, StringComparison.Ordinal)))
            target.InputPort!.IsConnected = false;
    }

    private void RecomputePortLabels(NodeViewModel? node)
    {
        if (node is null)
            return;

        var multiExit = node.IsDecision || node.OutputPorts.Count > 1;
        foreach (var port in node.OutputPorts)
        {
            port.IsConnected = Transitions.Any(t => ReferenceEquals(t.SourcePort, port));
            port.ShowNameLabel = multiExit
                || (port.Name.Length > 0 && !string.Equals(port.Name, "Next", StringComparison.Ordinal));
        }
    }

    private string GenerateId(NodeKind kind)
    {
        var prefix = kind switch
        {
            NodeKind.Start => "Start",
            NodeKind.Stop => "Stop",
            NodeKind.Step => "Step",
            NodeKind.Decision => "Decision",
            NodeKind.SubMachine => "SubMachine",
            NodeKind.Link => "Link",
            _ => "Node",
        };

        for (var n = 1; ; n++)
        {
            var candidate = prefix + n;
            if (!Nodes.Any(existing => string.Equals(existing.Id, candidate, StringComparison.Ordinal)))
                return candidate;
        }
    }

    private void PushUndo()
    {
        _undoStack.Add(new HistoryEntry(ToDefinition(), _currentRevision));
        Trim(_undoStack);
        _currentRevision = _nextRevision++;
        _redoStack.Clear();
        RaiseHistoryChanged();
    }

    private static void Trim(List<HistoryEntry> stack)
    {
        if (stack.Count > MaxUndoDepth)
            stack.RemoveAt(0);
    }

    private void NotifyDirtyChanged()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DisplayTitle));
    }

    private void RaiseHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        NotifyDirtyChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        ResetSelectedNodeStyleCommand.NotifyCanExecuteChanged();
    }

    private void RefreshDiagnostics() => Diagnostics = [.. Validate().Diagnostics];

    private void UpdatePortAnchors(NodeViewModel node)
    {
        if (node.InputPort is { } input)
        {
            input.OffsetX = node.NodeWidth / 2;
            input.OffsetY = 0;
            input.Anchor = node.Location + new Vector(input.OffsetX, input.OffsetY);
        }

        var count = node.OutputPorts.Count;
        var spacing = count > 1
            ? Math.Min(NodeLayout.PortSpacing, (node.NodeWidth - 24) / Math.Max(1, count - 1))
            : 0;
        var startX = node.NodeWidth / 2 - (count - 1) * spacing / 2;
        for (var i = 0; i < count; i++)
        {
            var port = node.OutputPorts[i];
            port.OffsetX = startX + i * spacing;
            port.OffsetY = node.NodeHeight;
            port.Anchor = node.Location + new Vector(port.OffsetX, port.OffsetY);
        }
    }

    internal static string NormalizePort(string? port) =>
        string.IsNullOrWhiteSpace(port) ? "Next" : port;

    private static string FormatHex(Color c) =>
        c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static bool WaypointsEqual(IReadOnlyList<RoutePoint>? a, IReadOnlyList<RoutePoint>? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        return a.Count == b.Count && a.Zip(b).All(p => p.First.X == p.Second.X && p.First.Y == p.Second.Y);
    }
}