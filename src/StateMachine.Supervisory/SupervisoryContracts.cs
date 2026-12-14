using StateMachine.Core;

namespace StateMachine.Supervisory;

public enum SystemState : byte
{
    Standby = 0,
    Running,
    Paused,
    Completed,
    Faulted,
    EmergencyStopped,
}

public enum SystemMode : byte
{
    Auto = 0,
    Manual,
    Maintenance,
}

public enum FaultPolicy : byte
{
    AbortOtherStations = 0,
    PauseOtherStations,
    ContinueOtherStations,
}

public enum AlarmSeverity : byte
{
    Info = 0,
    Warning,
    Error,
    Critical,
}

public enum AlarmState : byte
{
    ActiveUnacknowledged = 0,
    ActiveAcknowledged,
    ClearedUnacknowledged,
    Cleared,
}

public readonly record struct CommandResult(
    bool IsAccepted,
    string? RejectionCode = null,
    string? Message = null)
{
    public static CommandResult Accepted { get; } = new(true);

    public static CommandResult Rejected(string rejectionCode, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rejectionCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(false, rejectionCode, message);
    }
}

public readonly record struct CommandAvailability(bool IsAllowed, string? Reason = null)
{
    public static CommandAvailability Allowed { get; } = new(true);

    public static CommandAvailability Blocked(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(false, reason);
    }
}

public sealed record SupervisoryCapabilities(
    CommandAvailability Start,
    CommandAvailability Pause,
    CommandAvailability Resume,
    CommandAvailability StepOnce,
    CommandAvailability Stop,
    CommandAvailability Reset,
    CommandAvailability SetMode,
    CommandAvailability EmergencyStop);

public sealed record AlarmRecord(
    Guid AlarmId,
    string Source,
    string Code,
    string Message,
    AlarmSeverity Severity,
    AlarmState State,
    DateTimeOffset FirstOccurredAt,
    DateTimeOffset LastOccurredAt,
    int OccurrenceCount,
    DateTimeOffset? AcknowledgedAt = null,
    DateTimeOffset? ClearedAt = null);

public sealed record SupervisorySnapshot(
    SystemState State,
    SystemMode Mode,
    IReadOnlyList<AlarmRecord> ActiveAlarms,
    IReadOnlyList<AlarmRecord> AlarmHistory,
    long DroppedEventCount,
    SystemRuntimeSnapshot? ControlSnapshot,
    DateTimeOffset Timestamp,
    SupervisoryCapabilities Capabilities);

public abstract record SupervisoryEvent(DateTimeOffset Timestamp)
{
    public sealed record SystemStateChanged(
        SystemState PreviousState,
        SystemState CurrentState,
        string? Reason,
        DateTimeOffset Timestamp) : SupervisoryEvent(Timestamp);

    public sealed record SystemModeChanged(
        SystemMode PreviousMode,
        SystemMode CurrentMode,
        DateTimeOffset Timestamp) : SupervisoryEvent(Timestamp);

    public sealed record StationStateChanged(
        string StationName,
        MachineRunState PreviousState,
        MachineRunState CurrentState,
        string? FaultCode,
        string? FaultMessage,
        DateTimeOffset Timestamp) : SupervisoryEvent(Timestamp);

    public sealed record AlarmChanged(
        AlarmRecord Alarm,
        DateTimeOffset Timestamp) : SupervisoryEvent(Timestamp);

    public sealed record CustomTelemetryEvent(
        string Source,
        string EventName,
        object? Payload,
        DateTimeOffset Timestamp) : SupervisoryEvent(Timestamp);
}
