using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StateMachine.Avalonia.Controls;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class StateMachineWorkspaceViewModel : ObservableObject, IDisposable
{
    private ScanCoordinator? _coordinator;
    private RuntimeSnapshotPoller? _poller;
    private SystemRuntimeSnapshot? _lastSystem;

    public ObservableCollection<GraphDocumentViewModel> Documents { get; } = [];
    public ObservableCollection<MachineTreeItemViewModel> Tree { get; } = [];
    public ObservableCollection<MachineTreeItemViewModel> TreeItems { get; } = [];
    public ObservableCollection<WorkspacePaneViewModel> Panes { get; } = [];
    public ObservableCollection<TransitionRecord> RecentTransitions { get; } = [];

    public event EventHandler<OpenCodeRequestedEventArgs>? OpenCodeRequested;

    [ObservableProperty]
    private WorkspaceLayoutMode _layoutMode = WorkspaceLayoutMode.Single;

    [ObservableProperty]
    private EditorMode _editorMode;

    [ObservableProperty]
    private WorkspacePaneViewModel? _activePane;

    [ObservableProperty]
    private GraphDocumentViewModel? _activeDocument;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInterruptText))]
    private string? _activeDocumentState;

    [ObservableProperty]
    private NodeViewModel? _connectionSource;

    [ObservableProperty]
    private NodeViewModel? _connectionTarget;

    [ObservableProperty]
    private string? _connectionPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TickCountText))]
    private long _tickCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastScanTimeText))]
    private double _lastScanTimeMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxScanTimeText))]
    private double _maxScanTimeMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvgScanTimeText))]
    private double _avgScanTimeMs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInterruptText))]
    private InterruptSignal _activeInterrupt;

    public bool IsDesignMode => EditorMode == EditorMode.Design;
    public bool IsMonitorMode => EditorMode == EditorMode.Monitor;
    public WorkspacePaneViewModel? Pane0 => Panes.Count > 0 ? Panes[0] : null;
    public WorkspacePaneViewModel? Pane1 => Panes.Count > 1 ? Panes[1] : null;
    public WorkspacePaneViewModel? Pane2 => Panes.Count > 2 ? Panes[2] : null;
    public string LastScanTimeText => $"{LastScanTimeMs:F2} ms";
    public string MaxScanTimeText => $"{MaxScanTimeMs:F2} ms";
    public string AvgScanTimeText => $"{AvgScanTimeMs:F2} ms";
    public string TickCountText => TickCount.ToString("N0");
    public string ActiveInterruptText => ActiveInterrupt switch
    {
        InterruptSignal.EStop => "E-STOP",
        InterruptSignal.SafetyGuard => "SafetyGuard",
        _ => "None",
    };

    public StateMachineWorkspaceViewModel()
    {
        Panes.Add(new WorkspacePaneViewModel());
        ActivePane = Panes[0];
    }

    partial void OnLayoutModeChanged(WorkspaceLayoutMode value)
    {
        var count = PaneCountFor(value);
        while (Panes.Count < count)
            Panes.Add(new WorkspacePaneViewModel());
        while (Panes.Count > count)
            Panes.RemoveAt(Panes.Count - 1);
        if (ActivePane is null || !Panes.Contains(ActivePane))
            ActivePane = Panes[0];
        OnPropertyChanged(nameof(Pane0));
        OnPropertyChanged(nameof(Pane1));
        OnPropertyChanged(nameof(Pane2));
    }

    partial void OnEditorModeChanged(EditorMode value)
    {
        foreach (var document in Documents)
            document.EditorMode = value;
        OnPropertyChanged(nameof(IsDesignMode));
        OnPropertyChanged(nameof(IsMonitorMode));
    }

    partial void OnActiveDocumentChanged(GraphDocumentViewModel? value)
    {
        ConnectionSource = value?.SelectedNode;
        UpdateRecentTransitions();
    }

    // ------------------------------------------------------------
    // Registration & navigation
    // ------------------------------------------------------------

    public bool RegisterDocument(GraphDocumentViewModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (Documents.Any(d => string.Equals(d.Name, document.Name, StringComparison.Ordinal)))
            return false;

        Documents.Add(document);
        document.EditorMode = EditorMode;
        _poller?.AddDocument(document);
        BuildTree();
        return true;
    }

    public bool OpenDocument(string? name)
    {
        if (FindDocument(name) is not { } document)
            return false;

        var pane = ActivePane;
        if (pane is null)
        {
            pane = new WorkspacePaneViewModel();
            Panes.Add(pane);
        }

        pane.OpenTab(document);
        ActivePane = pane;
        ActiveDocument = document;
        return true;
    }

    public bool OpenDocumentToSide(string? name)
    {
        if (FindDocument(name) is not { } document)
            return false;

        if (LayoutMode == WorkspaceLayoutMode.Single)
            LayoutMode = WorkspaceLayoutMode.SplitHorizontal;

        var active = ActivePane ?? Panes[0];
        var side = Panes.FirstOrDefault(p => !ReferenceEquals(p, active));
        if (side is null)
        {
            side = new WorkspacePaneViewModel();
            Panes.Add(side);
        }

        side.OpenTab(document);
        ActivePane = side;
        ActiveDocument = document;
        return true;
    }

    public void OpenSubMachineSide(string? subMachineRef)
    {
        if (!string.IsNullOrWhiteSpace(subMachineRef))
            OpenDocumentToSide(subMachineRef);
    }

    public void NotifyOpenCodeRequested(string machineName, string nodeId) =>
        OpenCodeRequested?.Invoke(this, new OpenCodeRequestedEventArgs(machineName, nodeId));

    private GraphDocumentViewModel? FindDocument(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : Documents.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    private static int PaneCountFor(WorkspaceLayoutMode mode) => mode switch
    {
        WorkspaceLayoutMode.Single => 1,
        WorkspaceLayoutMode.SplitHorizontal => 2,
        WorkspaceLayoutMode.SplitVertical => 2,
        WorkspaceLayoutMode.ThreePane => 3,
        _ => 1,
    };

    private void BuildTree()
    {
        Tree.Clear();
        TreeItems.Clear();

        var items = new Dictionary<string, MachineTreeItemViewModel>(StringComparer.Ordinal);
        foreach (var document in Documents)
            items[document.Name] = new MachineTreeItemViewModel { Name = document.Name, Document = document };

        // 引用 SubMachineRef 的文件是父层；被引用的文件巢状挂在其下
        var parentName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var document in Documents)
        {
            foreach (var node in document.Nodes)
            {
                var subRef = node.SubMachineRef;
                if (subRef is null || !items.ContainsKey(subRef) || subRef == document.Name)
                    continue;
                if (parentName.ContainsKey(subRef))
                    continue;
                if (CreatesCycle(parentName, subRef, document.Name))
                    continue;
                parentName[subRef] = document.Name;
            }
        }

        foreach (var (name, item) in items)
        {
            if (parentName.ContainsKey(name))
                continue;
            Tree.Add(item);
            BuildChildren(item, parentName, items);
        }

        foreach (var root in Tree)
            FlattenWithDepth(root, 0);

        if (_lastSystem is { } system)
            UpdateTreeStates(system);
    }

    private static bool CreatesCycle(
        Dictionary<string, string> parentName,
        string childName,
        string candidateParent)
    {
        var cursor = candidateParent;
        while (parentName.TryGetValue(cursor, out var next))
        {
            if (next == childName)
                return true;
            cursor = next;
        }
        return false;
    }

    private void FlattenWithDepth(MachineTreeItemViewModel item, int depth)
    {
        item.Depth = depth;
        TreeItems.Add(item);
        foreach (var child in item.Children)
            FlattenWithDepth(child, depth + 1);
    }

    private void BuildChildren(
        MachineTreeItemViewModel item,
        Dictionary<string, string> parentName,
        Dictionary<string, MachineTreeItemViewModel> items)
    {
        foreach (var (name, child) in items)
        {
            if (parentName.TryGetValue(name, out var parent) && parent == item.Name)
            {
                item.Children.Add(child);
                BuildChildren(child, parentName, items);
            }
        }
    }

    // ------------------------------------------------------------
    // Scan coordination & telemetry
    // ------------------------------------------------------------

    public void AttachCoordinator(ScanCoordinator? coordinator)
    {
        if (_poller is not null)
        {
            _poller.SystemSnapshotAvailable -= OnSystemSnapshotAvailable;
            _poller.Dispose();
            _poller = null;
        }

        _coordinator = coordinator;
        if (coordinator is null)
            return;

        _poller = new RuntimeSnapshotPoller(coordinator, Documents);
        _poller.SystemSnapshotAvailable += OnSystemSnapshotAvailable;
        _poller.Start();
    }

    public void ApplySystemSnapshot(SystemRuntimeSnapshot system)
    {
        ArgumentNullException.ThrowIfNull(system);
        _lastSystem = system;

        if (_poller is not null)
        {
            _poller.ApplySystemSnapshot(system);
        }
        else
        {
            var byName = new Dictionary<string, MachineRuntimeSnapshot>(StringComparer.Ordinal);
            RuntimeSnapshotPoller.CollectSnapshots(system, byName);
            foreach (var document in Documents)
            {
                if (byName.TryGetValue(document.Name, out var snapshot))
                    document.ApplySnapshot(snapshot);
                else
                    document.ClearRuntimeHighlight();
            }
        }

        UpdateTelemetry(system);
        UpdateTreeStates(system);
        UpdateRecentTransitions();
    }

    [RelayCommand]
    private void Start() => RunStationCommand(c => c.StartAll());

    [RelayCommand]
    private void Pause() => RunStationCommand(c => c.PauseAll());

    [RelayCommand]
    private void Resume() => RunStationCommand(c => c.ResumeAll());

    [RelayCommand]
    private void SingleStep() => RunStationCommand(c => c.StepAllOnce());

    [RelayCommand]
    private void Reset() => RunStationCommand(c => c.ResetAll());

    [RelayCommand]
    private void TriggerEStop()
    {
        if (_coordinator is null)
            return;
        _coordinator.TriggerInterrupt(InterruptSignal.EStop);
        ApplyCurrentSnapshot();
    }

    private void RunStationCommand(Action<ScanCoordinator> action)
    {
        if (_coordinator is null)
            return;
        action(_coordinator);
        ApplyCurrentSnapshot();
    }

    private void ApplyCurrentSnapshot()
    {
        if (_coordinator?.CurrentSnapshot is { } system)
            ApplySystemSnapshot(system);
    }

    private void OnSystemSnapshotAvailable(SystemRuntimeSnapshot system)
    {
        _lastSystem = system;
        UpdateTelemetry(system);
        UpdateTreeStates(system);
        UpdateRecentTransitions();
    }

    private void UpdateTelemetry(SystemRuntimeSnapshot system)
    {
        TickCount = system.TickCount;
        LastScanTimeMs = system.LastScanTimeMs;
        MaxScanTimeMs = system.MaxScanTimeMs;
        AvgScanTimeMs = system.AvgScanTimeMs;
        ActiveInterrupt = system.ActiveInterrupt;
    }

    private void UpdateTreeStates(SystemRuntimeSnapshot system)
    {
        var byName = new Dictionary<string, MachineRuntimeSnapshot>(StringComparer.Ordinal);
        RuntimeSnapshotPoller.CollectSnapshots(system, byName);

        foreach (var item in FlattenTree(Tree))
        {
            if (item.Document is null)
                continue;
            item.RunState = byName.TryGetValue(item.Name, out var snapshot)
                ? snapshot.State
                : MachineRunState.Idle;
        }

        var activeName = ActiveDocument?.Name;
        ActiveDocumentState = activeName is not null && byName.TryGetValue(activeName, out var activeSnapshot)
            ? activeSnapshot.State.ToString()
            : null;
    }

    private static IEnumerable<MachineTreeItemViewModel> FlattenTree(
        IEnumerable<MachineTreeItemViewModel> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var child in FlattenTree(item.Children))
                yield return child;
        }
    }

    private void UpdateRecentTransitions()
    {
        RecentTransitions.Clear();
        var name = ActiveDocument?.Name;
        if (name is null || _lastSystem is null)
            return;

        var byName = new Dictionary<string, MachineRuntimeSnapshot>(StringComparer.Ordinal);
        RuntimeSnapshotPoller.CollectSnapshots(_lastSystem, byName);
        if (byName.TryGetValue(name, out var snapshot))
        {
            foreach (var record in snapshot.History)
                RecentTransitions.Add(record);
        }
    }

    // ------------------------------------------------------------
    // Design-mode inspector helpers
    // ------------------------------------------------------------

    [RelayCommand]
    private void AddConnection()
    {
        var document = ActiveDocument;
        if (document is null
            || ConnectionSource is null || ConnectionTarget is null
            || ReferenceEquals(ConnectionSource, ConnectionTarget))
            return;

        document.AddTransition(ConnectionSource, ConnectionTarget, ConnectionPort);
    }

    [RelayCommand]
    private void OpenTreeItem(MachineTreeItemViewModel? item) => OpenDocument(item?.Name);

    [RelayCommand]
    private void OpenTreeItemToSide(MachineTreeItemViewModel? item) => OpenDocumentToSide(item?.Name);

    public void Dispose() => AttachCoordinator(null);
}