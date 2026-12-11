namespace StateMachine.Core;

public sealed record TransitionRecord(
    string FromNodeId,
    string? Port,
    string ToNodeId,
    DateTimeOffset Timestamp);

public sealed record MachineRuntimeSnapshot(
    string MachineName,
    MachineRunState State,
    string? CurrentNodeId,
    TimeSpan? StepElapsed,
    string? FinalOutcome,
    string? FaultCode,
    string? FaultMessage,
    string? AbortReason,
    IReadOnlyList<TransitionRecord> History,
    MachineRuntimeSnapshot? ActiveSubMachine = null);