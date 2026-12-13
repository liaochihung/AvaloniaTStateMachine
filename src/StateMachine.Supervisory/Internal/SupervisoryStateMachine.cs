using StateMachine.Core;

namespace StateMachine.Supervisory.Internal;

internal static class SupervisoryStateMachine
{
    public static CommandResult EvaluateStart(SystemState state, int stationCount, bool hasActiveBlockingAlarms)
    {
        if (state != SystemState.Standby)
            return CommandResult.Rejected("INVALID_STATE", $"Cannot start from state {state}.");

        if (hasActiveBlockingAlarms)
            return CommandResult.Rejected("ACTIVE_BLOCKING_ALARMS", "Cannot start while blocking Error or Critical alarms are active.");

        if (stationCount <= 0)
            return CommandResult.Rejected("NO_STATIONS", "Cannot start with no registered stations.");

        return CommandResult.Accepted;
    }

    public static CommandResult EvaluatePause(SystemState state) =>
        state == SystemState.Running
            ? CommandResult.Accepted
            : CommandResult.Rejected("INVALID_STATE", $"Cannot pause from state {state}.");

    public static CommandResult EvaluateResume(SystemState state) =>
        state == SystemState.Paused
            ? CommandResult.Accepted
            : CommandResult.Rejected("INVALID_STATE", $"Cannot resume from state {state}.");

    public static CommandResult EvaluateStepOnce(SystemState state, SystemMode mode)
    {
        if (state != SystemState.Paused)
            return CommandResult.Rejected("INVALID_STATE", $"Cannot step once from state {state}.");

        if (mode == SystemMode.Auto)
            return CommandResult.Rejected("INVALID_MODE", "StepOnce is only allowed in Manual or Maintenance mode.");

        return CommandResult.Accepted;
    }

    public static CommandResult EvaluateStop(SystemState state) =>
        state is SystemState.Running or SystemState.Paused or SystemState.Completed
            ? CommandResult.Accepted
            : CommandResult.Rejected("INVALID_STATE", $"Cannot stop from state {state}.");

    public static CommandResult EvaluateReset(SystemState state, bool hasUnacknowledgedBlockingAlarms)
    {
        if (state is not (SystemState.Faulted or SystemState.EmergencyStopped or SystemState.Completed))
            return CommandResult.Rejected("INVALID_STATE", $"Cannot reset from state {state}.");

        if (hasUnacknowledgedBlockingAlarms)
            return CommandResult.Rejected("UNACKNOWLEDGED_ALARMS", "Acknowledge all blocking alarms before resetting.");

        return CommandResult.Accepted;
    }

    public static CommandResult EvaluateSetMode(SystemState state) =>
        state == SystemState.Standby
            ? CommandResult.Accepted
            : CommandResult.Rejected("INVALID_STATE", $"Mode can only be changed in Standby (current: {state}).");

    public static bool AreAllStationsCompleted(IReadOnlyList<StateMachineInstance> stations) =>
        stations.Count > 0 && stations.All(s => s.State == MachineRunState.Completed);
}
