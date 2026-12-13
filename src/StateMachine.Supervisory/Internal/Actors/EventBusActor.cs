using System.Collections.Concurrent;
using Proto;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class EventBusActor : IActor
{
    private readonly ConcurrentDictionary<Guid, Action<SupervisoryEvent>> _subscribers;

    public EventBusActor(ConcurrentDictionary<Guid, Action<SupervisoryEvent>> subscribers)
    {
        _subscribers = subscribers;
    }

    public Task ReceiveAsync(IContext context)
    {
        switch (context.Message)
        {
            case PublishSupervisoryEventMsg msg:
                foreach (var subscriber in _subscribers.Values)
                {
                    try
                    {
                        subscriber(msg.Event);
                    }
                    catch
                    {
                        // Isolate subscriber faults so a misbehaving consumer cannot disrupt the event bus or control plane.
                    }
                }
                break;

            case FlushBarrierMsg barrier:
                barrier.Completion.TrySetResult();
                break;
        }

        return Task.CompletedTask;
    }
}
