using Avalonia.Threading;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia;

/// <summary>
/// Pulls immutable snapshots from <see cref="ScanCoordinator"/> on the UI thread
/// (~30fps) and fans them out to matching documents. The scan thread is never
/// touched; only the already-published snapshot is read.
/// </summary>
public sealed class RuntimeSnapshotPoller : IDisposable
{
    private readonly ScanCoordinator _coordinator;
    private readonly List<GraphDocumentViewModel> _documents = [];
    private DispatcherTimer? _timer;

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

    private void OnTick(object? sender, EventArgs e)
    {
        var system = _coordinator.CurrentSnapshot;
        if (system is null)
            return;

        foreach (var document in _documents)
        {
            var station = system.Stations.FirstOrDefault(s =>
                string.Equals(s.MachineName, document.Name, StringComparison.Ordinal));
            if (station is not null)
                document.ApplySnapshot(station);
        }
    }

    public void Dispose() => Stop();
}