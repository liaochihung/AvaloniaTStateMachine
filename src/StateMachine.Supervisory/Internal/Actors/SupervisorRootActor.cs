using System.Collections.Concurrent;
using Proto;
using StateMachine.Core;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class SupervisorRootActor : IActor
{
    public static ISupervisorStrategy DefaultStrategy { get; } = new OneForOneStrategy(
        (_, _) => SupervisorDirective.Restart,
        maxNrOfRetries: 10,
        withinTimeSpan: TimeSpan.FromMinutes(1));

    private readonly ScanCoordinator _coordinator;
    private readonly SupervisoryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<Guid, Action<SupervisoryEvent>> _subscribers;
    private readonly Func<long> _getDroppedEventCount;
    private readonly Action _syncObservedStates;
    private readonly Action<SupervisorySnapshot> _publishSnapshot;

    private PID? _eventBusPid;
    private PID? _alarmManagerPid;
    private PID? _systemControlPid;

    public SupervisorRootActor(
        ScanCoordinator coordinator,
        SupervisoryOptions options,
        TimeProvider timeProvider,
        ConcurrentDictionary<Guid, Action<SupervisoryEvent>> subscribers,
        Func<long> getDroppedEventCount,
        Action syncObservedStates,
        Action<SupervisorySnapshot> publishSnapshot)
    {
        _coordinator = coordinator;
        _options = options;
        _timeProvider = timeProvider;
        _subscribers = subscribers;
        _getDroppedEventCount = getDroppedEventCount;
        _syncObservedStates = syncObservedStates;
        _publishSnapshot = publishSnapshot;
    }

    public Task ReceiveAsync(IContext context)
    {
        switch (context.Message)
        {
            case Started:
                var eventBusProps = Props.FromProducer(() => new EventBusActor(_subscribers));
                _eventBusPid = context.Spawn(eventBusProps);

                var alarmProps = Props.FromProducer(() =>
                    new AlarmManagerActor(_options.MaxAlarmHistory, _eventBusPid, _timeProvider));
                _alarmManagerPid = context.Spawn(alarmProps);

                var controlProps = Props.FromProducer(() =>
                    new SystemControlActor(
                        _coordinator,
                        _alarmManagerPid,
                        _eventBusPid,
                        _options.FaultPolicy,
                        _timeProvider,
                        _getDroppedEventCount,
                        _syncObservedStates,
                        _publishSnapshot));
                _systemControlPid = context.Spawn(controlProps);
                break;

            case StartCommandMsg or PauseCommandMsg or ResumeCommandMsg or StepOnceCommandMsg
                or StopCommandMsg or ResetCommandMsg or SetModeCommandMsg or EmergencyStopCommandMsg
                or GetSnapshotMsg or RaiseAlarmInternalMsg or AcknowledgeAlarmInternalMsg
                or AcknowledgeAllAlarmsInternalMsg or ClearAlarmInternalMsg or ControlCycleObservedMsg
                or SafetyAbortedObservedMsg or PublishSupervisoryEventMsg or FlushBarrierMsg:
                if (_systemControlPid is not null)
                    context.Forward(_systemControlPid);
                break;
        }

        return Task.CompletedTask;
    }
}
