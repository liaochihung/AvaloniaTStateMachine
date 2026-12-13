namespace StateMachine.Supervisory.Internal;

internal sealed record AlarmBookSnapshot(
    IReadOnlyList<AlarmRecord> ActiveAlarms,
    IReadOnlyList<AlarmRecord> AlarmHistory,
    bool HasActiveBlockingAlarms,
    bool HasUnacknowledgedBlockingAlarms);

internal sealed class AlarmBook
{
    private readonly int _maxHistory;
    private readonly List<AlarmRecord> _active = [];
    private readonly List<AlarmRecord> _history = [];

    public AlarmBook(int maxHistory)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHistory);
        _maxHistory = maxHistory;
    }

    public AlarmRecord Raise(
        string source,
        string code,
        string message,
        AlarmSeverity severity,
        DateTimeOffset now)
    {
        var index = _active.FindIndex(a =>
            string.Equals(a.Source, source, StringComparison.Ordinal) &&
            string.Equals(a.Code, code, StringComparison.Ordinal));

        if (index >= 0)
        {
            var existing = _active[index];
            var nextState = existing.State == AlarmState.ClearedUnacknowledged
                ? AlarmState.ActiveUnacknowledged
                : existing.State;

            var updated = existing with
            {
                Message = message,
                Severity = severity,
                State = nextState,
                LastOccurredAt = now,
                OccurrenceCount = existing.OccurrenceCount + 1,
                ClearedAt = nextState == AlarmState.ActiveUnacknowledged ? null : existing.ClearedAt,
                AcknowledgedAt = nextState == AlarmState.ActiveUnacknowledged ? null : existing.AcknowledgedAt,
            };

            _active[index] = updated;
            return updated;
        }

        var created = new AlarmRecord(
            Guid.NewGuid(),
            source,
            code,
            message,
            severity,
            AlarmState.ActiveUnacknowledged,
            now,
            now,
            1);

        _active.Add(created);
        return created;
    }

    public (CommandResult Result, AlarmRecord? Changed) Acknowledge(Guid alarmId, DateTimeOffset now)
    {
        var index = _active.FindIndex(a => a.AlarmId == alarmId);
        if (index < 0)
        {
            return _history.Any(a => a.AlarmId == alarmId)
                ? (CommandResult.Accepted, null)
                : (CommandResult.Rejected("ALARM_NOT_FOUND", $"Alarm '{alarmId}' was not found."), null);
        }

        var current = _active[index];
        switch (current.State)
        {
            case AlarmState.ActiveUnacknowledged:
            {
                var updated = current with
                {
                    State = AlarmState.ActiveAcknowledged,
                    AcknowledgedAt = now,
                };
                _active[index] = updated;
                return (CommandResult.Accepted, updated);
            }
            case AlarmState.ClearedUnacknowledged:
            {
                var updated = current with
                {
                    State = AlarmState.Cleared,
                    AcknowledgedAt = now,
                };
                _active.RemoveAt(index);
                AppendHistory(updated);
                return (CommandResult.Accepted, updated);
            }
            default:
                return (CommandResult.Accepted, null);
        }
    }

    public IReadOnlyList<AlarmRecord> AcknowledgeAll(DateTimeOffset now)
    {
        var changed = new List<AlarmRecord>();
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            var current = _active[i];
            if (current.State == AlarmState.ActiveUnacknowledged)
            {
                var updated = current with
                {
                    State = AlarmState.ActiveAcknowledged,
                    AcknowledgedAt = now,
                };
                _active[i] = updated;
                changed.Add(updated);
            }
            else if (current.State == AlarmState.ClearedUnacknowledged)
            {
                var updated = current with
                {
                    State = AlarmState.Cleared,
                    AcknowledgedAt = now,
                };
                _active.RemoveAt(i);
                AppendHistory(updated);
                changed.Add(updated);
            }
        }

        changed.Reverse();
        return changed;
    }

    public (CommandResult Result, AlarmRecord? Changed) Clear(Guid alarmId, DateTimeOffset now)
    {
        var index = _active.FindIndex(a => a.AlarmId == alarmId);
        if (index < 0)
        {
            return _history.Any(a => a.AlarmId == alarmId)
                ? (CommandResult.Accepted, null)
                : (CommandResult.Rejected("ALARM_NOT_FOUND", $"Alarm '{alarmId}' was not found."), null);
        }

        var current = _active[index];
        switch (current.State)
        {
            case AlarmState.ActiveUnacknowledged:
            {
                var updated = current with
                {
                    State = AlarmState.ClearedUnacknowledged,
                    ClearedAt = now,
                };
                _active[index] = updated;
                return (CommandResult.Accepted, updated);
            }
            case AlarmState.ActiveAcknowledged:
            {
                var updated = current with
                {
                    State = AlarmState.Cleared,
                    ClearedAt = now,
                };
                _active.RemoveAt(index);
                AppendHistory(updated);
                return (CommandResult.Accepted, updated);
            }
            default:
                return (CommandResult.Accepted, null);
        }
    }

    public IReadOnlyList<AlarmRecord> ClearAcknowledgedForSources(IReadOnlySet<string> sources, DateTimeOffset now)
    {
        var changed = new List<AlarmRecord>();
        for (var i = _active.Count - 1; i >= 0; i--)
        {
            var current = _active[i];
            if (current.State == AlarmState.ActiveAcknowledged && sources.Contains(current.Source))
            {
                var updated = current with
                {
                    State = AlarmState.Cleared,
                    ClearedAt = now,
                };
                _active.RemoveAt(i);
                AppendHistory(updated);
                changed.Add(updated);
            }
        }

        changed.Reverse();
        return changed;
    }

    public AlarmBookSnapshot GetSnapshot()
    {
        var hasBlocking = _active.Any(a =>
            a.Severity >= AlarmSeverity.Error &&
            a.State is AlarmState.ActiveUnacknowledged or AlarmState.ActiveAcknowledged);

        var hasUnacknowledgedBlocking = _active.Any(a =>
            a.Severity >= AlarmSeverity.Error &&
            a.State == AlarmState.ActiveUnacknowledged);

        return new AlarmBookSnapshot(
            _active.ToArray(),
            _history.ToArray(),
            hasBlocking,
            hasUnacknowledgedBlocking);
    }

    private void AppendHistory(AlarmRecord record)
    {
        _history.Add(record);
        if (_history.Count > _maxHistory)
            _history.RemoveAt(0);
    }
}
