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
    private readonly TimeProvider _timeProvider;
    private readonly Action<SupervisorySnapshot> _publishSnapshot;

    private PID? _systemControlPid;

    public SupervisorRootActor(
        ScanCoordinator coordinator,
        TimeProvider timeProvider,
        Action<SupervisorySnapshot> publishSnapshot)
    {
        _coordinator = coordinator;
        _timeProvider = timeProvider;
        _publishSnapshot = publishSnapshot;
    }

    public Task ReceiveAsync(IContext context)
    {
        switch (context.Message)
        {
            case Started:
                var controlProps = Props.FromProducer(() =>
                    new SystemControlActor(_coordinator, _timeProvider, _publishSnapshot));
                _systemControlPid = context.Spawn(controlProps);
                break;

            case StartCommandMsg or PauseCommandMsg or ResumeCommandMsg or StepOnceCommandMsg
                or StopCommandMsg or ResetCommandMsg or SetModeCommandMsg or GetSnapshotMsg:
                if (_systemControlPid is not null)
                    context.Forward(_systemControlPid);
                break;
        }

        return Task.CompletedTask;
    }
}
