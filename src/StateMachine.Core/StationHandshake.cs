using System.Diagnostics.CodeAnalysis;

namespace StateMachine.Core;

public enum HandshakeState : byte
{
    Idle = 0,
    Requested,
    Busy,
    Completed,
    Faulted,
}

public readonly record struct HandshakeOutcome<TRes>(bool IsSuccess, TRes? Result, string? Error);

public interface IHandshakeRequester<in TReq, TRes>
{
    HandshakeState State { get; }
    bool TryRequest(TReq command, out long requestId);
    bool TryTakeResult(long expectedRequestId, out HandshakeOutcome<TRes> outcome);
    bool Cancel(long expectedRequestId);
}

public interface IHandshakeResponder<TReq, in TRes>
{
    HandshakeState State { get; }
    bool TryAccept(out long requestId, [MaybeNullWhen(false)] out TReq command);
    bool Complete(long requestId, TRes result);
    bool Fail(long requestId, string error);
}

/// <summary>
/// 單一 Scan Thread 內 1-to-1 站對站觸發交接原語：以單調遞增序號與請求／執行角色介面隔離，
/// 杜絕傳統布林旗標忘記清零、逾時重試吃到舊結果或雙方競態清零的卡機問題。
/// </summary>
public sealed class StationHandshake<TReq, TRes> :
    IHandshakeRequester<TReq, TRes>, IHandshakeResponder<TReq, TRes>
{
    private long _nextRequestId;
    private long _activeRequestId;
    private TReq? _command;
    private HandshakeOutcome<TRes> _outcome;
    private volatile HandshakeState _state = HandshakeState.Idle;

    public HandshakeState State => _state;

    public long ActiveRequestId => Volatile.Read(ref _activeRequestId);

    public bool TryRequest(TReq command, out long requestId)
    {
        if (_state != HandshakeState.Idle)
        {
            requestId = 0;
            return false;
        }

        requestId = ++_nextRequestId;
        Volatile.Write(ref _activeRequestId, requestId);
        _command = command;
        _outcome = default;
        _state = HandshakeState.Requested;
        return true;
    }

    public bool TryAccept(out long requestId, [MaybeNullWhen(false)] out TReq command)
    {
        if (_state != HandshakeState.Requested)
        {
            requestId = 0;
            command = default;
            return false;
        }

        requestId = _activeRequestId;
        command = _command!;
        _command = default;
        _state = HandshakeState.Busy;
        return true;
    }

    public bool Complete(long requestId, TRes result)
    {
        if (_state != HandshakeState.Busy || requestId != _activeRequestId)
            return false;

        _outcome = new(true, result, null);
        _state = HandshakeState.Completed;
        return true;
    }

    public bool Fail(long requestId, string error)
    {
        if (_state != HandshakeState.Busy || requestId != _activeRequestId)
            return false;

        _outcome = new(false, default, error);
        _state = HandshakeState.Faulted;
        return true;
    }

    public bool TryTakeResult(long expectedRequestId, out HandshakeOutcome<TRes> outcome)
    {
        if (_state is not (HandshakeState.Completed or HandshakeState.Faulted) || expectedRequestId != _activeRequestId)
        {
            outcome = default;
            return false;
        }

        outcome = _outcome;
        Reset();
        return true;
    }

    public bool Cancel(long expectedRequestId)
    {
        if (_state == HandshakeState.Idle || expectedRequestId != _activeRequestId)
            return false;

        Reset();
        return true;
    }

    public void Reset()
    {
        Volatile.Write(ref _activeRequestId, 0);
        _command = default;
        _outcome = default;
        _state = HandshakeState.Idle;
    }
}
