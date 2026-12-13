using Avalonia.Threading;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia;

/// <summary>
/// Pulls immutable snapshots from <see cref="ScanCoordinator"/> on the UI thread
/// (~30fps) and fans them out to matching documents. Nested ActiveSubMachine
/// snapshots are expanded recursively so second-level sub-machine canvases also
/// receive highlights; documents whose machine is not currently active get their
/// runtime highlight cleared. The scan thread is never touched; only the
/// already-published snapshot is read.
/// </summary>
public sealed class RuntimeSnapshotPoller : IDisposable
{
    private readonly ScanCoordinator _coordinator;
    private readonly List<GraphDocumentViewModel> _documents = [];
    private readonly Dictionary<string, MachineRuntimeSnapshot> _byName = new(StringComparer.Ordinal);
    private DispatcherTimer? _timer;

    public event Action<SystemRuntimeSnapshot>? SystemSnapshotAvailable;
    internal event Action<SystemRuntimeSnapshot, IReadOnlyDictionary<string, MachineRuntimeSnapshot>>? SystemSnapshotIndexed;

    public RuntimeSnapshotPoller(ScanCoordinator coordinator, IEnumerable<GraphDocumentViewModel> documents)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(documents);
        _coordinator = coordinator;
        _documents.AddRange(documents);
    }

    public RuntimeSnapshotPoller(ScanCoordinator coordinator, params GraphDocumentViewModel[] documents)
        : this(coordinator, (IEnumerable<GraphDocumentViewModel>)documents)
    {
    }

    public TimeSpan Interval
    {
        get => _timer?.Interval ?? DefaultInterval;
        set
        {
            if (_timer is not null)
                _timer.Interval = value;
        }
    }

    public static TimeSpan DefaultInterval { get; } = TimeSpan.FromMilliseconds(1000.0 / 30.0);

    /// <summary>輪詢計時器目前是否正在運行。</summary>
    public bool IsRunning => _timer is not null;

    public void AddDocument(GraphDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!_documents.Contains(document))
            _documents.Add(document);
    }

    public void Start()
    {
        if (_timer is not null)
            return;
        _timer = new DispatcherTimer { Interval = DefaultInterval };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public void Stop()
    {
        if (_timer is null)
            return;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    public void ApplySystemSnapshot(SystemRuntimeSnapshot system) =>
        ApplySystemSnapshotAndIndex(system);

    internal IReadOnlyDictionary<string, MachineRuntimeSnapshot> ApplySystemSnapshotAndIndex(SystemRuntimeSnapshot system)
    {
        ArgumentNullException.ThrowIfNull(system);

        _byName.Clear();
        CollectSnapshots(system, _byName);

        foreach (var document in _documents)
        {
            if (_byName.TryGetValue(document.Name, out var snapshot))
                document.ApplySnapshot(snapshot);
            else
                document.ClearRuntimeHighlight();
        }

        return _byName;
    }

    internal static void CollectSnapshots(
        SystemRuntimeSnapshot system,
        Dictionary<string, MachineRuntimeSnapshot> byName)
    {
        foreach (var station in system.Stations)
        {
            byName.TryAdd(station.MachineName, station);
            var sub = station.ActiveSubMachine;
            while (sub is not null)
            {
                byName.TryAdd(sub.MachineName, sub);
                sub = sub.ActiveSubMachine;
            }
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var system = _coordinator.CurrentSnapshot;
        if (system is null)
            return;
        var indexed = ApplySystemSnapshotAndIndex(system);
        SystemSnapshotAvailable?.Invoke(system);
        SystemSnapshotIndexed?.Invoke(system, indexed);
    }

    public void Dispose() => Stop();
}