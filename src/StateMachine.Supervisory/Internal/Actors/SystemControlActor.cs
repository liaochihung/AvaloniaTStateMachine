using Proto;
using StateMachine.Core;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class SystemControlActor : IActor
{
    private const string SafetyAlarmSource = "Safety";

    private readonly ScanCoordinator _coordinator;
    private readonly PID _alarmManagerPid;
    private readonly FaultPolicy _faultPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly Func<long> _getDroppedEventCount;
    private readonly Action<SupervisorySnapshot> _publishSnapshot;

    private SystemState _state = SystemState.Standby;
    private SystemMode _mode = SystemMode.Auto;
    private AlarmBookSnapshot _alarms = new([], [], false, false);
    private bool _softwareEStopLatchPending;

    public SystemControlActor(
        ScanCoordinator coordinator,
        PID alarmManagerPid,
        FaultPolicy faultPolicy,
        TimeProvider timeProvider,
        Func<long> getDroppedEventCount,
        Action<SupervisorySnapshot> publishSnapshot)
    {
        _coordinator = coordinator;
        _alarmManagerPid = alarmManagerPid;
        _faultPolicy = faultPolicy;
        _timeProvider = timeProvider;
        _getDroppedEventCount = getDroppedEventCount;
        _publishSnapshot = publishSnapshot;
    }

    public async Task ReceiveAsync(IContext context)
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
                context.Respond(await HandleStepOnceAsync(context).ConfigureAwait(false));
                break;
            case StopCommandMsg:
                context.Respond(HandleStop());
                break;
            case ResetCommandMsg:
                context.Respond(await HandleResetAsync(context).ConfigureAwait(false));
                break;
            case SetModeCommandMsg msg:
                context.Respond(HandleSetMode(msg.Mode));
                break;
            case EmergencyStopCommandMsg msg:
                context.Respond(await HandleEmergencyStopAsync(context, msg.Reason).ConfigureAwait(false));
                break;
            case GetSnapshotMsg:
                context.Respond(PublishCurrentSnapshot());
                break;
            case RaiseAlarmInternalMsg msg:
            {
                var op = await context.RequestAsync<AlarmOperationResultMsg>(_alarmManagerPid, msg).ConfigureAwait(false);
                _alarms = op.Snapshot;
                PublishCurrentSnapshot();
                context.Respond(op.Alarm!);
                break;
            }
            case AcknowledgeAlarmInternalMsg or AcknowledgeAllAlarmsInternalMsg or ClearAlarmInternalMsg:
            {
                var op = await context.RequestAsync<AlarmOperationResultMsg>(_alarmManagerPid, context.Message).ConfigureAwait(false);
                _alarms = op.Snapshot;
                PublishCurrentSnapshot();
                context.Respond(op.Result);
                break;
            }
            case ControlCycleObservedMsg observed:
                await HandleControlCycleObservedAsync(context, observed).ConfigureAwait(false);
                break;
            case SafetyAbortedObservedMsg aborted:
                await HandleSafetyAbortedAsync(context, aborted).ConfigureAwait(false);
                break;
            case FlushBarrierMsg barrier:
                PublishCurrentSnapshot();
                barrier.Completion.TrySetResult();
                break;
        }
    }

    private CommandResult HandleStart()
    {
        var stations = _coordinator.Stations;
        var check = SupervisoryStateMachine.EvaluateStart(_state, stations.Count, _alarms.HasActiveBlockingAlarms);
        if (!check.IsAccepted)
            return check;

        _softwareEStopLatchPending = false;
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

    private async Task<CommandResult> HandleStepOnceAsync(IContext context)
    {
        var check = SupervisoryStateMachine.EvaluateStepOnce(_state, _mode);
        if (!check.IsAccepted)
            return check;

        _coordinator.StepAllOnce();
        var stations = _coordinator.Stations;
        var faulted = stations.FirstOrDefault(s => s.State == MachineRunState.Faulted);
        if (faulted is not null)
        {
            ControlPlaneBridge.ApplyFaultPolicyToPeers(stations, faulted, _faultPolicy);
            await RaiseAlarmInternalAsync(
                context,
                faulted.Name,
                faulted.FaultCode ?? "STATION_FAULT",
                faulted.FaultMessage ?? $"Station '{faulted.Name}' faulted.",
                AlarmSeverity.Error).ConfigureAwait(false);

            if (_state != SystemState.EmergencyStopped)
                TransitionState(SystemState.Faulted);
            else
                PublishCurrentSnapshot();

            return CommandResult.Accepted;
        }

        if (SupervisoryStateMachine.AreAllStationsCompleted(stations))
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

        _softwareEStopLatchPending = false;
        _coordinator.ResetAll();
        TransitionState(SystemState.Standby);
        return CommandResult.Accepted;
    }

    private async Task<CommandResult> HandleResetAsync(IContext context)
    {
        var check = SupervisoryStateMachine.EvaluateReset(_state, _alarms.HasUnacknowledgedBlockingAlarms);
        if (!check.IsAccepted)
            return check;

        _softwareEStopLatchPending = false;
        _coordinator.ResetAll();

        var clearSources = new HashSet<string>(StringComparer.Ordinal) { SafetyAlarmSource };
        foreach (var station in _coordinator.Stations)
            clearSources.Add(station.Name);

        var op = await context.RequestAsync<AlarmOperationResultMsg>(
            _alarmManagerPid,
            new ClearAcknowledgedAlarmsForSourcesMsg(clearSources)).ConfigureAwait(false);
        _alarms = op.Snapshot;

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

    private async Task<CommandResult> HandleEmergencyStopAsync(IContext context, string reason)
    {
        _softwareEStopLatchPending = true;
        await RaiseAlarmInternalAsync(
            context,
            SafetyAlarmSource,
            "ESTOP",
            reason,
            AlarmSeverity.Critical).ConfigureAwait(false);

        if (_state != SystemState.EmergencyStopped)
            TransitionState(SystemState.EmergencyStopped);
        else
            PublishCurrentSnapshot();

        return CommandResult.Accepted;
    }

    private async Task HandleControlCycleObservedAsync(IContext context, ControlCycleObservedMsg observed)
    {
        var anyFaulted = false;
        foreach (var transition in observed.Transitions)
        {
            if (transition.CurrentState == MachineRunState.Faulted)
            {
                anyFaulted = true;
                await RaiseAlarmInternalAsync(
                    context,
                    transition.StationName,
                    transition.FaultCode ?? "STATION_FAULT",
                    transition.FaultMessage ?? $"Station '{transition.StationName}' faulted.",
                    AlarmSeverity.Error).ConfigureAwait(false);
            }
        }

        if (anyFaulted && _state != SystemState.EmergencyStopped)
            TransitionState(SystemState.Faulted);
        else if (observed.AllCompleted && _state == SystemState.Running)
            TransitionState(SystemState.Completed);
        else if (observed.Transitions.Count > 0 || anyFaulted)
            PublishCurrentSnapshot();
    }

    private async Task HandleSafetyAbortedAsync(IContext context, SafetyAbortedObservedMsg aborted)
    {
        if (aborted.Signal == InterruptSignal.EStop && _softwareEStopLatchPending)
        {
            _softwareEStopLatchPending = false;
            PublishCurrentSnapshot();
            return;
        }

        var code = aborted.Signal == InterruptSignal.EStop ? "ESTOP" : "SAFETY_GUARD";
        await RaiseAlarmInternalAsync(
            context,
            SafetyAlarmSource,
            code,
            $"Hardware safety interrupt: {aborted.Signal}",
            AlarmSeverity.Critical).ConfigureAwait(false);

        if (_state != SystemState.EmergencyStopped)
            TransitionState(SystemState.EmergencyStopped);
        else
            PublishCurrentSnapshot();
    }

    private async Task RaiseAlarmInternalAsync(
        IContext context,
        string source,
        string code,
        string message,
        AlarmSeverity severity)
    {
        var op = await context.RequestAsync<AlarmOperationResultMsg>(
            _alarmManagerPid,
            new RaiseAlarmInternalMsg(source, code, message, severity)).ConfigureAwait(false);
        _alarms = op.Snapshot;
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
            _alarms.ActiveAlarms,
            _alarms.AlarmHistory,
            _getDroppedEventCount(),
            _coordinator.CurrentSnapshot,
            _timeProvider.GetUtcNow());
        _publishSnapshot(snapshot);
        return snapshot;
    }
}
