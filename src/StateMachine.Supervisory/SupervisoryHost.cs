using Proto;
using StateMachine.Core;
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
    private readonly ActorSystem _actorSystem;
    private readonly PID _rootPid;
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
            _timeProvider.GetUtcNow());

        _actorSystem = new ActorSystem();
        var rootProps = Props.FromProducer(() => new SupervisorRootActor())
            .WithChildSupervisorStrategy(SupervisorRootActor.DefaultStrategy);
        _rootPid = _actorSystem.Root.Spawn(rootProps);
    }

    public SupervisorySnapshot CurrentSnapshot
    {
        get
        {
            ThrowIfDisposed();
            return Volatile.Read(ref _currentSnapshot);
        }
    }

    public Task<SupervisorySnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Volatile.Read(ref _currentSnapshot));
    }

    public Task<CommandResult> StartAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> PauseAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> ResumeAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> StepOnceAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> StopAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> ResetAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> SetModeAsync(SystemMode mode, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> TriggerEmergencyStopAsync(string reason, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public void EnqueueControlAction(Action action)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(action);
        throw new NotImplementedException();
    }

    public Task<AlarmRecord> RaiseAlarmAsync(
        string source,
        string code,
        string message,
        AlarmSeverity severity,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> AcknowledgeAlarmAsync(Guid alarmId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> AcknowledgeAllAlarmsAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public Task<CommandResult> ClearAlarmAsync(Guid alarmId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public IDisposable Subscribe(Action<SupervisoryEvent> handler)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(handler);
        throw new NotImplementedException();
    }

    public bool TryPublishEvent(SupervisoryEvent evt)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(evt);
        throw new NotImplementedException();
    }

    public Task FlushEventsAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        throw new NotImplementedException();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await _actorSystem.Root.StopAsync(_rootPid).ConfigureAwait(false);
        await _actorSystem.ShutdownAsync().ConfigureAwait(false);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
