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
    private DispatcherTimer? _timer;

    public event Action<SystemRuntimeSnapshot>? SystemSnapshotAvailable;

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

    public void ApplySystemSnapshot(SystemRuntimeSnapshot system)
    {
        ArgumentNullException.ThrowIfNull(system);

        var byName = new Dictionary<string, MachineRuntimeSnapshot>(StringComparer.Ordinal);
        CollectSnapshots(system, byName);

        foreach (var document in _documents)
        {
            if (byName.TryGetValue(document.Name, out var snapshot))
                document.ApplySnapshot(snapshot);
            else
                document.ClearRuntimeHighlight();
        }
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
        ApplySystemSnapshot(system);
        SystemSnapshotAvailable?.Invoke(system);
    }

    public void Dispose() => Stop();
}