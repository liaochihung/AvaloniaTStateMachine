using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class GraphDocumentViewModel : ObservableObject
{
    private readonly ISubMachineResolver? _resolver;

    public required string Name { get; init; }
    public string? GraphNamespace { get; init; }
    public int Version { get; init; } = 1;

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];
    public ObservableCollection<TransitionViewModel> Transitions { get; } = [];

    [ObservableProperty]
    private EditorMode _editorMode;

    [ObservableProperty]
    private NodeViewModel? _selectedNode;

    [ObservableProperty]
    private TransitionViewModel? _selectedTransition;

    partial void OnEditorModeChanged(EditorMode value)
    {
        foreach (var node in Nodes)
            node.RaiseDraggabilityChanged();
    }

    private GraphDocumentViewModel(ISubMachineResolver? resolver)
    {
        _resolver = resolver;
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

    public IReadOnlyList<GraphDiagnostic> Diagnostics => Validate().Diagnostics;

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

            target.InputPort ??= new PortViewModel
            {
                NodeId = target.Id,
                Name = "In",
                IsInput = true,
            };
            if (!target.AllPorts.Contains(target.InputPort))
                target.AllPorts.Add(target.InputPort);

            Transitions.Add(new TransitionViewModel
            {
                SourcePort = outputPort,
                TargetPort = target.InputPort,
                PortName = transition.Port,
                SemanticTone = SemanticToneExtensions.FromPortName(transition.Port),
            });
        }

        foreach (var node in Nodes)
        {
            if (node.InputPort is not null)
                node.InputPort.IsConnected = definition.HasIncoming(node.Id);

            var multiExit = node.IsDecision || node.OutputPorts.Count > 1;
            foreach (var port in node.OutputPorts)
            {
                port.IsConnected = Transitions.Any(t => ReferenceEquals(t.SourcePort, port));
                port.ShowNameLabel = multiExit
                    || (port.Name.Length > 0 && !string.Equals(port.Name, "Next", StringComparison.Ordinal));
            }

            UpdatePortAnchors(node);
        }
    }

    private PortViewModel AddOutputPort(NodeViewModel node, string name)
    {
        var port = new PortViewModel { NodeId = node.Id, Name = name, IsInput = false };
        node.OutputPorts.Add(port);
        node.AllPorts.Add(port);
        return port;
    }

    private void UpdatePortAnchors(NodeViewModel node)
    {
        if (node.InputPort is { } input)
        {
            input.OffsetX = 0;
            input.OffsetY = node.NodeHeight / 2;
            input.Anchor = node.Location + new Vector(input.OffsetX, input.OffsetY);
        }

        var count = node.OutputPorts.Count;
        var startY = node.NodeHeight / 2 - (count - 1) * NodeLayout.PortSpacing / 2;
        for (var i = 0; i < count; i++)
        {
            var port = node.OutputPorts[i];
            port.OffsetX = node.NodeWidth;
            port.OffsetY = startY + i * NodeLayout.PortSpacing;
            port.Anchor = node.Location + new Vector(port.OffsetX, port.OffsetY);
        }
    }

    internal static string NormalizePort(string? port) =>
        string.IsNullOrWhiteSpace(port) ? "Next" : port;
}