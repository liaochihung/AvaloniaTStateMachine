using Proto;
using StateMachine.Core;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class SystemControlActor : IActor
{
    private readonly ScanCoordinator _coordinator;
    private readonly TimeProvider _timeProvider;
    private readonly Func<long> _getDroppedEventCount;
    private readonly Action<SupervisorySnapshot> _publishSnapshot;

    private SystemState _state = SystemState.Standby;
    private SystemMode _mode = SystemMode.Auto;

    public SystemControlActor(
        ScanCoordinator coordinator,
        TimeProvider timeProvider,
        Func<long> getDroppedEventCount,
        Action<SupervisorySnapshot> publishSnapshot)
    {
        _coordinator = coordinator;
        _timeProvider = timeProvider;
        _getDroppedEventCount = getDroppedEventCount;
        _publishSnapshot = publishSnapshot;
    }

    public Task ReceiveAsync(IContext context)
    {
        switch (context.Message)
        {
            case StartCommandMsg:
                context.Respond(HandleStart());
                break;
            case PauseCommandMsg:
                context.Respond(HandlePause());
                break;
            case ResumeCommandMsg:
                context.Respond(HandleResume());
                break;
            case StepOnceCommandMsg:
                context.Respond(HandleStepOnce());
                break;
            case StopCommandMsg:
                context.Respond(HandleStop());
                break;
            case ResetCommandMsg:
                context.Respond(HandleReset());
                break;
            case SetModeCommandMsg msg:
                context.Respond(HandleSetMode(msg.Mode));
                break;
            case GetSnapshotMsg:
                context.Respond(PublishCurrentSnapshot());
                break;
            case ControlCycleObservedMsg observed:
                HandleControlCycleObserved(observed);
                break;
            case FlushBarrierMsg barrier:
                PublishCurrentSnapshot();
                barrier.Completion.TrySetResult();
                break;
        }

        return Task.CompletedTask;
    }

    private CommandResult HandleStart()
    {
        var stations = _coordinator.Stations;
        var check = SupervisoryStateMachine.EvaluateStart(_state, stations.Count, hasActiveBlockingAlarms: false);
        if (!check.IsAccepted)
            return check;

        _coordinator.StartAll();
        TransitionState(SystemState.Running);
        return CommandResult.Accepted;
    }

    private CommandResult HandlePause()
    {
        var check = SupervisoryStateMachine.EvaluatePause(_state);
        if (!check.IsAccepted)
            return check;

        _coordinator.PauseAll();
        TransitionState(SystemState.Paused);
        return CommandResult.Accepted;
    }

    private CommandResult HandleResume()
    {
        var check = SupervisoryStateMachine.EvaluateResume(_state);
        if (!check.IsAccepted)
            return check;

        _coordinator.ResumeAll();
        TransitionState(SystemState.Running);
        return CommandResult.Accepted;
    }

    private CommandResult HandleStepOnce()
    {
        var check = SupervisoryStateMachine.EvaluateStepOnce(_state, _mode);
        if (!check.IsAccepted)
            return check;

        _coordinator.StepAllOnce();
        if (SupervisoryStateMachine.AreAllStationsCompleted(_coordinator.Stations))
            TransitionState(SystemState.Completed);
        else
            PublishCurrentSnapshot();

        return CommandResult.Accepted;
    }

    private CommandResult HandleStop()
    {
        var check = SupervisoryStateMachine.EvaluateStop(_state);
        if (!check.IsAccepted)
            return check;

        _coordinator.ResetAll();
        TransitionState(SystemState.Standby);
        return CommandResult.Accepted;
    }

    private CommandResult HandleReset()
    {
        var check = SupervisoryStateMachine.EvaluateReset(_state, hasUnacknowledgedBlockingAlarms: false);
        if (!check.IsAccepted)
            return check;

        _coordinator.ResetAll();
        TransitionState(SystemState.Standby);
        return CommandResult.Accepted;
    }

    private CommandResult HandleSetMode(SystemMode mode)
    {
        var check = SupervisoryStateMachine.EvaluateSetMode(_state);
        if (!check.IsAccepted)
            return check;

        if (_mode != mode)
        {
            _mode = mode;
            PublishCurrentSnapshot();
        }

        return CommandResult.Accepted;
    }

    private void HandleControlCycleObserved(ControlCycleObservedMsg observed)
    {
        if (observed.AllCompleted && _state == SystemState.Running)
            TransitionState(SystemState.Completed);
        else if (observed.Transitions.Count > 0)
            PublishCurrentSnapshot();
    }

    private void TransitionState(SystemState next)
    {
        _state = next;
        PublishCurrentSnapshot();
    }

    private SupervisorySnapshot PublishCurrentSnapshot()
    {
        var snapshot = new SupervisorySnapshot(
            _state,
            _mode,
            [],
            [],
            _getDroppedEventCount(),
            _coordinator.CurrentSnapshot,
            _timeProvider.GetUtcNow());
        _publishSnapshot(snapshot);
        return snapshot;
    }
}
