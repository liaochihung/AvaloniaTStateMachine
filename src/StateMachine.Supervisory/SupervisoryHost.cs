using System.Collections.Concurrent;
using Proto;
using StateMachine.Core;
using StateMachine.Supervisory.Internal;
using StateMachine.Supervisory.Internal.Actors;

namespace StateMachine.Supervisory;

/// <summary>
/// 通用上層主控與監督宿主（Deep Module 門面）：
/// 內部以 Proto.Actor 管理整機狀態、警報與事件匯流排，對外完全隱藏 Actor 實作細節。
/// </summary>
public sealed class SupervisoryHost : IAsyncDisposable
{
    private readonly ScanCoordinator _coordinator;
    private readonly SupervisoryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<Guid, Action<SupervisoryEvent>> _subscribers = new();
    private readonly ActorSystem _actorSystem;
    private readonly PID _rootPid;
    private readonly ControlPlaneBridge _bridge;
    private SupervisorySnapshot _currentSnapshot;
    private int _disposed;

    public SupervisoryHost(ScanCoordinator coordinator, SupervisoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(coordinator);

        _coordinator = coordinator;
        _options = options ?? new SupervisoryOptions();
        _timeProvider = _options.TimeProvider ?? TimeProvider.System;
        _currentSnapshot = new SupervisorySnapshot(
            SystemState.Standby,
            SystemMode.Auto,
            [],
            [],
            0,
            coordinator.CurrentSnapshot,
            _timeProvider.GetUtcNow(),
            SupervisoryStateMachine.EvaluateCapabilities(
                SystemState.Standby,
                SystemMode.Auto,
                coordinator.Stations.Count,
                hasActiveBlockingAlarms: false,
                hasUnacknowledgedBlockingAlarms: false));

        _actorSystem = new ActorSystem();
        var rootProps = Props.FromProducer(() =>
                new SupervisorRootActor(
                    _coordinator,
                    _options,
                    _timeProvider,
                    _subscribers,
                    () => _bridge?.DroppedEventCount ?? 0,
                    () => _bridge?.SyncObservedStates(),
                    PublishSnapshot))
            .WithChildSupervisorStrategy(SupervisorRootActor.DefaultStrategy);
        _rootPid = _actorSystem.Root.Spawn(rootProps);
        _bridge = new ControlPlaneBridge(
            _coordinator,
            _options.EventChannelCapacity,
            _options.FaultPolicy,
            _timeProvider,
            SendToRoot);
    }

    public SupervisorySnapshot CurrentSnapshot
    {
        get
        {
            ThrowIfDisposed();
            var snapshot = Volatile.Read(ref _currentSnapshot);
            var liveControl = _coordinator.CurrentSnapshot;
            return ReferenceEquals(snapshot.ControlSnapshot, liveControl)
                ? snapshot
                : snapshot with { ControlSnapshot = liveControl };
        }
    }

    public Task<SupervisorySnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
        RequestRootAsync<SupervisorySnapshot>(new GetSnapshotMsg(), ct);

    public Task<CommandResult> StartAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new StartCommandMsg(), ct);

    public Task<CommandResult> PauseAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new PauseCommandMsg(), ct);

    public Task<CommandResult> ResumeAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new ResumeCommandMsg(), ct);

    public Task<CommandResult> StepOnceAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new StepOnceCommandMsg(), ct);

    public Task<CommandResult> StopAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new StopCommandMsg(), ct);

    public Task<CommandResult> ResetAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new ResetCommandMsg(), ct);

    public Task<CommandResult> SetModeAsync(SystemMode mode, CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new SetModeCommandMsg(mode), ct);

    public Task<CommandResult> TriggerEmergencyStopAsync(string reason, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ct.ThrowIfCancellationRequested();

        _coordinator.TriggerInterrupt(InterruptSignal.EStop);
        return RequestRootAsync<CommandResult>(new EmergencyStopCommandMsg(reason), ct);
    }

    public void EnqueueControlAction(Action action)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(action);
        _bridge.EnqueueControlAction(action);
    }

    public Task<AlarmRecord> RaiseAlarmAsync(
        string source,
        string code,
        string message,
        AlarmSeverity severity,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return RequestRootAsync<AlarmRecord>(new RaiseAlarmInternalMsg(source, code, message, severity), ct);
    }

    public Task<CommandResult> AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new AcknowledgeAlarmInternalMsg(alarmId), ct);

    public Task<CommandResult> AcknowledgeAllAlarmsAsync(CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new AcknowledgeAllAlarmsInternalMsg(), ct);

    public Task<CommandResult> ClearAlarmAsync(Guid alarmId, CancellationToken ct = default) =>
        RequestRootAsync<CommandResult>(new ClearAlarmInternalMsg(alarmId), ct);

    public IDisposable Subscribe(Action<SupervisoryEvent> handler)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(handler);

        var id = Guid.NewGuid();
        _subscribers[id] = handler;
        return new Subscription(_subscribers, id);
    }

    public bool TryPublishEvent(SupervisoryEvent evt)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(evt);
        return _bridge.TryPublishEvent(evt);
    }

    public Task FlushEventsAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        return _bridge.FlushEventsAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _bridge.DisposeAsync().ConfigureAwait(false);
        await _actorSystem.Root.StopAsync(_rootPid).ConfigureAwait(false);
        await _actorSystem.ShutdownAsync().ConfigureAwait(false);
        _subscribers.Clear();
    }

    private void SendToRoot(object message)
    {
        if (_rootPid is not null)
            _actorSystem.Root.Send(_rootPid, message);
    }

    private async Task<T> RequestRootAsync<T>(object message, CancellationToken ct)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        using var timeoutCts = new CancellationTokenSource(_options.CommandTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        return await _actorSystem.Root.RequestAsync<T>(_rootPid, message, linkedCts.Token).ConfigureAwait(false);
    }

    private void PublishSnapshot(SupervisorySnapshot snapshot) => Volatile.Write(ref _currentSnapshot, snapshot);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private sealed class Subscription(
        ConcurrentDictionary<Guid, Action<SupervisoryEvent>> subscribers,
        Guid id) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                subscribers.TryRemove(id, out _);
        }
    }
}
