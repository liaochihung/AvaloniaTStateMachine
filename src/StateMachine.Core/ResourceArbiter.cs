using System.Diagnostics.CodeAnalysis;

namespace StateMachine.Core;

public enum ArbiterRequestState : byte
{
    Unknown = 0,
    Queued,
    Busy,
    Completed,
    Faulted,
}

public enum ArbitrationPolicy : byte
{
    PriorityFifo = 0,
    FairRoundRobin,
}

public readonly record struct ResourceOutcome<TRes>(bool IsSuccess, TRes? Result, string? Error);

public sealed record ResourceArbiterSnapshot(
    bool IsBusy,
    long? ActiveRequestId,
    string? ActiveRequesterId,
    int QueuedCount,
    int UnconsumedResultCount,
    int Capacity);

public interface IResourceRequester<in TReq, TRes>
{
    string RequesterId { get; }
    int PendingCount { get; }
    ArbiterRequestState GetRequestState(long requestId);
    bool TryRequest(TReq command, out long requestId, int priority = 0);
    bool TryTakeResult(long expectedRequestId, out ResourceOutcome<TRes> outcome);
    bool Cancel(long expectedRequestId);
}

public interface IResourceResponder<TReq, in TRes>
{
    bool IsBusy { get; }
    int PendingCount { get; }
    bool IsRequestActive(long requestId);
    bool TryAccept(
        out long requestId,
        [MaybeNullWhen(false)] out string requesterId,
        [MaybeNullWhen(false)] out TReq command);
    bool Complete(long requestId, TRes result);
    bool Fail(long requestId, string error);
}

/// <summary>
/// 單一 Scan Thread 內 Many-to-1 共用資源仲裁器：以 CreateRequester 發給各站隔離句柄，
/// 提供有界配額（含未領取結果）、優先權／公平輪詢排程、管線重疊執行與不可變監控快照。
/// </summary>
public sealed class ResourceArbiter<TReq, TRes> : IResourceResponder<TReq, TRes>
{
    public const int DefaultCapacity = 16;
    public const int DefaultMaxPendingPerRequester = 1;

    private readonly int _capacity;
    private readonly int _maxPendingPerRequester;
    private readonly ArbitrationPolicy _policy;
    private readonly List<string> _requesters = [];
    private readonly HashSet<string> _requesterSet = new(StringComparer.Ordinal);
    private readonly List<QueuedRequest> _queue = [];
    private readonly Dictionary<long, CompletedEntry> _results = [];
    private readonly Dictionary<string, int> _perRequesterPending = new(StringComparer.Ordinal);

    private long _nextRequestId;
    private ActiveRequest? _active;
    private string? _lastServedRequesterId;
    private ResourceArbiterSnapshot _snapshot;

    public ResourceArbiter(
        int capacity = DefaultCapacity,
        int maxPendingPerRequester = DefaultMaxPendingPerRequester,
        ArbitrationPolicy policy = ArbitrationPolicy.PriorityFifo)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPendingPerRequester);
        if (maxPendingPerRequester > capacity)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPendingPerRequester),
                $"MaxPendingPerRequester ({maxPendingPerRequester}) 不可大於 Capacity ({capacity})。");
        }

        _capacity = capacity;
        _maxPendingPerRequester = maxPendingPerRequester;
        _policy = policy;
        _snapshot = CreateSnapshot();
    }

    public int Capacity => _capacity;

    public int MaxPendingPerRequester => _maxPendingPerRequester;

    public ArbitrationPolicy Policy => _policy;

    public bool IsBusy => _active.HasValue;

    public int PendingCount => _queue.Count;

    public ResourceArbiterSnapshot CurrentSnapshot => Volatile.Read(ref _snapshot);

    public IResourceRequester<TReq, TRes> CreateRequester(string requesterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requesterId);
        if (!_requesterSet.Add(requesterId))
            throw new ArgumentException($"RequesterId '{requesterId}' 已註冊。", nameof(requesterId));

        _requesters.Add(requesterId);
        return new RequesterHandle(this, requesterId);
    }

    public bool IsRequestActive(long requestId) =>
        _active is { } active && active.RequestId == requestId;

    public bool TryAccept(
        out long requestId,
        [MaybeNullWhen(false)] out string requesterId,
        [MaybeNullWhen(false)] out TReq command)
    {
        if (_active.HasValue || _queue.Count == 0)
        {
            requestId = 0;
            requesterId = default;
            command = default;
            return false;
        }

        var nextIndex = SelectNextQueueIndex();
        var chosen = _queue[nextIndex];
        _queue.RemoveAt(nextIndex);

        _active = new ActiveRequest(chosen.RequestId, chosen.RequesterId, chosen.Command);
        _lastServedRequesterId = chosen.RequesterId;
        PublishSnapshot();

        requestId = chosen.RequestId;
        requesterId = chosen.RequesterId;
        command = chosen.Command;
        return true;
    }

    public bool Complete(long requestId, TRes result) =>
        FinishActive(requestId, ArbiterRequestState.Completed, new ResourceOutcome<TRes>(true, result, null));

    public bool Fail(long requestId, string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return FinishActive(requestId, ArbiterRequestState.Faulted, new ResourceOutcome<TRes>(false, default, error));
    }

    public void Reset()
    {
        _queue.Clear();
        _active = null;
        _results.Clear();
        _perRequesterPending.Clear();
        _lastServedRequesterId = null;
        PublishSnapshot();
    }

    private int TotalLiveCount => _queue.Count + (_active.HasValue ? 1 : 0) + _results.Count;

    private int GetRequesterPendingCount(string requesterId) =>
        _perRequesterPending.GetValueOrDefault(requesterId, 0);

    private ArbiterRequestState GetRequestStateForRequester(string requesterId, long requestId)
    {
        if (_active is { } active
            && active.RequestId == requestId
            && string.Equals(active.RequesterId, requesterId, StringComparison.Ordinal))
        {
            return ArbiterRequestState.Busy;
        }

        for (var i = 0; i < _queue.Count; i++)
        {
            var queued = _queue[i];
            if (queued.RequestId == requestId
                && string.Equals(queued.RequesterId, requesterId, StringComparison.Ordinal))
            {
                return ArbiterRequestState.Queued;
            }
        }

        if (_results.TryGetValue(requestId, out var completed)
            && string.Equals(completed.RequesterId, requesterId, StringComparison.Ordinal))
        {
            return completed.State;
        }

        return ArbiterRequestState.Unknown;
    }

    private bool TryEnqueue(string requesterId, TReq command, int priority, out long requestId)
    {
        if (TotalLiveCount >= _capacity || GetRequesterPendingCount(requesterId) >= _maxPendingPerRequester)
        {
            requestId = 0;
            return false;
        }

        requestId = ++_nextRequestId;
        _queue.Add(new QueuedRequest(requestId, requesterId, command, priority));
        _perRequesterPending[requesterId] = GetRequesterPendingCount(requesterId) + 1;
        PublishSnapshot();
        return true;
    }

    private bool TryTakeResultForRequester(
        string requesterId,
        long expectedRequestId,
        out ResourceOutcome<TRes> outcome)
    {
        if (_results.TryGetValue(expectedRequestId, out var entry)
            && string.Equals(entry.RequesterId, requesterId, StringComparison.Ordinal))
        {
            _results.Remove(expectedRequestId);
            DecrementPending(requesterId);
            outcome = entry.Outcome;
            PublishSnapshot();
            return true;
        }

        outcome = default;
        return false;
    }

    private bool CancelForRequester(string requesterId, long expectedRequestId)
    {
        if (_active is { } active
            && active.RequestId == expectedRequestId
            && string.Equals(active.RequesterId, requesterId, StringComparison.Ordinal))
        {
            _active = null;
            DecrementPending(requesterId);
            PublishSnapshot();
            return true;
        }

        for (var i = 0; i < _queue.Count; i++)
        {
            var queued = _queue[i];
            if (queued.RequestId == expectedRequestId
                && string.Equals(queued.RequesterId, requesterId, StringComparison.Ordinal))
            {
                _queue.RemoveAt(i);
                DecrementPending(requesterId);
                PublishSnapshot();
                return true;
            }
        }

        if (_results.TryGetValue(expectedRequestId, out var entry)
            && string.Equals(entry.RequesterId, requesterId, StringComparison.Ordinal))
        {
            _results.Remove(expectedRequestId);
            DecrementPending(requesterId);
            PublishSnapshot();
            return true;
        }

        return false;
    }

    private bool FinishActive(long requestId, ArbiterRequestState terminalState, ResourceOutcome<TRes> outcome)
    {
        if (_active is not { } active || active.RequestId != requestId)
            return false;

        _active = null;
        _results[requestId] = new CompletedEntry(active.RequesterId, terminalState, outcome);
        PublishSnapshot();
        return true;
    }

    private int SelectNextQueueIndex()
    {
        var maxPriority = int.MinValue;
        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].Priority > maxPriority)
                maxPriority = _queue[i].Priority;
        }

        if (_policy == ArbitrationPolicy.FairRoundRobin && _lastServedRequesterId is not null)
        {
            var lastIdx = _requesters.IndexOf(_lastServedRequesterId);
            if (lastIdx >= 0)
            {
                for (var offset = 1; offset <= _requesters.Count; offset++)
                {
                    var candidate = _requesters[(lastIdx + offset) % _requesters.Count];
                    for (var i = 0; i < _queue.Count; i++)
                    {
                        var item = _queue[i];
                        if (item.Priority == maxPriority
                            && string.Equals(item.RequesterId, candidate, StringComparison.Ordinal))
                        {
                            return i;
                        }
                    }
                }
            }
        }

        for (var i = 0; i < _queue.Count; i++)
        {
            if (_queue[i].Priority == maxPriority)
                return i;
        }

        return 0;
    }

    private void DecrementPending(string requesterId)
    {
        var next = GetRequesterPendingCount(requesterId) - 1;
        if (next <= 0)
            _perRequesterPending.Remove(requesterId);
        else
            _perRequesterPending[requesterId] = next;
    }

    private void PublishSnapshot() => Volatile.Write(ref _snapshot, CreateSnapshot());

    private ResourceArbiterSnapshot CreateSnapshot() =>
        new(
            _active.HasValue,
            _active?.RequestId,
            _active?.RequesterId,
            _queue.Count,
            _results.Count,
            _capacity);

    private readonly record struct QueuedRequest(long RequestId, string RequesterId, TReq Command, int Priority);

    private readonly record struct ActiveRequest(long RequestId, string RequesterId, TReq Command);

    private readonly record struct CompletedEntry(
        string RequesterId,
        ArbiterRequestState State,
        ResourceOutcome<TRes> Outcome);

    private sealed class RequesterHandle(ResourceArbiter<TReq, TRes> owner, string requesterId)
        : IResourceRequester<TReq, TRes>
    {
        public string RequesterId => requesterId;

        public int PendingCount => owner.GetRequesterPendingCount(requesterId);

        public ArbiterRequestState GetRequestState(long requestId) =>
            owner.GetRequestStateForRequester(requesterId, requestId);

        public bool TryRequest(TReq command, out long requestId, int priority = 0) =>
            owner.TryEnqueue(requesterId, command, priority, out requestId);

        public bool TryTakeResult(long expectedRequestId, out ResourceOutcome<TRes> outcome) =>
            owner.TryTakeResultForRequester(requesterId, expectedRequestId, out outcome);

        public bool Cancel(long expectedRequestId) =>
            owner.CancelForRequester(requesterId, expectedRequestId);
    }
}
