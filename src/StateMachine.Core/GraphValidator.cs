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
    private static readonly HashSet<string> CSharpReservedWords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class",
        "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event",
        "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
        "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new",
        "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static",
        "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
        "unchecked", "unsafe", "ushort", "using", "virtual", "volatile", "while",
    };

    private const string DefaultPort = "Next";

    public static GraphValidationResult Validate(StateMachineDefinition definition) =>
        Validate(definition, resolver: null);

    public static GraphValidationResult Validate(
        StateMachineDefinition definition,
        ISubMachineResolver? resolver)
    {
        var diagnostics = new List<GraphDiagnostic>();

        if (!IsValidIdentifier(definition.Name))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.InvalidNodeId, $"狀態機名稱 '{definition.Name}' 不是合法的 C# 識別字。"));

        var starts = definition.Nodes.Where(n => n.Kind == NodeKind.Start).ToList();
        var stops = definition.Nodes.Where(n => n.Kind == NodeKind.Stop).ToList();

        foreach (var node in definition.Nodes)
            if (!IsValidIdentifier(node.Id))
                diagnostics.Add(new GraphDiagnostic(GraphIssue.InvalidNodeId, $"節點 Id '{node.Id}' 不是合法的 C# 識別字（不可為保留字）。", node.Id));

        foreach (var group in definition.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.DuplicateNodeId, $"節點 Id '{group.Key}' 重複出現。", group.Key));

        if (starts.Count == 0)
            diagnostics.Add(new GraphDiagnostic(GraphIssue.MissingStart, "狀態機缺少 Start 節點。"));
        foreach (var extra in starts.Skip(1))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.DuplicateStart, $"狀態機只能有一個 Start 節點（發現多餘的 '{extra.Id}'）。", extra.Id));

        if (stops.Count == 0)
            diagnostics.Add(new GraphDiagnostic(GraphIssue.MissingStop, "狀態機缺少 Stop 節點。"));

        foreach (var start in starts)
        {
            if (definition.HasIncoming(start.Id))
                diagnostics.Add(new GraphDiagnostic(GraphIssue.StartHasIncoming, "Start 節點不可有任何入線。", start.Id));

            var exitCount = definition.Outgoing(start.Id).Count;
            if (exitCount == 0)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.StartMissingExit, $"Start 節點 '{start.Id}' 必須剛好有 1 條出口，但目前沒有。", start.Id));
            else if (exitCount > 1)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.StartMultipleExits, $"Start 節點 '{start.Id}' 必須剛好有 1 條出口，但目前有 {exitCount} 條。", start.Id));
        }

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

        var referencedLinkTargets = new HashSet<string>(
            definition.Nodes
                .Where(n => n.Kind == NodeKind.Link && !string.IsNullOrWhiteSpace(n.LinkTarget))
                .Select(n => n.LinkTarget!),
            StringComparer.Ordinal);

        foreach (var node in definition.Nodes)
        {
            var outgoing = definition.Outgoing(node.Id);

            foreach (var portGroup in outgoing
                         .GroupBy(t => NormalizePort(t.Port), StringComparer.Ordinal)
                         .Where(g => g.Count() > 1))
                diagnostics.Add(new GraphDiagnostic(GraphIssue.DuplicatePort, $"節點 '{node.Id}' 的出口 '{portGroup.Key}' 重複。", node.Id));

            if (node.TimeoutMs is <= 0)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.InvalidTimeout, $"節點 '{node.Id}' 的 TimeoutMs 必須為正整數。", node.Id));

            if (node.Kind == NodeKind.Decision && outgoing.Count < 2)
                diagnostics.Add(new GraphDiagnostic(GraphIssue.DecisionInsufficientExits, $"Decision 節點 '{node.Id}' 必須至少有 2 個出口。", node.Id));

            if (node.Kind is NodeKind.Step or NodeKind.SubMachine && outgoing.Count == 0)
                diagnostics.Add(new GraphDiagnostic(
                    GraphIssue.DeadEndNode,
                    $"節點 '{node.Id}' 沒有任何出口 Transition（死路節點）。",
                    node.Id,
                    Severity: GraphDiagnosticSeverity.Warning));

            if (node.Kind == NodeKind.Link)
            {
                if (!definition.HasIncoming(node.Id) && !referencedLinkTargets.Contains(node.Id))
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.OrphanLink, $"Link 節點 '{node.Id}' 沒有任何入線（孤立 Link）。", node.Id));

                if (definition.Outgoing(node.Id).Count > 0)
                    diagnostics.Add(new GraphDiagnostic(GraphIssue.LinkHasOutgoing, $"Link 節點 '{node.Id}' 不可有出口 Transition（僅能透過 LinkTarget 跳轉）。", node.Id));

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

        if (HasSubMachineCycle(definition, resolver))
            diagnostics.Add(new GraphDiagnostic(GraphIssue.SubMachineCycle, $"偵測到循環 SubMachine 參照（起點 '{definition.Name}'）。", null));

        if (starts.Count == 1)
        {
            var reachable = CollectReachableNodes(definition, starts[0].Id);
            foreach (var node in definition.Nodes)
            {
                if (!reachable.Contains(node.Id))
                {
                    diagnostics.Add(new GraphDiagnostic(
                        GraphIssue.UnreachableNode,
                        $"節點 '{node.Id}' 從 Start 無法到達。",
                        node.Id,
                        Severity: GraphDiagnosticSeverity.Warning));
                }
            }
        }

        DetectLinkCycles(definition, diagnostics);

        return new GraphValidationResult(diagnostics);
    }

    private static HashSet<string> CollectReachableNodes(StateMachineDefinition definition, string startId)
    {
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        reachable.Add(startId);
        queue.Enqueue(startId);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            var node = definition.NodeById(id);
            if (node is null)
                continue;

            foreach (var transition in definition.Outgoing(id))
            {
                if (definition.NodeById(transition.Target) is not null && reachable.Add(transition.Target))
                    queue.Enqueue(transition.Target);
            }

            if (node.Kind == NodeKind.Link
                && !string.IsNullOrWhiteSpace(node.LinkTarget)
                && definition.NodeById(node.LinkTarget) is not null
                && reachable.Add(node.LinkTarget))
            {
                queue.Enqueue(node.LinkTarget);
            }
        }

        return reachable;
    }

    private static void DetectLinkCycles(StateMachineDefinition definition, List<GraphDiagnostic> diagnostics)
    {
        var links = new Dictionary<string, NodeDefinition>(StringComparer.Ordinal);
        foreach (var node in definition.Nodes)
        {
            if (node.Kind == NodeKind.Link)
                links.TryAdd(node.Id, node);
        }

        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in links.Values)
        {
            if (reported.Contains(link.Id))
                continue;

            var onPath = new HashSet<string>(StringComparer.Ordinal);
            var cursor = link;
            while (cursor is not null && !string.IsNullOrWhiteSpace(cursor.LinkTarget))
            {
                if (!onPath.Add(cursor.Id))
                {
                    if (reported.Add(cursor.Id))
                    {
                        diagnostics.Add(new GraphDiagnostic(
                            GraphIssue.LinkCycle,
                            $"偵測到 Link 節點 '{cursor.Id}' 構成靜態跳轉環路。",
                            cursor.Id,
                            Severity: GraphDiagnosticSeverity.Warning));
                    }
                    break;
                }

                cursor = links.TryGetValue(cursor.LinkTarget!, out var next) ? next : null;
            }
        }
    }

    private static string NormalizePort(string? port) =>
        string.IsNullOrWhiteSpace(port) ? DefaultPort : port;

    public static bool IsValidIdentifier(string name) =>
        !string.IsNullOrEmpty(name)
        && (char.IsLetter(name[0]) || name[0] == '_')
        && name.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_')
        && !CSharpReservedWords.Contains(name);

    private static bool HasSubMachineCycle(StateMachineDefinition definition, ISubMachineResolver? resolver)
    {
        var onPath = new HashSet<string>(StringComparer.Ordinal) { definition.Name };
        foreach (var node in definition.Nodes.Where(n => n.Kind == NodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
            if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                return true;
        return false;
    }

    private static bool ReachesSubMachine(string name, HashSet<string> onPath, ISubMachineResolver? resolver)
    {
        if (!onPath.Add(name))
            return true;

        if (resolver?.Resolve(name) is { } child)
            foreach (var node in child.Nodes.Where(n => n.Kind == NodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
                if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                    return true;

        onPath.Remove(name);
        return false;
    }
}