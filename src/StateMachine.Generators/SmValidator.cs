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
    public const string GraphWarning = "SMG011";
}

internal enum SmDiagnosticSeverity
{
    Error,
    Warning,
}

internal sealed record SmDiagnostic(
    string Code,
    string Message,
    string? NodeId = null,
    int? TransitionIndex = null,
    SmDiagnosticSeverity Severity = SmDiagnosticSeverity.Error,
    bool IsNamespaceError = false,
    bool IsIdentifierError = false);

internal sealed class SmValidationResult
{
    public SmValidationResult(IReadOnlyList<SmDiagnostic> diagnostics) => Diagnostics = diagnostics;

    public IReadOnlyList<SmDiagnostic> Diagnostics { get; }

    public bool IsValid => Diagnostics.All(d => d.Severity != SmDiagnosticSeverity.Error);

    public static readonly SmValidationResult Valid = new([]);
}

internal static class SmValidator
{
    public static SmValidationResult Validate(SmMachine machine, Func<string, SmMachine?> resolver)
    {
        var sharedResolver = new Func<string, SharedMachine?>(name =>
            resolver(name) is { } target ? ToShared(target) : null);

        var raw = GraphValidationRules.Validate(
            ToShared(machine),
            sharedResolver,
            validateNamespace: true,
            unresolvedSubMachineIsWarning: true);

        var diagnostics = new List<SmDiagnostic>(raw.Count);
        foreach (var item in raw)
        {
            diagnostics.Add(new SmDiagnostic(
                MapCode(item.Issue),
                item.Message,
                item.NodeId,
                item.TransitionIndex,
                item.Severity == SharedSeverity.Warning
                    ? SmDiagnosticSeverity.Warning
                    : SmDiagnosticSeverity.Error,
                IsNamespaceError: item.Issue == SharedIssue.InvalidNamespace,
                IsIdentifierError: item.Issue == SharedIssue.InvalidIdentifier));
        }

        return new SmValidationResult(diagnostics);
    }

    public static bool IsValidIdentifier(string name) =>
        GraphValidationRules.IsValidIdentifier(name);

    public static bool IsValidNamespace(string ns) =>
        GraphValidationRules.IsValidNamespace(ns);

    public static string NormalizePort(string? port) =>
        GraphValidationRules.NormalizePort(port);

    private static SharedMachine ToShared(SmMachine machine) =>
        new(
            machine.Name,
            machine.Namespace,
            machine.Nodes.Select(n => new SharedNode(
                n.Id,
                MapKind(n.Kind),
                n.TimeoutMs,
                n.SubMachineRef,
                n.LinkTarget)).ToList(),
            machine.Transitions.Select((t, idx) => new SharedTransition(
                t.Source,
                t.Port,
                t.Target,
                idx)).ToList());

    private static SharedNodeKind MapKind(SmNodeKind kind) => kind switch
    {
        SmNodeKind.Start => SharedNodeKind.Start,
        SmNodeKind.Stop => SharedNodeKind.Stop,
        SmNodeKind.Step => SharedNodeKind.Step,
        SmNodeKind.Decision => SharedNodeKind.Decision,
        SmNodeKind.SubMachine => SharedNodeKind.SubMachine,
        SmNodeKind.Link => SharedNodeKind.Link,
        _ => SharedNodeKind.Step,
    };

    private static string MapCode(SharedIssue issue) => issue switch
    {
        SharedIssue.InvalidIdentifier or SharedIssue.InvalidNamespace => DiagnosticCodes.InvalidIdentifier,
        SharedIssue.DuplicateNodeId => DiagnosticCodes.DuplicateNodeId,
        SharedIssue.MissingStart or SharedIssue.DuplicateStart or SharedIssue.StartHasIncoming or SharedIssue.StartMissingExit or SharedIssue.StartMultipleExits => DiagnosticCodes.StartViolation,
        SharedIssue.MissingStop or SharedIssue.StopHasOutgoing => DiagnosticCodes.StopViolation,
        SharedIssue.UnknownTransitionSource or SharedIssue.UnknownTransitionTarget => DiagnosticCodes.TransitionViolation,
        SharedIssue.DuplicatePort or SharedIssue.DecisionInsufficientExits => DiagnosticCodes.PortViolation,
        SharedIssue.InvalidTimeout or SharedIssue.LinkHasOutgoing or SharedIssue.LinkMissingTarget or SharedIssue.LinkUnknownTarget or SharedIssue.OrphanLink => DiagnosticCodes.LinkAndTimeoutViolation,
        SharedIssue.MissingSubMachineRef or SharedIssue.UnresolvedSubMachine or SharedIssue.SubMachineCycle => DiagnosticCodes.SubMachineViolation,
        SharedIssue.UnreachableNode or SharedIssue.DeadEndNode or SharedIssue.LinkCycle => DiagnosticCodes.GraphWarning,
        _ => DiagnosticCodes.InvalidJson,
    };
}