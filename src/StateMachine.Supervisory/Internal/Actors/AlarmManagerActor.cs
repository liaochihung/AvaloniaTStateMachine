using Proto;

namespace StateMachine.Supervisory.Internal.Actors;

internal sealed class AlarmManagerActor : IActor
{
    private readonly AlarmBook _book;
    private readonly TimeProvider _timeProvider;

    public AlarmManagerActor(int maxHistory, TimeProvider timeProvider)
    {
        _book = new AlarmBook(maxHistory);
        _timeProvider = timeProvider;
    }

    public Task ReceiveAsync(IContext context)
    {
        switch (context.Message)
        {
            case RaiseAlarmInternalMsg msg:
            {
                var record = _book.Raise(msg.Source, msg.Code, msg.Message, msg.Severity, _timeProvider.GetUtcNow());
                context.Respond(new AlarmOperationResultMsg(CommandResult.Accepted, record, [record], _book.GetSnapshot()));
                break;
            }
            case AcknowledgeAlarmInternalMsg msg:
            {
                var (result, changed) = _book.Acknowledge(msg.AlarmId, _timeProvider.GetUtcNow());
                var changedList = changed is null ? Array.Empty<AlarmRecord>() : [changed];
                context.Respond(new AlarmOperationResultMsg(result, changed, changedList, _book.GetSnapshot()));
                break;
            }
            case AcknowledgeAllAlarmsInternalMsg:
            {
                var changed = _book.AcknowledgeAll(_timeProvider.GetUtcNow());
                context.Respond(new AlarmOperationResultMsg(CommandResult.Accepted, null, changed, _book.GetSnapshot()));
                break;
            }
            case ClearAlarmInternalMsg msg:
            {
                var (result, changed) = _book.Clear(msg.AlarmId, _timeProvider.GetUtcNow());
                var changedList = changed is null ? Array.Empty<AlarmRecord>() : [changed];
                context.Respond(new AlarmOperationResultMsg(result, changed, changedList, _book.GetSnapshot()));
                break;
            }
            case ClearAcknowledgedAlarmsForSourcesMsg msg:
            {
                var changed = _book.ClearAcknowledgedForSources(msg.Sources, _timeProvider.GetUtcNow());
                context.Respond(new AlarmOperationResultMsg(CommandResult.Accepted, null, changed, _book.GetSnapshot()));
                break;
            }
            case GetAlarmSnapshotMsg:
                context.Respond(_book.GetSnapshot());
                break;
        }

        return Task.CompletedTask;
    }
}
