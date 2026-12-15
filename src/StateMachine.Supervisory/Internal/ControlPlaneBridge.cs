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
    private readonly Channel<BridgeEnvelope> _controlChannel;
    private readonly Channel<SupervisoryEvent> _telemetryChannel;
    private readonly Channel<Action> _downlinkActions;
    private readonly Dictionary<StateMachineInstance, ObservedStationState> _lastStates = new();
    private readonly object _stationCacheGate = new();
    private readonly Task _pumpTask;
    private bool _wasAllCompleted;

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

        SyncObservedStates();

        _controlChannel = Channel.CreateUnbounded<BridgeEnvelope>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });

        _telemetryChannel = Channel.CreateBounded<SupervisoryEvent>(
            new BoundedChannelOptions(channelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            _ => Interlocked.Increment(ref _droppedEventCount));

        _downlinkActions = Channel.CreateBounded<Action>(
            new BoundedChannelOptions(Math.Max(channelCapacity, 256))
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            });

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

    public void EnqueueControlAction(Action action) => _downlinkActions.Writer.TryWrite(action);

    public bool TryPublishEvent(SupervisoryEvent evt)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return false;

        return _telemetryChannel.Writer.TryWrite(evt);
    }

    public Task FlushEventsAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled(ct);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Volatile.Read(ref _disposed) != 0)
        {
            tcs.TrySetCanceled(ct);
            return tcs.Task;
        }

        if (!_controlChannel.Writer.TryWrite(new BridgeEnvelope.FlushBarrier(tcs)))
            _sendToSupervisor(new FlushBarrierMsg(tcs));

        return ct.CanBeCanceled ? AwaitWithCancellationAsync(tcs, ct) : tcs.Task;
    }

    public void ResetObservedStates() => SyncObservedStates();

    public void SyncObservedStates()
    {
        var stations = _coordinator.Stations;
        var allCompleted = stations.Count > 0;
        lock (_stationCacheGate)
        {
            _lastStates.Clear();
            foreach (var station in stations)
            {
                if (station.State != MachineRunState.Completed)
                    allCompleted = false;
                _lastStates[station] = new(station.State, station.FaultCode, station.FaultMessage);
            }

            _wasAllCompleted = allCompleted;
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

        _downlinkActions.Writer.TryComplete();
        _controlChannel.Writer.TryComplete();
        _telemetryChannel.Writer.TryComplete();
        await _pumpTask.ConfigureAwait(false);
    }

    private void HandleBeforeScan()
    {
        while (_downlinkActions.Reader.TryRead(out var action))
        {
            try
            {
                action();
            }
            catch
            {
                // Isolate downlink action faults so remaining queued actions and _previousOnBeforeScan still run.
            }
        }

        _previousOnBeforeScan?.Invoke();
    }

    private void HandleAfterScan()
    {
        _previousOnAfterScan?.Invoke();

        var stations = _coordinator.Stations;
        List<StationTransitionInfo>? transitions = null;
        var allCompleted = stations.Count > 0;
        var now = _timeProvider.GetUtcNow();

        var newlyAllCompleted = false;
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

            newlyAllCompleted = allCompleted && !_wasAllCompleted;
            _wasAllCompleted = allCompleted;
        }

        if (transitions is not null || newlyAllCompleted)
            _controlChannel.Writer.TryWrite(new BridgeEnvelope.ControlCycleObserved(transitions ?? [], allCompleted));
    }

    private void HandleSafetyAbort(InterruptSignal signal)
    {
        _previousOnSafetyAbort?.Invoke(signal);
        _controlChannel.Writer.TryWrite(new BridgeEnvelope.SafetyAborted(signal, _timeProvider.GetUtcNow()));
    }

    private void HandleReset()
    {
        _previousOnReset?.Invoke();
        ResetObservedStates();
    }

    private static async Task AwaitWithCancellationAsync(TaskCompletionSource tcs, CancellationToken ct)
    {
        using var reg = ct.Register(
            static (state, token) => ((TaskCompletionSource)state!).TrySetCanceled(token),
            tcs);
        await tcs.Task.ConfigureAwait(false);
    }

    private async Task PumpLoopAsync()
    {
        var controlReader = _controlChannel.Reader;
        var telemetryReader = _telemetryChannel.Reader;
        var controlDone = false;
        var telemetryDone = false;
        Task<bool>? controlWait = null;
        Task<bool>? telemetryWait = null;

        while (!controlDone || !telemetryDone)
        {
            DrainPending(controlReader, telemetryReader);

            if (!controlDone)
            {
                controlWait ??= controlReader.WaitToReadAsync().AsTask();
                if (controlWait.IsCompleted)
                {
                    if (!await controlWait.ConfigureAwait(false))
                        controlDone = true;
                    controlWait = null;
                    continue;
                }
            }

            if (!telemetryDone)
            {
                telemetryWait ??= telemetryReader.WaitToReadAsync().AsTask();
                if (telemetryWait.IsCompleted)
                {
                    if (!await telemetryWait.ConfigureAwait(false))
                        telemetryDone = true;
                    telemetryWait = null;
                    continue;
                }
            }

            if (controlDone && telemetryDone)
                break;

            if (!controlDone && !telemetryDone)
            {
                var finished = await Task.WhenAny(controlWait!, telemetryWait!).ConfigureAwait(false);
                if (ReferenceEquals(finished, controlWait))
                {
                    var task = controlWait!;
                    controlWait = null;
                    controlDone = !await task.ConfigureAwait(false);
                }
                else
                {
                    var task = telemetryWait!;
                    telemetryWait = null;
                    telemetryDone = !await task.ConfigureAwait(false);
                }
            }
            else if (!controlDone)
            {
                var task = controlWait!;
                controlWait = null;
                controlDone = !await task.ConfigureAwait(false);
            }
            else
            {
                var task = telemetryWait!;
                telemetryWait = null;
                telemetryDone = !await task.ConfigureAwait(false);
            }
        }
    }

    private void DrainPending(
        ChannelReader<BridgeEnvelope> controlReader,
        ChannelReader<SupervisoryEvent> telemetryReader)
    {
        while (controlReader.TryRead(out var controlEnvelope))
            DispatchControlEnvelope(controlEnvelope, telemetryReader);

        while (telemetryReader.TryRead(out var evt))
        {
            _sendToSupervisor(new PublishSupervisoryEventMsg(evt));
            while (controlReader.TryRead(out var controlEnvelope))
                DispatchControlEnvelope(controlEnvelope, telemetryReader);
        }
    }

    private void DispatchControlEnvelope(
        BridgeEnvelope envelope,
        ChannelReader<SupervisoryEvent> telemetryReader)
    {
        switch (envelope)
        {
            case BridgeEnvelope.ControlCycleObserved observed:
                _sendToSupervisor(new ControlCycleObservedMsg(observed.Transitions, observed.AllCompleted));
                break;
            case BridgeEnvelope.SafetyAborted aborted:
                _sendToSupervisor(new SafetyAbortedObservedMsg(aborted.Signal, aborted.Timestamp));
                break;
            case BridgeEnvelope.FlushBarrier barrier:
                while (telemetryReader.TryRead(out var evt))
                    _sendToSupervisor(new PublishSupervisoryEventMsg(evt));
                _sendToSupervisor(new FlushBarrierMsg(barrier.Completion));
                break;
        }
    }

    private readonly record struct ObservedStationState(
        MachineRunState State,
        string? FaultCode,
        string? FaultMessage);
}

internal abstract record BridgeEnvelope
{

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
