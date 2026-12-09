namespace StateMachine.Core;

/// <summary>
/// 飛拍／非同步結果交接槽：以序號防呆確保舊序號（遲到）結果永遠不會被後續消費誤用。
/// 無鎖執行緒安全：整個槽狀態是不可變快照，所有转换皆以單次 CompareExchange 完成，
/// 杜絕「重設序號與消費同一個值」的撕裂讀取；同一序號僅首次 Publish 生效、僅消費一次。
/// </summary>
public sealed class AsyncResultSlot<T>
{
    private const int Armed = 0;
    private const int Published = 1;
    private const int Consumed = 2;

    private sealed record SlotState<TValue>(long SequenceId, TValue? Value, int Flags)
    {
        public static readonly SlotState<TValue> Empty = new(long.MinValue, default, Armed);
    }

    private SlotState<T>? _state;

    public long ArmedSequenceId => _state?.SequenceId ?? long.MinValue;

    public bool HasValue => _state is { Flags: Published };

    public void Arm(long sequenceId) =>
        Volatile.Write(ref _state, new SlotState<T>(sequenceId, default, Armed));

    public bool Publish(long sequenceId, T value)
    {
        while (Volatile.Read(ref _state) is { } current)
        {
            if (current.SequenceId != sequenceId || current.Flags != Armed)
                return false;

            if (Interlocked.CompareExchange(ref _state, new SlotState<T>(sequenceId, value, Published), current) == current)
                return true;
        }

        return false;
    }

    public bool TryConsume(long expectedSequenceId, out T value)
    {
        value = default!;

        while (Volatile.Read(ref _state) is { } current)
        {
            if (current.SequenceId != expectedSequenceId || current.Flags != Published)
                return false;

            if (Interlocked.CompareExchange(ref _state, current with { Flags = Consumed }, current) == current)
            {
                value = current.Value!;
                return true;
            }
        }

        return false;
    }
}