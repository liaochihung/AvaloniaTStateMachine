using StateMachine.Core;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed record StartCommandMsg;

internal sealed record PauseCommandMsg;

internal sealed record ResumeCommandMsg;

internal sealed record StepOnceCommandMsg;

internal sealed record StopCommandMsg;

internal sealed record ResetCommandMsg;

internal sealed record SetModeCommandMsg(SystemMode Mode);

internal sealed record EmergencyStopCommandMsg(string Reason);

internal sealed record GetSnapshotMsg;

internal sealed record RaiseAlarmInternalMsg(
    string Source,
    string Code,
    string Message,
    AlarmSeverity Severity);

internal sealed record AcknowledgeAlarmInternalMsg(Guid AlarmId);

internal sealed record AcknowledgeAllAlarmsInternalMsg;

internal sealed record ClearAlarmInternalMsg(Guid AlarmId);

internal sealed record ClearAcknowledgedAlarmsForSourcesMsg(IReadOnlySet<string> Sources);

internal sealed record GetAlarmSnapshotMsg;

internal sealed record AlarmOperationResultMsg(
    CommandResult Result,
    AlarmRecord? Alarm,
    IReadOnlyList<AlarmRecord> ChangedAlarms,
    AlarmBookSnapshot Snapshot);

internal sealed record ControlCycleObservedMsg(
    IReadOnlyList<StationTransitionInfo> Transitions,
    bool AllCompleted);

internal sealed record SafetyAbortedObservedMsg(
    InterruptSignal Signal,
    DateTimeOffset Timestamp);

internal sealed record PublishSupervisoryEventMsg(SupervisoryEvent Event);

internal sealed record FlushBarrierMsg(TaskCompletionSource Completion);
