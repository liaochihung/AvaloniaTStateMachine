using Proto;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class SupervisorRootActor : IActor
{
    public static ISupervisorStrategy DefaultStrategy { get; } = new OneForOneStrategy(
        (_, _) => SupervisorDirective.Restart,
        maxNrOfRetries: 10,
        withinTimeSpan: TimeSpan.FromMinutes(1));

    public Task ReceiveAsync(IContext context) => Task.CompletedTask;
}
