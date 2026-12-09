using System;
using System.Collections.Generic;
using System.Linq;

namespace StateMachine.Generators;

internal static class DiagnosticCodes
{
    public const string InvalidJson = "SMG001";
    public const string InvalidIdentifier = "SMG002";
    public const string DuplicateNodeId = "SMG003";
    public const string StartViolation = "SMG004";
    public const string StopViolation = "SMG005";
    public const string TransitionViolation = "SMG006";
    public const string PortViolation = "SMG007";
    public const string LinkAndTimeoutViolation = "SMG008";
    public const string SubMachineViolation = "SMG009";
    public const string DuplicateMachineName = "SMG010";
}

internal sealed record SmDiagnostic(
    string Code,
    string Message,
    string? NodeId = null);

internal sealed class SmValidationResult
{
    public SmValidationResult(IReadOnlyList<SmDiagnostic> diagnostics) => Diagnostics = diagnostics;

    public IReadOnlyList<SmDiagnostic> Diagnostics { get; }

    public bool IsValid => Diagnostics.Count == 0;

    public static readonly SmValidationResult Valid = new([]);
}

internal static class SmValidator
{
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

    private const string DefaultPort = "Next";

    public static SmValidationResult Validate(SmMachine machine, Func<string, SmMachine?> resolver)
    {
        var diagnostics = new List<SmDiagnostic>();

        if (!IsValidIdentifier(machine.Name))
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.InvalidIdentifier, $"狀態機名稱 '{machine.Name}' 不是合法的 C# 識別字。"));

        if (machine.Namespace is not null && !IsValidNamespace(machine.Namespace))
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.InvalidIdentifier, $"命名空間 '{machine.Namespace}' 不是合法的 C# 命名空間（各區段必須為合法識別字）。"));

        var starts = machine.Nodes.Where(n => n.Kind == SmNodeKind.Start).ToList();
        var stops = machine.Nodes.Where(n => n.Kind == SmNodeKind.Stop).ToList();

        foreach (var node in machine.Nodes)
            if (!IsValidIdentifier(node.Id))
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.InvalidIdentifier, $"節點 Id '{node.Id}' 不是合法的 C# 識別字（不可為保留字）。", node.Id));

        foreach (var group in machine.Nodes.GroupBy(n => n.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.DuplicateNodeId, $"節點 Id '{group.Key}' 重複出現。", group.Key));

        if (starts.Count == 0)
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StartViolation, "狀態機缺少 Start 節點。"));
        foreach (var extra in starts.Skip(1))
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StartViolation, $"狀態機只能有一個 Start 節點（發現多餘的 '{extra.Id}'）。", extra.Id));

        if (stops.Count == 0)
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StopViolation, "狀態機缺少 Stop 節點。"));

        foreach (var start in starts)
        {
            if (HasIncoming(machine, start.Id))
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StartViolation, "Start 節點不可有任何入線。", start.Id));

            var exitCount = Outgoing(machine, start.Id).Count;
            if (exitCount == 0)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StartViolation, $"Start 節點 '{start.Id}' 必須剛好有 1 條出口，但目前沒有。", start.Id));
            else if (exitCount > 1)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StartViolation, $"Start 節點 '{start.Id}' 必須剛好有 1 條出口，但目前有 {exitCount} 條。", start.Id));
        }

        foreach (var stop in stops)
            if (Outgoing(machine, stop.Id).Count > 0)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.StopViolation, "Stop 節點不可有出口 Transition。", stop.Id));

        foreach (var t in machine.Transitions)
        {
            if (NodeById(machine, t.Source) is null)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.TransitionViolation, $"Transition 來源節點 '{t.Source}' 不存在。", t.Source));

            if (NodeById(machine, t.Target) is null)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.TransitionViolation, $"Transition 目標節點 '{t.Target}' 不存在。", t.Target));
        }

        var referencedLinkTargets = new HashSet<string>(
            machine.Nodes
                .Where(n => n.Kind == SmNodeKind.Link && !string.IsNullOrWhiteSpace(n.LinkTarget))
                .Select(n => n.LinkTarget!),
            StringComparer.Ordinal);

        foreach (var node in machine.Nodes)
        {
            var outgoing = Outgoing(machine, node.Id);

            foreach (var portGroup in outgoing
                         .GroupBy(t => NormalizePort(t.Port), StringComparer.Ordinal)
                         .Where(g => g.Count() > 1))
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.PortViolation, $"節點 '{node.Id}' 的出口 '{portGroup.Key}' 重複。", node.Id));

            if (node.TimeoutMs is <= 0)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.LinkAndTimeoutViolation, $"節點 '{node.Id}' 的 TimeoutMs 必須為正整數。", node.Id));

            if (node.Kind == SmNodeKind.Decision && outgoing.Count < 2)
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.PortViolation, $"Decision 節點 '{node.Id}' 必須至少有 2 個出口。", node.Id));

            if (node.Kind == SmNodeKind.Link)
            {
                if (!HasIncoming(machine, node.Id) && !referencedLinkTargets.Contains(node.Id))
                    diagnostics.Add(new SmDiagnostic(DiagnosticCodes.LinkAndTimeoutViolation, $"Link 節點 '{node.Id}' 沒有任何入線（孤立 Link）。", node.Id));

                if (outgoing.Count > 0)
                    diagnostics.Add(new SmDiagnostic(DiagnosticCodes.LinkAndTimeoutViolation, $"Link 節點 '{node.Id}' 不可有出口 Transition（僅能透過 LinkTarget 跳轉）。", node.Id));

                if (string.IsNullOrWhiteSpace(node.LinkTarget))
                    diagnostics.Add(new SmDiagnostic(DiagnosticCodes.LinkAndTimeoutViolation, $"Link 節點 '{node.Id}' 缺少 LinkTarget。", node.Id));
                else if (NodeById(machine, node.LinkTarget!) is null)
                    diagnostics.Add(new SmDiagnostic(DiagnosticCodes.LinkAndTimeoutViolation, $"Link 節點 '{node.Id}' 的 LinkTarget '{node.LinkTarget}' 不存在。", node.Id));
            }

            if (node.Kind == SmNodeKind.SubMachine && string.IsNullOrWhiteSpace(node.SubMachineRef))
                diagnostics.Add(new SmDiagnostic(DiagnosticCodes.SubMachineViolation, $"SubMachine 節點 '{node.Id}' 缺少子狀態機參照。", node.Id));
        }

        if (HasSubMachineCycle(machine, resolver))
            diagnostics.Add(new SmDiagnostic(DiagnosticCodes.SubMachineViolation, $"偵測到循環 SubMachine 參照（起點 '{machine.Name}'）。"));

        return new SmValidationResult(diagnostics);
    }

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

    private static SmNode? NodeById(SmMachine machine, string id) =>
        machine.Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    private static IReadOnlyList<SmTransition> Outgoing(SmMachine machine, string nodeId) =>
        machine.Transitions.Where(t => string.Equals(t.Source, nodeId, StringComparison.Ordinal)).ToList();

    private static bool HasIncoming(SmMachine machine, string nodeId) =>
        machine.Transitions.Any(t => string.Equals(t.Target, nodeId, StringComparison.Ordinal));

    private static bool HasSubMachineCycle(SmMachine machine, Func<string, SmMachine?> resolver)
    {
        var onPath = new HashSet<string>(StringComparer.Ordinal) { machine.Name };
        foreach (var node in machine.Nodes.Where(n => n.Kind == SmNodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
            if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                return true;
        return false;
    }

    private static bool ReachesSubMachine(string name, HashSet<string> onPath, Func<string, SmMachine?> resolver)
    {
        if (!onPath.Add(name))
            return true;

        if (resolver(name) is { } child)
            foreach (var node in child.Nodes.Where(n => n.Kind == SmNodeKind.SubMachine && !string.IsNullOrWhiteSpace(n.SubMachineRef)))
                if (ReachesSubMachine(node.SubMachineRef!, onPath, resolver))
                    return true;

        onPath.Remove(name);
        return false;
    }
}