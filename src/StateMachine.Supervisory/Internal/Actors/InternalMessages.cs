namespace StateMachine.Supervisory.Internal.Actors;

internal sealed record StartCommandMsg;

internal sealed record PauseCommandMsg;

internal sealed record ResumeCommandMsg;

internal sealed record StepOnceCommandMsg;

internal sealed record StopCommandMsg;

internal sealed record ResetCommandMsg;

internal sealed record SetModeCommandMsg(SystemMode Mode);

internal sealed record GetSnapshotMsg;
