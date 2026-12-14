using Proto;
using StateMachine.Core;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class SystemControlActor : IActor
{
    private const string SafetyAlarmSource = "Safety";

    private readonly ScanCoordinator _coordinator;
    private readonly PID _alarmManagerPid;
    private readonly PID _eventBusPid;
    private readonly FaultPolicy _faultPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly Func<long> _getDroppedEventCount;
    private readonly Action _syncObservedStates;
    private readonly Action<SupervisorySnapshot> _publishSnapshot;

    private SystemState _state = SystemState.Standby;
    private SystemMode _mode = SystemMode.Auto;
    private AlarmBookSnapshot _alarms = new([], [], false, false);
    private bool _softwareEStopLatchPending;

    public SystemControlActor(
        ScanCoordinator coordinator,
        PID alarmManagerPid,
        PID eventBusPid,
        FaultPolicy faultPolicy,
        TimeProvider timeProvider,
        Func<long> getDroppedEventCount,
        Action syncObservedStates,
        Action<SupervisorySnapshot> publishSnapshot)
    {
        _coordinator = coordinator;
        _alarmManagerPid = alarmManagerPid;
        _eventBusPid = eventBusPid;
        _faultPolicy = faultPolicy;
        _timeProvider = timeProvider;
        _getDroppedEventCount = getDroppedEventCount;
        _syncObservedStates = syncObservedStates;
        _publishSnapshot = publishSnapshot;
    }

    public async Task ReceiveAsync(IContext context)
    {
        switch (context.Message)
        {
            case Started:
                await HandleStartedAsync(context).ConfigureAwait(false);
                break;
            case StartCommandMsg:
                context.Respond(HandleStart(context));
                break;
            case PauseCommandMsg:
                context.Respond(HandlePause(context));
                break;
            case ResumeCommandMsg:
                context.Respond(HandleResume(context));
                break;
            case StepOnceCommandMsg:
                context.Respond(await HandleStepOnceAsync(context).ConfigureAwait(false));
                break;
            case StopCommandMsg:
                context.Respond(HandleStop(context));
                break;
            case ResetCommandMsg:
                context.Respond(await HandleResetAsync(context).ConfigureAwait(false));
                break;
            case SetModeCommandMsg msg:
                context.Respond(HandleSetMode(context, msg.Mode));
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
            case PublishSupervisoryEventMsg evtMsg:
                context.Send(_eventBusPid, evtMsg);
                break;
            case FlushBarrierMsg barrier:
                PublishCurrentSnapshot();
                context.Send(_eventBusPid, barrier);
                break;
        }
    }

    private CommandResult HandleStart(IContext context)
    {
        var stations = _coordinator.Stations;
        var check = SupervisoryStateMachine.EvaluateStart(_state, stations.Count, _alarms.HasActiveBlockingAlarms);
        if (!check.IsAccepted)
            return check;

        _softwareEStopLatchPending = false;
        _coordinator.StartAll();
        TransitionState(context, SystemState.Running, "Start");
        return CommandResult.Accepted;
    }

    private CommandResult HandlePause(IContext context)
    {
        var check = SupervisoryStateMachine.EvaluatePause(_state);
        if (!check.IsAccepted)
            return check;

        _coordinator.PauseAll();
        TransitionState(context, SystemState.Paused, "Pause");
        return CommandResult.Accepted;
    }

    private CommandResult HandleResume(IContext context)
    {
        var check = SupervisoryStateMachine.EvaluateResume(_state);
        if (!check.IsAccepted)
            return check;

        _coordinator.ResumeAll();
        TransitionState(context, SystemState.Running, "Resume");
        return CommandResult.Accepted;
    }

    private async Task HandleStartedAsync(IContext context)
    {
        _alarms = await context.RequestAsync<AlarmBookSnapshot>(_alarmManagerPid, new GetAlarmSnapshotMsg())
            .ConfigureAwait(false);
        _state = DeriveSystemStateFromCoordinator(_coordinator);
        _syncObservedStates();
        PublishCurrentSnapshot();
    }

    private static SystemState DeriveSystemStateFromCoordinator(ScanCoordinator coordinator)
    {
        if (coordinator.ActiveInterrupt != InterruptSignal.None)
            return SystemState.EmergencyStopped;

        var stations = coordinator.Stations;
        if (stations.Any(s => s.State == MachineRunState.Faulted))
            return SystemState.Faulted;
        if (stations.Any(s => s.State == MachineRunState.Running))
            return SystemState.Running;
        if (stations.Any(s => s.State == MachineRunState.Paused))
            return SystemState.Paused;
        if (SupervisoryStateMachine.AreAllStationsCompleted(stations))
            return SystemState.Completed;

        return SystemState.Standby;
    }

    private async Task<CommandResult> HandleStepOnceAsync(IContext context)
    {
        var stationsBefore = _coordinator.Stations;
        var check = SupervisoryStateMachine.EvaluateStepOnce(_state, _mode, stationsBefore.Count, _alarms.HasActiveBlockingAlarms);
        if (!check.IsAccepted)
            return check;

        var startedFromStandby = _state == SystemState.Standby;
        var previousStates = new Dictionary<StateMachineInstance, MachineRunState>(stationsBefore.Count);
        for (var i = 0; i < stationsBefore.Count; i++)
            previousStates[stationsBefore[i]] = stationsBefore[i].State;

        if (startedFromStandby)
        {
            _softwareEStopLatchPending = false;
            _coordinator.StartAllPaused();
        }
        else
        {
            _coordinator.StepAllOnce();
        }
        var stations = _coordinator.Stations;
        var now = _timeProvider.GetUtcNow();

        var newlyFaulted = new List<StateMachineInstance>();
        for (var i = 0; i < stations.Count; i++)
        {
            var station = stations[i];
            var prev = previousStates.GetValueOrDefault(station, MachineRunState.Idle);
            if (station.State == MachineRunState.Faulted && prev != MachineRunState.Faulted)
                newlyFaulted.Add(station);
        }

        if (newlyFaulted.Count > 0)
            ControlPlaneBridge.ApplyFaultPolicyToPeers(stations, newlyFaulted[0], _faultPolicy);

        _syncObservedStates();

        for (var i = 0; i < stations.Count; i++)
        {
            var station = stations[i];
            var prev = previousStates.GetValueOrDefault(station, MachineRunState.Idle);
            if (prev != station.State)
            {
                context.Send(_eventBusPid, new PublishSupervisoryEventMsg(
                    new SupervisoryEvent.StationStateChanged(
                        station.Name,
                        prev,
                        station.State,
                        station.FaultCode,
                        station.FaultMessage,
                        now)));
            }
        }

        if (newlyFaulted.Count > 0)
        {
            for (var i = 0; i < newlyFaulted.Count; i++)
            {
                var faulted = newlyFaulted[i];
                await RaiseAlarmInternalAsync(
                    context,
                    faulted.Name,
                    faulted.FaultCode ?? "STATION_FAULT",
                    faulted.FaultMessage ?? $"Station '{faulted.Name}' faulted.",
                    AlarmSeverity.Error).ConfigureAwait(false);
            }

            if (_state != SystemState.EmergencyStopped)
                TransitionState(context, SystemState.Faulted, $"StationFault:{newlyFaulted[0].Name}");
            else
                PublishCurrentSnapshot();

            return CommandResult.Accepted;
        }

        if (SupervisoryStateMachine.AreAllStationsCompleted(stations))
            TransitionState(context, SystemState.Completed, "AllStationsCompleted");
        else if (startedFromStandby)
            TransitionState(context, SystemState.Paused, "StepStart");
        else
            PublishCurrentSnapshot();

        return CommandResult.Accepted;
    }

    private CommandResult HandleStop(IContext context)
    {
        var check = SupervisoryStateMachine.EvaluateStop(_state);
        if (!check.IsAccepted)
            return check;

        _softwareEStopLatchPending = false;
        _coordinator.ResetAll();
        TransitionState(context, SystemState.Standby, "Stop");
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

        TransitionState(context, SystemState.Standby, "Reset");
        return CommandResult.Accepted;
    }

    private CommandResult HandleSetMode(IContext context, SystemMode mode)
    {
        var check = SupervisoryStateMachine.EvaluateSetMode(_state);
        if (!check.IsAccepted)
            return check;

        if (_mode != mode)
        {
            var previous = _mode;
            _mode = mode;
            PublishCurrentSnapshot();
            context.Send(_eventBusPid, new PublishSupervisoryEventMsg(
                new SupervisoryEvent.SystemModeChanged(previous, mode, _timeProvider.GetUtcNow())));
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
            TransitionState(context, SystemState.EmergencyStopped, reason);
        else
            PublishCurrentSnapshot();

        return CommandResult.Accepted;
    }

    private async Task HandleControlCycleObservedAsync(IContext context, ControlCycleObservedMsg observed)
    {
        var anyFaulted = false;
        string? firstFaultStation = null;

        foreach (var transition in observed.Transitions)
        {
            context.Send(_eventBusPid, new PublishSupervisoryEventMsg(
                new SupervisoryEvent.StationStateChanged(
                    transition.StationName,
                    transition.PreviousState,
                    transition.CurrentState,
                    transition.FaultCode,
                    transition.FaultMessage,
                    transition.Timestamp)));

            if (transition.CurrentState == MachineRunState.Faulted)
            {
                anyFaulted = true;
                firstFaultStation ??= transition.StationName;
                await RaiseAlarmInternalAsync(
                    context,
                    transition.StationName,
                    transition.FaultCode ?? "STATION_FAULT",
                    transition.FaultMessage ?? $"Station '{transition.StationName}' faulted.",
                    AlarmSeverity.Error).ConfigureAwait(false);
            }
        }

        if (anyFaulted && _state != SystemState.EmergencyStopped)
            TransitionState(context, SystemState.Faulted, $"StationFault:{firstFaultStation}");
        else if (observed.AllCompleted && _state == SystemState.Running)
            TransitionState(context, SystemState.Completed, "AllStationsCompleted");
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
        var reason = $"Hardware safety interrupt: {aborted.Signal}";
        await RaiseAlarmInternalAsync(
            context,
            SafetyAlarmSource,
            code,
            reason,
            AlarmSeverity.Critical).ConfigureAwait(false);

        if (_state != SystemState.EmergencyStopped)
            TransitionState(context, SystemState.EmergencyStopped, reason);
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

    private void TransitionState(IContext context, SystemState next, string? reason)
    {
        var previous = _state;
        _state = next;
        PublishCurrentSnapshot();
        if (previous != next)
        {
            context.Send(_eventBusPid, new PublishSupervisoryEventMsg(
                new SupervisoryEvent.SystemStateChanged(previous, next, reason, _timeProvider.GetUtcNow())));
        }
    }

    private SupervisorySnapshot PublishCurrentSnapshot()
    {
        var capabilities = SupervisoryStateMachine.EvaluateCapabilities(
            _state,
            _mode,
            _coordinator.Stations.Count,
            _alarms.HasActiveBlockingAlarms,
            _alarms.HasUnacknowledgedBlockingAlarms);

        var snapshot = new SupervisorySnapshot(
            _state,
            _mode,
            _alarms.ActiveAlarms,
            _alarms.AlarmHistory,
            _getDroppedEventCount(),
            _coordinator.CurrentSnapshot,
            _timeProvider.GetUtcNow(),
            capabilities);
        _publishSnapshot(snapshot);
        return snapshot;
    }
}
