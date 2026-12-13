using System;
using System.Collections.Generic;
using System.Linq;

#if STATEMACHINE_GENERATOR
namespace StateMachine.Generators;
#else
namespace StateMachine.Core;
#endif

internal enum SharedNodeKind
{
    Start,
    Stop,
    Step,
    Decision,
    SubMachine,
    Link,
}

internal enum SharedSeverity
{
    Error,
    Warning,
}

internal enum SharedIssue
{
    InvalidIdentifier,
    InvalidNamespace,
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
    UnreachableNode,
    DeadEndNode,
    LinkCycle,
}

internal sealed class SharedNode
{
    public SharedNode(string id, SharedNodeKind kind, int? timeoutMs, string? subMachineRef, string? linkTarget)
    {
        Id = id;
        Kind = kind;
        TimeoutMs = timeoutMs;
        SubMachineRef = subMachineRef;
        LinkTarget = linkTarget;
    }

    public string Id { get; }
    public SharedNodeKind Kind { get; }
    public int? TimeoutMs { get; }
    public string? SubMachineRef { get; }
    public string? LinkTarget { get; }
}

internal sealed class SharedTransition
{
    public SharedTransition(string source, string? port, string target, int index)
    {
        Source = source;
        Port = port;
        Target = target;
        Index = index;
    }

    public string Source { get; }
    public string? Port { get; }
    public string Target { get; }
    public int Index { get; }
}

internal sealed class SharedMachine
{
    public SharedMachine(
        string name,
        string? @namespace,
        IReadOnlyList<SharedNode> nodes,
        IReadOnlyList<SharedTransition> transitions)
    {
        Name = name;
        Namespace = @namespace;
        Nodes = nodes;
        Transitions = transitions;
    }

    public string Name { get; }
    public string? Namespace { get; }
    public IReadOnlyList<SharedNode> Nodes { get; }
    public IReadOnlyList<SharedTransition> Transitions { get; }
}

internal sealed class SharedDiagnostic
{
    public SharedDiagnostic(
        SharedIssue issue,
        SharedSeverity severity,
        string message,
        string? nodeId = null,
        int? transitionIndex = null)
    {
        Issue = issue;
        Severity = severity;
        Message = message;
        NodeId = nodeId;
        TransitionIndex = transitionIndex;
    }

    public SharedIssue Issue { get; }
    public SharedSeverity Severity { get; }
    public string Message { get; }
    public string? NodeId { get; }
    public int? TransitionIndex { get; }
}

internal static class GraphValidationRules
{
    private const string DefaultPort = "Next";

    private static readonly HashSet<string> ReservedWords = new(StringComparer.Ordinal)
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

    public static bool IsValidIdentifier(string name) =>
        !string.IsNullOrEmpty(name)
        && (char.IsLetter(name[0]) || name[0] == '_')
        && name.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_')
        && !ReservedWords.Contains(name);

    public static bool IsValidNamespace(string ns) =>
        !string.IsNullOrWhiteSpace(ns)
        && ns.Split('.').All(IsValidIdentifier);

    public static string NormalizePort(string? port) =>
        string.IsNullOrWhiteSpace(port) ? DefaultPort : port!;

    public static IReadOnlyList<SharedDiagnostic> Validate(
        SharedMachine machine,
        Func<string, SharedMachine?>? resolver,
        bool validateNamespace,
        bool unresolvedSubMachineIsWarning)
    {
        var diagnostics = new List<SharedDiagnostic>();

        if (!IsValidIdentifier(machine.Name))
            diagnostics.Add(new SharedDiagnostic(SharedIssue.InvalidIdentifier, SharedSeverity.Error, $"狀態機名稱 '{machine.Name}' 不是合法的 C# 識別字。"));

        if (validateNamespace && machine.Namespace is not null && !IsValidNamespace(machine.Namespace))
            diagnostics.Add(new SharedDiagnostic(SharedIssue.InvalidNamespace, SharedSeverity.Error, $"命名空間 '{machine.Namespace}' 不是合法的 C# 命名空間（各區段必須為合法識別字）。"));

        var starts = machine.Nodes.Where(n => n.Kind == SharedNodeKind.Start).ToList();
        var stops = machine.Nodes.Where(n => n.Kind == SharedNodeKind.Stop).ToList();

        foreach (var node in machine.Nodes)
        {
            if (!IsValidIdentifier(node.Id))
                diagnostics.Add(new SharedDiagnostic(SharedIssue.InvalidIdentifier, SharedSeverity.Error, $"節點 Id '{node.Id}' 不是合法的 C# 識別字（不可為保留字）。", node.Id));
        }

        foreach (var group in machine.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            diagnostics.Add(new SharedDiagnostic(SharedIssue.DuplicateNodeId, SharedSeverity.Error, $"節點 Id '{group.Key}' 重複出現。", group.Key));

        if (starts.Count == 0)
            diagnostics.Add(new SharedDiagnostic(SharedIssue.MissingStart, SharedSeverity.Error, "狀態機缺少 Start 節點。"));
        foreach (var extra in starts.Skip(1))
            diagnostics.Add(new SharedDiagnostic(SharedIssue.DuplicateStart, SharedSeverity.Error, $"狀態機只能有一個 Start 節點（發現多餘的 '{extra.Id}'）。", extra.Id));

        if (stops.Count == 0)
            diagnostics.Add(new SharedDiagnostic(SharedIssue.MissingStop, SharedSeverity.Error, "狀態機缺少 Stop 節點。"));

        foreach (var start in starts)
        {
            if (HasIncoming(machine, start.Id))
                diagnostics.Add(new SharedDiagnostic(SharedIssue.StartHasIncoming, SharedSeverity.Error, "Start 節點不可有任何入線。", start.Id));

            var exitCount = Outgoing(machine, start.Id).Count;
            if (exitCount == 0)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.StartMissingExit, SharedSeverity.Error, $"Start 節點 '{start.Id}' 必須剛好有 1 條出口，但目前沒有。", start.Id));
            else if (exitCount > 1)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.StartMultipleExits, SharedSeverity.Error, $"Start 節點 '{start.Id}' 必須剛好有 1 條出口，但目前有 {exitCount} 條。", start.Id));
        }

        foreach (var stop in stops)
        {
            if (Outgoing(machine, stop.Id).Count > 0)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.StopHasOutgoing, SharedSeverity.Error, "Stop 節點不可有出口 Transition。", stop.Id));
        }

        for (var i = 0; i < machine.Transitions.Count; i++)
        {
            var t = machine.Transitions[i];

            if (NodeById(machine, t.Source) is null)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.UnknownTransitionSource, SharedSeverity.Error, $"Transition 來源節點 '{t.Source}' 不存在。", t.Source, i));

            if (NodeById(machine, t.Target) is null)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.UnknownTransitionTarget, SharedSeverity.Error, $"Transition 目標節點 '{t.Target}' 不存在。", t.Target, i));
        }

        var referencedLinkTargets = new HashSet<string>(
            machine.Nodes
                .Where(n => n.Kind == SharedNodeKind.Link && !string.IsNullOrWhiteSpace(n.LinkTarget))
                .Select(n => n.LinkTarget!),
            StringComparer.Ordinal);

        foreach (var node in machine.Nodes)
        {
            var outgoing = Outgoing(machine, node.Id);

            foreach (var portGroup in outgoing
                         .GroupBy(t => NormalizePort(t.Port), StringComparer.Ordinal)
                         .Where(g => g.Count() > 1))
                diagnostics.Add(new SharedDiagnostic(SharedIssue.DuplicatePort, SharedSeverity.Error, $"節點 '{node.Id}' 的出口 '{portGroup.Key}' 重複。", node.Id));

            if (node.TimeoutMs is <= 0)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.InvalidTimeout, SharedSeverity.Error, $"節點 '{node.Id}' 的 TimeoutMs 必須為正整數。", node.Id));

            if (node.Kind == SharedNodeKind.Decision && outgoing.Count < 2)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.DecisionInsufficientExits, SharedSeverity.Error, $"Decision 節點 '{node.Id}' 必須至少有 2 個出口。", node.Id));

            if (node.Kind is SharedNodeKind.Step or SharedNodeKind.SubMachine && outgoing.Count == 0)
                diagnostics.Add(new SharedDiagnostic(SharedIssue.DeadEndNode, SharedSeverity.Warning, $"節點 '{node.Id}' 沒有任何出口 Transition（死路節點）。", node.Id));

            if (node.Kind == SharedNodeKind.Link)
            {
                if (!HasIncoming(machine, node.Id) && !referencedLinkTargets.Contains(node.Id))
                    diagnostics.Add(new SharedDiagnostic(SharedIssue.OrphanLink, SharedSeverity.Error, $"Link 節點 '{node.Id}' 沒有任何入線（孤立 Link）。", node.Id));

                if (outgoing.Count > 0)
                    diagnostics.Add(new SharedDiagnostic(SharedIssue.LinkHasOutgoing, SharedSeverity.Error, $"Link 節點 '{node.Id}' 不可有出口 Transition（僅能透過 LinkTarget 跳轉）。", node.Id));

                if (string.IsNullOrWhiteSpace(node.LinkTarget))
                    diagnostics.Add(new SharedDiagnostic(SharedIssue.LinkMissingTarget, SharedSeverity.Error, $"Link 節點 '{node.Id}' 缺少 LinkTarget。", node.Id));
                else if (NodeById(machine, node.LinkTarget!) is null)
                    diagnostics.Add(new SharedDiagnostic(SharedIssue.LinkUnknownTarget, SharedSeverity.Error, $"Link 節點 '{node.Id}' 的 LinkTarget '{node.LinkTarget}' 不存在。", node.Id));
            }

            if (node.Kind == SharedNodeKind.SubMachine)
            {
                if (string.IsNullOrWhiteSpace(node.SubMachineRef))
                {
                    diagnostics.Add(new SharedDiagnostic(SharedIssue.MissingSubMachineRef, SharedSeverity.Error, $"SubMachine 節點 '{node.Id}' 缺少子狀態機參照。", node.Id));
                }
                else if (resolver is not null && resolver(node.SubMachineRef!) is null)
                {
                    diagnostics.Add(new SharedDiagnostic(
                        SharedIssue.UnresolvedSubMachine,
                        unresolvedSubMachineIsWarning ? SharedSeverity.Warning : SharedSeverity.Error,
                        $"SubMachine 節點 '{node.Id}' 無法解析子狀態機 '{node.SubMachineRef}'。",
                        node.Id));
                }
            }
        }

        if (HasSubMachineCycle(machine, resolver))
            diagnostics.Add(new SharedDiagnostic(SharedIssue.SubMachineCycle, SharedSeverity.Error, $"偵測到循環 SubMachine 參照（起點 '{machine.Name}'）。"));

        if (starts.Count == 1)
        {
            var reachable = CollectReachableNodes(machine, starts[0].Id);
            foreach (var node in machine.Nodes)
            {
                if (!reachable.Contains(node.Id))
                    diagnostics.Add(new SharedDiagnostic(SharedIssue.UnreachableNode, SharedSeverity.Warning, $"節點 '{node.Id}' 從 Start 無法到達。", node.Id));
            }
        }

        DetectLinkCycles(machine, diagnostics);

        return diagnostics;
    }

    private static SharedNode? NodeById(SharedMachine machine, string id) =>
        machine.Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    private static IReadOnlyList<SharedTransition> Outgoing(SharedMachine machine, string nodeId) =>
        machine.Transitions.Where(t => string.Equals(t.Source, nodeId, StringComparison.Ordinal)).ToList();

    private static bool HasIncoming(SharedMachine machine, string nodeId) =>
        machine.Transitions.Any(t => string.Equals(t.Target, nodeId, StringComparison.Ordinal));

    private static bool HasSubMachineCycle(SharedMachine machine, Func<string, SharedMachine?>? resolver)
    {
        var onPath = new HashSet<string>(StringComparer.Ordinal) { machine.Name };
        foreach (var node in machine.Nodes.Where(n => n.Kind == SharedNodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
        {
            if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                return true;
        }
        return false;
    }

    private static bool ReachesSubMachine(string name, HashSet<string> onPath, Func<string, SharedMachine?>? resolver)
    {
        if (!onPath.Add(name))
            return true;

        if (resolver?.Invoke(name) is { } child)
        {
            foreach (var node in child.Nodes.Where(n => n.Kind == SharedNodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
            {
                if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                    return true;
            }
        }

        onPath.Remove(name);
        return false;
    }

    private static HashSet<string> CollectReachableNodes(SharedMachine machine, string startId)
    {
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        reachable.Add(startId);
        queue.Enqueue(startId);

        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            var node = NodeById(machine, id);
            if (node is null)
                continue;

            foreach (var transition in Outgoing(machine, id))
            {
                if (NodeById(machine, transition.Target) is not null && reachable.Add(transition.Target))
                    queue.Enqueue(transition.Target);
            }

            if (node.Kind == SharedNodeKind.Link
                && !string.IsNullOrWhiteSpace(node.LinkTarget)
                && NodeById(machine, node.LinkTarget!) is not null
                && reachable.Add(node.LinkTarget!))
            {
                queue.Enqueue(node.LinkTarget!);
            }
        }

        return reachable;
    }

    private static void DetectLinkCycles(SharedMachine machine, List<SharedDiagnostic> diagnostics)
    {
        var links = new Dictionary<string, SharedNode>(StringComparer.Ordinal);
        foreach (var node in machine.Nodes)
        {
            if (node.Kind == SharedNodeKind.Link && !links.ContainsKey(node.Id))
                links[node.Id] = node;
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
                        diagnostics.Add(new SharedDiagnostic(
                            SharedIssue.LinkCycle,
                            SharedSeverity.Warning,
                            $"偵測到 Link 節點 '{cursor.Id}' 構成靜態跳轉環路。",
                            cursor.Id));
                    }
                    break;
                }

                cursor = links.TryGetValue(cursor.LinkTarget!, out var next) ? next : null;
            }
        }
    }
}
