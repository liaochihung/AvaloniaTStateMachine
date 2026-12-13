namespace StateMachine.Supervisory;

public sealed record SupervisoryOptions
{
    private int _eventChannelCapacity = 1024;
    private int _maxAlarmHistory = 256;
    private TimeSpan _commandTimeout = TimeSpan.FromSeconds(5);

    public TimeProvider? TimeProvider { get; init; }

    public int EventChannelCapacity
    {
        get => _eventChannelCapacity;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _eventChannelCapacity = value;
        }
    }

    public int MaxAlarmHistory
    {
        get => _maxAlarmHistory;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _maxAlarmHistory = value;
        }
    }

    public FaultPolicy FaultPolicy { get; init; } = FaultPolicy.AbortOtherStations;

    public TimeSpan CommandTimeout
    {
        get => _commandTimeout;
        init
        {
            if (value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value), "CommandTimeout must be greater than zero.");

            _commandTimeout = value;
        }
    }
}
