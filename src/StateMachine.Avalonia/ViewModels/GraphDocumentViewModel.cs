using System.Collections.ObjectModel;
using System.IO;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class GraphDocumentViewModel : ObservableObject
{
    private const int MaxUndoDepth = 100;

    private readonly ISubMachineResolver? _resolver;
    private readonly List<StateMachineDefinition> _undoStack = [];
    private readonly List<StateMachineDefinition> _redoStack = [];
    private StateMachineDefinition? _pendingDragSnapshot;

    public event EventHandler? StructureChanged;

    public required string Name { get; init; }
    public string? GraphNamespace { get; init; }

    [ObservableProperty]
    private int _version = 1;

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

    public bool IsDesignMode => EditorMode == EditorMode.Design;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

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

    partial void OnEditorModeChanged(EditorMode value)
    {
        foreach (var node in Nodes)
            node.RaiseDraggabilityChanged();
        OnPropertyChanged(nameof(IsDesignMode));
    }

    partial void OnSelectedNodeChanged(NodeViewModel? value)
    {
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        NotifySelectedNodeInspectorProperties();
    }

    partial void OnSelectedTransitionChanged(TransitionViewModel? value) =>
        DeleteSelectedCommand.NotifyCanExecuteChanged();

    private GraphDocumentViewModel(ISubMachineResolver? resolver)
    {
        _resolver = resolver;
        DeleteSelectedCommand = new RelayCommand(() => DeleteSelected(), () => SelectedNode is not null || SelectedTransition is not null);
        UndoCommand = new RelayCommand(Undo, () => CanUndo);
        RedoCommand = new RelayCommand(Redo, () => CanRedo);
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
        return document;
    }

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
        }).ToList(),
        Transitions = Transitions.Select(t => new TransitionDefinition
        {
            Source = t.SourcePort.NodeId,
            Port = t.PortName,
            Target = t.TargetPort.NodeId,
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

    public bool AddTransition(NodeViewModel source, NodeViewModel target, string? portName = null)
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

    public void BeginNodeDrag() =>
        _pendingDragSnapshot = EditorMode == EditorMode.Design ? ToDefinition() : null;

    public bool CommitNodeDrag()
    {
        if (_pendingDragSnapshot is not { } before)
            return false;

        _pendingDragSnapshot = null;
        if (!HasNodePositionsChanged(before))
            return false;

        _undoStack.Add(before);
        Trim(_undoStack);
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

        _redoStack.Add(ToDefinition());
        Trim(_redoStack);
        var previous = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        ReplaceGraph(previous);
        RaiseHistoryChanged();
    }

    public void Redo()
    {
        if (_redoStack.Count == 0)
            return;

        _undoStack.Add(ToDefinition());
        Trim(_undoStack);
        var next = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        ReplaceGraph(next);
        RaiseHistoryChanged();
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

    public void SaveToFile(string path) => File.WriteAllText(path, ToJson());

    public void LoadFromFile(string path) => LoadFromJson(File.ReadAllText(path));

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
        _undoStack.Add(ToDefinition());
        Trim(_undoStack);
        _redoStack.Clear();
        RaiseHistoryChanged();
    }

    private static void Trim(List<StateMachineDefinition> stack)
    {
        if (stack.Count > MaxUndoDepth)
            stack.RemoveAt(0);
    }

    private void RaiseHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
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
}