namespace StateMachine.Core;

public enum GraphDiagnosticSeverity
{
    Error,
    Warning,
}

public enum GraphIssue
{
    InvalidNodeId,
    DuplicateNodeId,
    MissingStart,
    DuplicateStart,
    StartHasIncoming,
    MissingStop,
    StopHasOutgoing,
    UnknownTransitionSource,
    UnknownTransitionTarget,
    DuplicatePort,
    DecisionInsufficientExits,
    StartMissingExit,
    StartMultipleExits,
    LinkHasOutgoing,
    InvalidTimeout,
    LinkMissingTarget,
    LinkUnknownTarget,
    OrphanLink,
    MissingSubMachineRef,
    UnresolvedSubMachine,
    SubMachineCycle,
    InvalidJson,
    UnreachableNode,
    DeadEndNode,
    LinkCycle,
}

public sealed record GraphDiagnostic(
    GraphIssue Issue,
    string Message,
    string? NodeId = null,
    int? TransitionIndex = null,
    GraphDiagnosticSeverity Severity = GraphDiagnosticSeverity.Error);

public sealed record GraphValidationResult(
    IReadOnlyList<GraphDiagnostic> Diagnostics)
{
    public bool IsValid => Diagnostics.All(d => d.Severity != GraphDiagnosticSeverity.Error);

    public bool HasWarnings => Diagnostics.Any(d => d.Severity == GraphDiagnosticSeverity.Warning);
}

public interface ISubMachineResolver
{
    StateMachineDefinition? Resolve(string name);
}

public sealed class GraphValidator
{
    public static GraphValidationResult Validate(StateMachineDefinition definition) =>
        Validate(definition, resolver: null);

    public static GraphValidationResult Validate(
        StateMachineDefinition definition,
        ISubMachineResolver? resolver)
    {
        var sharedResolver = resolver is null
            ? null
            : new Func<string, SharedMachine?>(name =>
                resolver.Resolve(name) is { } target ? ToShared(target) : null);

        var raw = GraphValidationRules.Validate(
            ToShared(definition),
            sharedResolver,
            validateNamespace: false,
            unresolvedSubMachineIsWarning: false);

        var diagnostics = new List<GraphDiagnostic>(raw.Count);
        foreach (var item in raw)
        {
            diagnostics.Add(new GraphDiagnostic(
                MapIssue(item.Issue),
                item.Message,
                item.NodeId,
                item.TransitionIndex,
                item.Severity == SharedSeverity.Warning
                    ? GraphDiagnosticSeverity.Warning
                    : GraphDiagnosticSeverity.Error));
        }

        return new GraphValidationResult(diagnostics);
    }

    public static bool IsValidIdentifier(string name) =>
        GraphValidationRules.IsValidIdentifier(name);

    private static SharedMachine ToShared(StateMachineDefinition definition) =>
        new(
            definition.Name,
            definition.Namespace,
            definition.Nodes.Select(n => new SharedNode(
                n.Id,
                MapKind(n.Kind),
                n.TimeoutMs,
                n.SubMachineRef,
                n.LinkTarget)).ToList(),
            definition.Transitions.Select((t, idx) => new SharedTransition(
                t.Source,
                t.Port,
                t.Target,
                idx)).ToList());

    private static SharedNodeKind MapKind(NodeKind kind) => kind switch
    {
        NodeKind.Start => SharedNodeKind.Start,
        NodeKind.Stop => SharedNodeKind.Stop,
        NodeKind.Step => SharedNodeKind.Step,
        NodeKind.Decision => SharedNodeKind.Decision,
        NodeKind.SubMachine => SharedNodeKind.SubMachine,
        NodeKind.Link => SharedNodeKind.Link,
        _ => SharedNodeKind.Step,
    };

    private static GraphIssue MapIssue(SharedIssue issue) => issue switch
    {
        SharedIssue.InvalidIdentifier => GraphIssue.InvalidNodeId,
        SharedIssue.InvalidNamespace => GraphIssue.InvalidNodeId,
        SharedIssue.DuplicateNodeId => GraphIssue.DuplicateNodeId,
        SharedIssue.MissingStart => GraphIssue.MissingStart,
        SharedIssue.DuplicateStart => GraphIssue.DuplicateStart,
        SharedIssue.StartHasIncoming => GraphIssue.StartHasIncoming,
        SharedIssue.MissingStop => GraphIssue.MissingStop,
        SharedIssue.StopHasOutgoing => GraphIssue.StopHasOutgoing,
        SharedIssue.UnknownTransitionSource => GraphIssue.UnknownTransitionSource,
        SharedIssue.UnknownTransitionTarget => GraphIssue.UnknownTransitionTarget,
        SharedIssue.DuplicatePort => GraphIssue.DuplicatePort,
        SharedIssue.DecisionInsufficientExits => GraphIssue.DecisionInsufficientExits,
        SharedIssue.StartMissingExit => GraphIssue.StartMissingExit,
        SharedIssue.StartMultipleExits => GraphIssue.StartMultipleExits,
        SharedIssue.LinkHasOutgoing => GraphIssue.LinkHasOutgoing,
        SharedIssue.InvalidTimeout => GraphIssue.InvalidTimeout,
        SharedIssue.LinkMissingTarget => GraphIssue.LinkMissingTarget,
        SharedIssue.LinkUnknownTarget => GraphIssue.LinkUnknownTarget,
        SharedIssue.OrphanLink => GraphIssue.OrphanLink,
        SharedIssue.MissingSubMachineRef => GraphIssue.MissingSubMachineRef,
        SharedIssue.UnresolvedSubMachine => GraphIssue.UnresolvedSubMachine,
        SharedIssue.SubMachineCycle => GraphIssue.SubMachineCycle,
        SharedIssue.UnreachableNode => GraphIssue.UnreachableNode,
        SharedIssue.DeadEndNode => GraphIssue.DeadEndNode,
        SharedIssue.LinkCycle => GraphIssue.LinkCycle,
        _ => GraphIssue.InvalidJson,
    };
}