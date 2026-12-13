using System.Collections.Concurrent;
using System.Threading.Channels;
using StateMachine.Core;
using StateMachine.Supervisory.Internal.Actors;

namespace StateMachine.Supervisory.Internal;

internal sealed class ControlPlaneBridge : IAsyncDisposable
{
    private readonly ScanCoordinator _coordinator;
    private readonly FaultPolicy _faultPolicy;
    private readonly TimeProvider _timeProvider;
    private readonly Action<object> _sendToSupervisor;
    private readonly Channel<BridgeEnvelope> _channel;
    private readonly ConcurrentQueue<Action> _downlinkActions = new();
    private readonly Dictionary<StateMachineInstance, ObservedStationState> _lastStates = new();
    private readonly object _stationCacheGate = new();
    private readonly Task _pumpTask;

    private readonly Action? _previousOnBeforeScan;
    private readonly Action? _previousOnAfterScan;
    private readonly Action<InterruptSignal>? _previousOnSafetyAbort;
    private readonly Action? _previousOnReset;

    private long _droppedEventCount;
    private int _disposed;

    public ControlPlaneBridge(
        ScanCoordinator coordinator,
        int channelCapacity,
        FaultPolicy faultPolicy,
        TimeProvider timeProvider,
        Action<object> sendToSupervisor)
    {
        _coordinator = coordinator;
        _faultPolicy = faultPolicy;
        _timeProvider = timeProvider;
        _sendToSupervisor = sendToSupervisor;

        lock (_stationCacheGate)
        {
            foreach (var station in coordinator.Stations)
                _lastStates[station] = new(station.State, station.FaultCode, station.FaultMessage);
        }

        _channel = Channel.CreateBounded<BridgeEnvelope>(
            new BoundedChannelOptions(channelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            HandleDroppedItem);

        _previousOnBeforeScan = coordinator.OnBeforeScan;
        _previousOnAfterScan = coordinator.OnAfterScan;
        _previousOnSafetyAbort = coordinator.OnSafetyAbort;
        _previousOnReset = coordinator.OnReset;

        coordinator.OnBeforeScan = HandleBeforeScan;
        coordinator.OnAfterScan = HandleAfterScan;
        coordinator.OnSafetyAbort = HandleSafetyAbort;
        coordinator.OnReset = HandleReset;

        _pumpTask = Task.Run(PumpLoopAsync);
    }

    public long DroppedEventCount => Interlocked.Read(ref _droppedEventCount);

    public void EnqueueControlAction(Action action) => _downlinkActions.Enqueue(action);

    public bool TryPublishEvent(SupervisoryEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return false;

        return _channel.Writer.TryWrite(new BridgeEnvelope.UserEvent(evt));
    }

    public Task FlushEventsAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Volatile.Read(ref _disposed) != 0)
        {
            tcs.TrySetCanceled(ct);
            return tcs.Task;
        }

        if (!_channel.Writer.TryWrite(new BridgeEnvelope.FlushBarrier(tcs)))
        {
            _sendToSupervisor(new FlushBarrierMsg(tcs));
            return tcs.Task;
        }

        if (ct.CanBeCanceled)
        {
            ct.Register(
                static state => ((TaskCompletionSource)state!).TrySetCanceled(),
                tcs);
        }

        return tcs.Task;
    }

    public void ResetObservedStates()
    {
        lock (_stationCacheGate)
        {
            _lastStates.Clear();
            foreach (var station in _coordinator.Stations)
                _lastStates[station] = new(station.State, station.FaultCode, station.FaultMessage);
        }
    }

    public static void ApplyFaultPolicyToPeers(
        IReadOnlyList<StateMachineInstance> stations,
        StateMachineInstance faultedStation,
        FaultPolicy policy)
    {
        if (policy == FaultPolicy.ContinueOtherStations)
            return;

        for (var i = 0; i < stations.Count; i++)
        {
            var peer = stations[i];
            if (ReferenceEquals(peer, faultedStation))
                continue;

            if (policy == FaultPolicy.AbortOtherStations)
                peer.Abort($"SystemFault:{faultedStation.Name}");
            else if (policy == FaultPolicy.PauseOtherStations)
                peer.Pause();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _coordinator.OnBeforeScan = _previousOnBeforeScan;
        _coordinator.OnAfterScan = _previousOnAfterScan;
        _coordinator.OnSafetyAbort = _previousOnSafetyAbort;
        _coordinator.OnReset = _previousOnReset;

        _channel.Writer.TryComplete();
        await _pumpTask.ConfigureAwait(false);
    }

    private void HandleBeforeScan()
    {
        while (_downlinkActions.TryDequeue(out var action))
            action();

        _previousOnBeforeScan?.Invoke();
    }

    private void HandleAfterScan()
    {
        _previousOnAfterScan?.Invoke();

        var stations = _coordinator.Stations;
        List<StationTransitionInfo>? transitions = null;
        var allCompleted = stations.Count > 0;
        var now = _timeProvider.GetUtcNow();

        lock (_stationCacheGate)
        {
            for (var i = 0; i < stations.Count; i++)
            {
                var station = stations[i];
                if (station.State == MachineRunState.Faulted &&
                    (!_lastStates.TryGetValue(station, out var prev) || prev.State != MachineRunState.Faulted))
                {
                    ApplyFaultPolicyToPeers(stations, station, _faultPolicy);
                    break;
                }
            }

            for (var i = 0; i < stations.Count; i++)
            {
                var station = stations[i];
                var current = new ObservedStationState(station.State, station.FaultCode, station.FaultMessage);
                if (current.State != MachineRunState.Completed)
                    allCompleted = false;

                if (!_lastStates.TryGetValue(station, out var previous))
                    previous = new(MachineRunState.Idle, null, null);

                if (previous != current)
                {
                    _lastStates[station] = current;
                    transitions ??= [];
                    transitions.Add(new(
                        station.Name,
                        previous.State,
                        current.State,
                        current.FaultCode,
                        current.FaultMessage,
                        now));
                }
            }
        }

        if (transitions is not null || allCompleted)
            _channel.Writer.TryWrite(new BridgeEnvelope.ControlCycleObserved(transitions ?? [], allCompleted));
    }

    private void HandleSafetyAbort(InterruptSignal signal)
    {
        _previousOnSafetyAbort?.Invoke(signal);
        _channel.Writer.TryWrite(new BridgeEnvelope.SafetyAborted(signal, _timeProvider.GetUtcNow()));
    }

    private void HandleReset()
    {
        _previousOnReset?.Invoke();
        ResetObservedStates();
    }

    private void HandleDroppedItem(BridgeEnvelope dropped)
    {
        if (dropped is BridgeEnvelope.FlushBarrier barrier)
        {
            _sendToSupervisor(new FlushBarrierMsg(barrier.Completion));
            return;
        }

        Interlocked.Increment(ref _droppedEventCount);
    }

    private async Task PumpLoopAsync()
    {
        var reader = _channel.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            while (reader.TryRead(out var envelope))
            {
                switch (envelope)
                {
                    case BridgeEnvelope.UserEvent userEvt:
                        _sendToSupervisor(new PublishSupervisoryEventMsg(userEvt.Payload));
                        break;
                    case BridgeEnvelope.ControlCycleObserved observed:
                        _sendToSupervisor(new ControlCycleObservedMsg(observed.Transitions, observed.AllCompleted));
                        break;
                    case BridgeEnvelope.SafetyAborted aborted:
                        _sendToSupervisor(new SafetyAbortedObservedMsg(aborted.Signal, aborted.Timestamp));
                        break;
                    case BridgeEnvelope.FlushBarrier barrier:
                        _sendToSupervisor(new FlushBarrierMsg(barrier.Completion));
                        break;
                }
            }
        }
    }

    private readonly record struct ObservedStationState(
        MachineRunState State,
        string? FaultCode,
        string? FaultMessage);
}

internal abstract record BridgeEnvelope
{
    public sealed record UserEvent(SupervisoryEvent Payload) : BridgeEnvelope;

    public sealed record ControlCycleObserved(
        IReadOnlyList<StationTransitionInfo> Transitions,
        bool AllCompleted) : BridgeEnvelope;

    public sealed record SafetyAborted(
        InterruptSignal Signal,
        DateTimeOffset Timestamp) : BridgeEnvelope;

    public sealed record FlushBarrier(TaskCompletionSource Completion) : BridgeEnvelope;
}

internal sealed record StationTransitionInfo(
    string StationName,
    MachineRunState PreviousState,
    MachineRunState CurrentState,
    string? FaultCode,
    string? FaultMessage,
    DateTimeOffset Timestamp);
