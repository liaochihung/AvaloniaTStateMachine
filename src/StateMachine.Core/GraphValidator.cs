namespace StateMachine.Core;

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
    LinkMissingTarget,
    LinkUnknownTarget,
    OrphanLink,
    MissingSubMachineRef,
    UnresolvedSubMachine,
    SubMachineCycle,
    InvalidJson,
}

public sealed record GraphDiagnostic(
    GraphIssue Issue,
    string Message,
    string? NodeId = null,
    int? TransitionIndex = null);

public sealed record GraphValidationResult(
    IReadOnlyList<GraphDiagnostic> Diagnostics)
{
    public bool IsValid => Diagnostics.Count == 0;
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
        var diagnostics = new List<GraphDiagnostic>();

        var starts = definition.Nodes.Where(n => n.Kind == NodeKind.Start).ToList();
        var stops = definition.Nodes.Where(n => n.Kind == NodeKind.Stop).ToList();

        foreach (var node in definition.Nodes)
            if (string.IsNullOrWhiteSpace(node.Id))
                diagnostics.Add(new GraphDiagnostic(GraphIssue.InvalidNodeId, "節點 Id 不可為空或空白。", node.Id));

        foreach (var group in definition.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.DuplicateNodeId, $"節點 Id '{group.Key}' 重複出現。", group.Key));

        if (starts.Count == 0)
            diagnostics.Add(new GraphDiagnostic(GraphIssue.MissingStart, "狀態機缺少 Start 節點。"));
        foreach (var extra in starts.Skip(1))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.DuplicateStart, $"狀態機只能有一個 Start 節點（發現多餘的 '{extra.Id}'）。", extra.Id));

        if (stops.Count == 0)
            diagnostics.Add(new GraphDiagnostic(GraphIssue.MissingStop, "狀態機缺少 Stop 節點。"));

        foreach (var start in starts)
            if (definition.HasIncoming(start.Id))
                diagnostics.Add(new GraphDiagnostic(GraphIssue.StartHasIncoming, "Start 節點不可有任何入線。", start.Id));

        foreach (var stop in stops)
            if (definition.Outgoing(stop.Id).Count > 0)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.StopHasOutgoing, "Stop 節點不可有出口 Transition。", stop.Id));

        for (var i = 0; i < definition.Transitions.Count; i++)
        {
            var t = definition.Transitions[i];

            if (definition.NodeById(t.Source) is null)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.UnknownTransitionSource, $"Transition 來源節點 '{t.Source}' 不存在。", t.Source, i));

            if (definition.NodeById(t.Target) is null)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.UnknownTransitionTarget, $"Transition 目標節點 '{t.Target}' 不存在。", t.Target, i));
        }

        foreach (var node in definition.Nodes)
        {
            var outgoing = definition.Outgoing(node.Id);

            foreach (var portGroup in outgoing
                         .Where(t => t.Port is not null)
                         .GroupBy(t => t.Port!, StringComparer.Ordinal)
                         .Where(g => g.Count() > 1))
                diagnostics.Add(new GraphDiagnostic(GraphIssue.DuplicatePort, $"節點 '{node.Id}' 的出口 '{portGroup.Key}' 重複。", node.Id));

            if (node.Kind == NodeKind.Decision && outgoing.Count < 2)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.DecisionInsufficientExits, $"Decision 節點 '{node.Id}' 必須至少有 2 個出口。", node.Id));

            if (node.Kind == NodeKind.Link)
            {
                if (!definition.HasIncoming(node.Id))
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.OrphanLink, $"Link 節點 '{node.Id}' 沒有任何入線（孤立 Link）。", node.Id));

                if (string.IsNullOrWhiteSpace(node.LinkTarget))
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.LinkMissingTarget, $"Link 節點 '{node.Id}' 缺少 LinkTarget。", node.Id));
                else if (definition.NodeById(node.LinkTarget) is null)
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.LinkUnknownTarget, $"Link 節點 '{node.Id}' 的 LinkTarget '{node.LinkTarget}' 不存在。", node.Id));
            }

            if (node.Kind == NodeKind.SubMachine)
            {
                if (string.IsNullOrWhiteSpace(node.SubMachineRef))
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.MissingSubMachineRef, $"SubMachine 節點 '{node.Id}' 缺少子狀態機參照。", node.Id));
                else if (resolver is not null && resolver.Resolve(node.SubMachineRef) is null)
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.UnresolvedSubMachine, $"SubMachine 節點 '{node.Id}' 無法解析子狀態機 '{node.SubMachineRef}'。", node.Id));
            }
        }

        if (resolver is not null && HasSubMachineCycle(definition, resolver))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.SubMachineCycle, $"偵測到循環 SubMachine 參照（起點 '{definition.Name}'）。", null));

        return new GraphValidationResult(diagnostics);
    }

    private static bool HasSubMachineCycle(StateMachineDefinition definition, ISubMachineResolver resolver)
    {
        var onPath = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in definition.Nodes.Where(n => n.Kind == NodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
            if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                return true;
        return false;
    }

    private static bool ReachesSubMachine(string name, HashSet<string> onPath, ISubMachineResolver resolver)
    {
        if (!onPath.Add(name))
            return true;

        if (resolver.Resolve(name) is { } child)
            foreach (var node in child.Nodes.Where(n => n.Kind == NodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
                if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                    return true;

        onPath.Remove(name);
        return false;
    }
}