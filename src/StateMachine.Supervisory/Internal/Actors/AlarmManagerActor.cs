using Proto;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class AlarmManagerActor : IActor
{
    private readonly AlarmBook _book;
    private readonly PID _eventBusPid;
    private readonly TimeProvider _timeProvider;

    public AlarmManagerActor(int maxHistory, PID eventBusPid, TimeProvider timeProvider)
    {
        _book = new AlarmBook(maxHistory);
        _eventBusPid = eventBusPid;
        _timeProvider = timeProvider;
    }

    public Task ReceiveAsync(IContext context)
    {
        var now = _timeProvider.GetUtcNow();
        switch (context.Message)
        {
            case RaiseAlarmInternalMsg msg:
            {
                var record = _book.Raise(msg.Source, msg.Code, msg.Message, msg.Severity, now);
                PublishAlarmChanges(context, [record], now);
                context.Respond(new AlarmOperationResultMsg(CommandResult.Accepted, record, [record], _book.GetSnapshot()));
                break;
            }
            case AcknowledgeAlarmInternalMsg msg:
            {
                var (result, changed) = _book.Acknowledge(msg.AlarmId, now);
                var changedList = changed is null ? Array.Empty<AlarmRecord>() : [changed];
                PublishAlarmChanges(context, changedList, now);
                context.Respond(new AlarmOperationResultMsg(result, changed, changedList, _book.GetSnapshot()));
                break;
            }
            case AcknowledgeAllAlarmsInternalMsg:
            {
                var changed = _book.AcknowledgeAll(now);
                PublishAlarmChanges(context, changed, now);
                context.Respond(new AlarmOperationResultMsg(CommandResult.Accepted, null, changed, _book.GetSnapshot()));
                break;
            }
            case ClearAlarmInternalMsg msg:
            {
                var (result, changed) = _book.Clear(msg.AlarmId, now);
                var changedList = changed is null ? Array.Empty<AlarmRecord>() : [changed];
                PublishAlarmChanges(context, changedList, now);
                context.Respond(new AlarmOperationResultMsg(result, changed, changedList, _book.GetSnapshot()));
                break;
            }
            case ClearAcknowledgedAlarmsForSourcesMsg msg:
            {
                var changed = _book.ClearAcknowledgedForSources(msg.Sources, now);
                PublishAlarmChanges(context, changed, now);
                context.Respond(new AlarmOperationResultMsg(CommandResult.Accepted, null, changed, _book.GetSnapshot()));
                break;
            }
            case GetAlarmSnapshotMsg:
                context.Respond(_book.GetSnapshot());
                break;
        }

        return Task.CompletedTask;
    }

    private void PublishAlarmChanges(IContext context, IReadOnlyList<AlarmRecord> changed, DateTimeOffset now)
    {
        for (var i = 0; i < changed.Count; i++)
            context.Send(_eventBusPid, new PublishSupervisoryEventMsg(new SupervisoryEvent.AlarmChanged(changed[i], now)));
    }
}
