using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.Docking;
using StateMachine.Core;

namespace StateMachine.Avalonia.ViewModels;

public sealed partial class StateMachineWorkspaceViewModel : ObservableObject, IDisposable
{
    private ScanCoordinator? _coordinator;
    private RuntimeSnapshotPoller? _poller;
    private SystemRuntimeSnapshot? _lastSystem;
    private readonly Dictionary<string, MachineRuntimeSnapshot> _fallbackSnapshotIndex = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, MachineRuntimeSnapshot>? _lastSnapshotIndex;
    private string? _lastTransitionDocumentName;
    private IRootDock _dockLayout;
    private readonly Dictionary<IDocumentDock, WorkspacePaneViewModel> _paneCache = new();
    private bool _suppressLayoutModeChange;
    private bool _suppressTreeRebuild;
    private bool _isSyncingFromDock;
    private bool _bypassDirtyCloseGuard;
    private bool _disposed;
    private readonly HashSet<GraphDocumentViewModel> _closingDirtyDocuments = [];

    public Func<GraphDocumentViewModel, Task<UnsavedChangesChoice>>? ConfirmCloseDirtyDocumentAsync { get; set; }
    public Func<GraphDocumentViewModel, Task<bool>>? SaveDocumentAsyncHandler { get; set; }

    internal WorkspaceDockFactory DockFactory { get; }

    internal IRootDock DockLayout
    {
        get => _dockLayout;
        private set
        {
            if (!ReferenceEquals(_dockLayout, value))
            {
                _dockLayout = value;
                OnPropertyChanged(nameof(DockLayout));
            }
        }
    }

    public ObservableCollection<GraphDocumentViewModel> Documents { get; } = [];
    public ObservableCollection<MachineTreeItemViewModel> Tree { get; } = [];
    public ObservableCollection<MachineTreeItemViewModel> TreeItems { get; } = [];
    public ObservableCollection<WorkspacePaneViewModel> Panes { get; } = [];
    public ObservableCollection<TransitionRecord> RecentTransitions { get; } = [];

    public IRelayCommand<string?> CreateNewDocumentCommand { get; }
    public IRelayCommand CloneActiveDocumentCommand { get; }
    public IRelayCommand<string?> RenameActiveDocumentCommand { get; }
    public IRelayCommand<GraphDocumentViewModel?> RemoveDocumentCommand { get; }
    public IRelayCommand<string?> OpenDocumentFromFileCommand { get; }
    public IRelayCommand<GraphDocumentViewModel?> ReloadDocumentFromFileCommand { get; }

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
    [NotifyPropertyChangedFor(nameof(ActiveInterruptText), nameof(IsInterruptActive), nameof(InterruptBannerMessage))]
    private InterruptSignal _activeInterrupt;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OverrunCountText), nameof(HasOverruns))]
    private long _overrunCount;

    /// <summary>唯讀監控模式：鎖定 EditorMode.Monitor 並隱藏模式切換與直連 ScanCoordinator 的执行控制。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowModeAndExecutionToolbar))]
    [NotifyPropertyChangedFor(nameof(ShowModeToolbar))]
    [NotifyPropertyChangedFor(nameof(ShowExecutionControls))]
    private bool _isReadOnlyMonitor;

    /// <summary>是否顯示內建執行控制列（Start/Pause/Resume/Step/Reset/E-STOP）；外部宿主已有主控列時可設為 false。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowExecutionControls))]
    private bool _isExecutionToolbarVisible = true;

    /// <summary>暫停內部的 RuntimeSnapshotPoller（隱藏分頁不空燒背景刷新）。</summary>
    [ObservableProperty]
    private bool _isPollingPaused;

    [ObservableProperty]
    private string? _documentOperationError;

    public bool IsDesignMode => EditorMode == EditorMode.Design;
    public bool IsMonitorMode => EditorMode == EditorMode.Monitor;
    private bool CanEditDocuments => !IsReadOnlyMonitor && IsDesignMode;
    public bool HasActiveDocument => ActiveDocument is not null;
    public bool CanReloadActiveDocument => ActiveDocument is { SourceFilePath: { Length: > 0 } };
    public bool ShowModeAndExecutionToolbar => !IsReadOnlyMonitor;
    public bool ShowModeToolbar => !IsReadOnlyMonitor;
    public bool ShowExecutionControls => !IsReadOnlyMonitor && IsExecutionToolbarVisible;
    public bool IsPollingActive => _poller?.IsRunning == true;
    public WorkspacePaneViewModel? Pane0 => Panes.Count > 0 ? Panes[0] : null;
    public WorkspacePaneViewModel? Pane1 => Panes.Count > 1 ? Panes[1] : null;
    public WorkspacePaneViewModel? Pane2 => Panes.Count > 2 ? Panes[2] : null;
    public string LastScanTimeText => $"{LastScanTimeMs:F2} ms";
    public string MaxScanTimeText => $"{MaxScanTimeMs:F2} ms";
    public string AvgScanTimeText => $"{AvgScanTimeMs:F2} ms";
    public string TickCountText => TickCount.ToString("N0");
    public string OverrunCountText => OverrunCount.ToString("N0");
    public bool HasOverruns => OverrunCount > 0;
    public bool IsInterruptActive => ActiveInterrupt != InterruptSignal.None;
    public string InterruptBannerMessage => ActiveInterrupt switch
    {
        InterruptSignal.EStop => "E-STOP 中斷已鎖存 — 所有站別已安全停止，排除異常後請執行 Reset 復歸。",
        InterruptSignal.SafetyGuard => "SafetyGuard 安全護蓋中斷已鎖存 — 排除異常後請執行 Reset 復歸。",
        _ => string.Empty,
    };
    public string ActiveInterruptText => ActiveInterrupt switch
    {
        InterruptSignal.EStop => "E-STOP",
        InterruptSignal.SafetyGuard => "SafetyGuard",
        _ => "None",
    };

    public StateMachineWorkspaceViewModel()
    {
        DockFactory = new WorkspaceDockFactory(
            SyncFromDockTree,
            WorkspaceDockFactory.CreateDocumentTemplate,
            CanCloseDockDocument);
        _dockLayout = DockFactory.BuildPresetLayout(WorkspaceLayoutMode.Single, out _);
        SyncFromDockTree();

        CreateNewDocumentCommand = new RelayCommand<string?>(name => CreateNewDocument(name));
        CloneActiveDocumentCommand = new RelayCommand(() => CloneDocument(), () => CanEditDocuments && HasActiveDocument);
        RenameActiveDocumentCommand = new RelayCommand<string?>(name => RenameDocument(ActiveDocument, name));
        RemoveDocumentCommand = new RelayCommand<GraphDocumentViewModel?>(
            document => RemoveDocument(document),
            document => CanEditDocuments && (document is not null || HasActiveDocument));
        OpenDocumentFromFileCommand = new RelayCommand<string?>(path => OpenDocumentFromFile(path));
        ReloadDocumentFromFileCommand = new RelayCommand<GraphDocumentViewModel?>(
            document => ReloadDocumentFromFile(document),
            document => CanEditDocuments && ((document?.SourceFilePath is { Length: > 0 }) || CanReloadActiveDocument));
    }

    partial void OnLayoutModeChanged(WorkspaceLayoutMode value)
    {
        if (!_suppressLayoutModeChange)
            ApplyLayoutPreset(value);
    }

    partial void OnEditorModeChanged(EditorMode value)
    {
        if (IsReadOnlyMonitor && value != EditorMode.Monitor)
        {
            // 唯讀監控模式鎖定 Monitor，忽略外部或 UI 切換至 Design。
            EditorMode = EditorMode.Monitor;
            return;
        }

        foreach (var document in Documents)
            document.EditorMode = value;
        OnPropertyChanged(nameof(IsDesignMode));
        OnPropertyChanged(nameof(IsMonitorMode));
        NotifyDocumentCommandsCanExecuteChanged();
    }

    partial void OnIsReadOnlyMonitorChanged(bool value)
    {
        if (value && EditorMode != EditorMode.Monitor)
            EditorMode = EditorMode.Monitor;
        NotifyDocumentCommandsCanExecuteChanged();
    }

    partial void OnConnectionSourceChanged(NodeViewModel? value) =>
        AddConnectionCommand.NotifyCanExecuteChanged();

    partial void OnConnectionTargetChanged(NodeViewModel? value) =>
        AddConnectionCommand.NotifyCanExecuteChanged();

    partial void OnIsPollingPausedChanged(bool value)
    {
        if (value)
        {
            _poller?.Stop();
        }
        else if (_poller is not null)
        {
            _poller.Start();
            ApplyCurrentSnapshot();
        }

        OnPropertyChanged(nameof(IsPollingActive));
    }

    partial void OnActiveDocumentChanged(GraphDocumentViewModel? oldValue, GraphDocumentViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnActiveDocumentPropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnActiveDocumentPropertyChanged;

        ConnectionSource = newValue?.SelectedNode;
        ConnectionTarget = null;
        NotifyDocumentCommandsCanExecuteChanged();
        UpdateRecentTransitions();
        UpdateTreeSelection();

        if (!_isSyncingFromDock && newValue is not null && FindDockDocument(newValue) is var (dock, dockDoc))
        {
            DockFactory.SuppressSync = true;
            try
            {
                DockFactory.SetActiveDockable(dockDoc);
                DockFactory.SetFocusedDockable(dock, dockDoc);
            }
            finally
            {
                DockFactory.SuppressSync = false;
            }
            SyncFromDockTree();
        }
    }

    private void OnActiveDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ActiveDocument is not { } doc)
            return;

        if (e.PropertyName == nameof(GraphDocumentViewModel.SelectedNode))
        {
            ConnectionSource = doc.SelectedNode;
            if (ConnectionSource is not null && ReferenceEquals(ConnectionTarget, ConnectionSource))
                ConnectionTarget = null;
        }
        else if (e.PropertyName == nameof(GraphDocumentViewModel.SourceFilePath))
        {
            NotifyDocumentCommandsCanExecuteChanged();
        }
    }

    private void NotifyDocumentCommandsCanExecuteChanged()
    {
        OnPropertyChanged(nameof(HasActiveDocument));
        OnPropertyChanged(nameof(CanReloadActiveDocument));
        CloneActiveDocumentCommand.NotifyCanExecuteChanged();
        RemoveDocumentCommand.NotifyCanExecuteChanged();
        ReloadDocumentFromFileCommand.NotifyCanExecuteChanged();
        AddConnectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    public void ApplyLayoutPreset(WorkspaceLayoutMode mode)
    {
        var openDocuments = CollectOpenDocuments();
        var previousActive = ActiveDocument;

        _suppressLayoutModeChange = true;
        DockFactory.SuppressSync = true;
        try
        {
            CloseFloatingWindows();

            var newRoot = DockFactory.BuildPresetLayout(mode, out var presetDocks);
            DockLayout = newRoot;
            LayoutMode = mode;

            GraphDockDocument? restoredActive = null;
            IDocumentDock? restoredDock = null;

            for (var i = 0; i < openDocuments.Count; i++)
            {
                var doc = openDocuments[i];
                var targetDock = presetDocks[i % presetDocks.Count];
                var dockDoc = CreateGraphDockDocument(doc);
                DockFactory.AddDockable(targetDock, dockDoc);

                if (ReferenceEquals(doc, previousActive))
                {
                    restoredActive = dockDoc;
                    restoredDock = targetDock;
                }
            }

            if (restoredActive is not null && restoredDock is not null)
            {
                DockFactory.SetActiveDockable(restoredActive);
                DockFactory.SetFocusedDockable(restoredDock, restoredActive);
            }
            else if (presetDocks.FirstOrDefault(d => d.VisibleDockables is { Count: > 0 }) is { } firstNonEmpty
                     && firstNonEmpty.ActiveDockable is GraphDockDocument firstDoc)
            {
                DockFactory.SetActiveDockable(firstDoc);
                DockFactory.SetFocusedDockable(firstNonEmpty, firstDoc);
            }
            else
            {
                DockFactory.ClearLastActivatedDockable();
            }

            DockFactory.EnforceMainHostNonEmpty(newRoot);
        }
        finally
        {
            DockFactory.SuppressSync = false;
            _suppressLayoutModeChange = false;
        }

        SyncFromDockTree();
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
        document.StructureChanged += OnDocumentStructureChanged;
        document.PropertyChanged += OnRegisteredDocumentPropertyChanged;
        _poller?.AddDocument(document);
        BuildTree();
        return true;
    }

    public bool OpenDocument(string? name)
    {
        if (FindDocument(name) is not { } document)
            return false;

        if (FindDockDocument(document) is var (existingDock, existingDockDoc))
        {
            FocusDockDocument(existingDock, existingDockDoc);
            return true;
        }

        var pane = ActivePane ?? Panes[0];
        OpenDocumentInPane(pane, document);
        return true;
    }

    public bool OpenDocumentToSide(string? name)
    {
        if (FindDocument(name) is not { } document)
            return false;

        if (DockFactory.GetMainDocumentDocks(DockLayout).Count <= 1)
            ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);

        var active = ActivePane ?? Panes[0];
        var side = Panes.FirstOrDefault(p => !ReferenceEquals(p, active));
        if (side is null)
        {
            ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            side = Panes.FirstOrDefault(p => !ReferenceEquals(p, ActivePane)) ?? Panes[^1];
        }

        OpenDocumentInPane(side, document);
        return true;
    }

    public void OpenSubMachineSide(string? subMachineRef)
    {
        if (!string.IsNullOrWhiteSpace(subMachineRef))
            OpenDocumentToSide(subMachineRef);
    }

    public void NotifyOpenCodeRequested(string machineName, string nodeId) =>
        OpenCodeRequested?.Invoke(this, new OpenCodeRequestedEventArgs(machineName, nodeId));

    internal void OpenDocumentInPane(WorkspacePaneViewModel targetPane, GraphDocumentViewModel document)
    {
        if (targetPane.Dock is not { } targetDock)
            return;

        if (FindDockDocument(document) is var (oldDock, existingDockDoc))
        {
            if (ReferenceEquals(oldDock, targetDock))
            {
                FocusDockDocument(targetDock, existingDockDoc);
                return;
            }

            DockFactory.SuppressSync = true;
            try
            {
                DockFactory.RemoveDockable(existingDockDoc, collapse: !DockFactory.IsInMainHost(oldDock));
                DockFactory.AddDockable(targetDock, existingDockDoc);
                DockFactory.SetActiveDockable(existingDockDoc);
                DockFactory.SetFocusedDockable(targetDock, existingDockDoc);
                DockFactory.EnforceMainHostNonEmpty(DockLayout);
            }
            finally
            {
                DockFactory.SuppressSync = false;
            }

            SyncFromDockTree();
            return;
        }

        var dockDoc = CreateGraphDockDocument(document);
        DockFactory.SuppressSync = true;
        try
        {
            DockFactory.AddDockable(targetDock, dockDoc);
            DockFactory.SetActiveDockable(dockDoc);
            DockFactory.SetFocusedDockable(targetDock, dockDoc);
            DockFactory.EnforceMainHostNonEmpty(DockLayout);
        }
        finally
        {
            DockFactory.SuppressSync = false;
        }

        SyncFromDockTree();
    }

    internal void CloseDocumentInPane(WorkspacePaneViewModel pane, GraphDocumentViewModel document)
    {
        if (pane.Dock?.VisibleDockables is null)
            return;

        var dockDoc = pane.Dock.VisibleDockables
            .OfType<GraphDockDocument>()
            .FirstOrDefault(d => ReferenceEquals(d.Document, document));
        if (dockDoc is null)
            return;

        DockFactory.CloseDockable(dockDoc);
        SyncFromDockTree();
    }

    internal void SelectDocumentInPane(WorkspacePaneViewModel pane, GraphDocumentViewModel document)
    {
        if (pane.Dock?.VisibleDockables is null)
            return;

        var dockDoc = pane.Dock.VisibleDockables
            .OfType<GraphDockDocument>()
            .FirstOrDefault(d => ReferenceEquals(d.Document, document));
        if (dockDoc is null)
            return;

        FocusDockDocument(pane.Dock, dockDoc);
    }

    private void FocusDockDocument(IDocumentDock dock, GraphDockDocument dockDoc)
    {
        DockFactory.SuppressSync = true;
        try
        {
            DockFactory.SetActiveDockable(dockDoc);
            DockFactory.SetFocusedDockable(dock, dockDoc);
        }
        finally
        {
            DockFactory.SuppressSync = false;
        }

        SyncFromDockTree();
    }

    private void SyncFromDockTree()
    {
        if (_isSyncingFromDock)
            return;

        _isSyncingFromDock = true;
        try
        {
            var liveDocks = DockFactory.GetAllDocumentDocks(DockLayout);
            var liveSet = new HashSet<IDocumentDock>(liveDocks);

            foreach (var stale in _paneCache.Keys.Where(k => !liveSet.Contains(k)).ToList())
                _paneCache.Remove(stale);

            var nextPanes = new List<WorkspacePaneViewModel>(liveDocks.Count);
            foreach (var dock in liveDocks)
            {
                if (!_paneCache.TryGetValue(dock, out var paneVm))
                {
                    paneVm = new WorkspacePaneViewModel(this, dock);
                    _paneCache[dock] = paneVm;
                }

                var docs = dock.VisibleDockables?
                    .OfType<GraphDockDocument>()
                    .Select(d => d.Document)
                    .ToList() ?? [];

                var activeTab = (dock.ActiveDockable as GraphDockDocument)?.Document
                                ?? (docs.Count > 0 ? docs[0] : null);
                paneVm.SyncFromDock(docs, activeTab);
                nextPanes.Add(paneVm);
            }

            if (!Panes.SequenceEqual(nextPanes))
            {
                Panes.Clear();
                foreach (var pane in nextPanes)
                    Panes.Add(pane);
            }

            var (resolvedPane, resolvedDoc) = ResolveActiveSelection();
            ActivePane = resolvedPane;
            ActiveDocument = resolvedDoc;

            OnPropertyChanged(nameof(Pane0));
            OnPropertyChanged(nameof(Pane1));
            OnPropertyChanged(nameof(Pane2));
        }
        finally
        {
            _isSyncingFromDock = false;
        }
    }

    private (WorkspacePaneViewModel? Pane, GraphDocumentViewModel? Document) ResolveActiveSelection()
    {
        if (TryResolveDockable(DockFactory.LastActivatedDockable, out var pane, out var doc))
            return (pane, doc);

        if (TryResolveDockable(DockLayout?.FocusedDockable, out pane, out doc))
            return (pane, doc);

        if (ActivePane is { } prev && Panes.Contains(prev) && prev.ActiveTab is not null)
            return (prev, prev.ActiveTab);

        var firstNonEmpty = Panes.FirstOrDefault(p => p.ActiveTab is not null);
        if (firstNonEmpty is not null)
            return (firstNonEmpty, firstNonEmpty.ActiveTab);

        var fallbackPane = ActivePane is { } current && Panes.Contains(current)
            ? current
            : Panes.FirstOrDefault();
        return (fallbackPane, null);
    }

    private bool TryResolveDockable(
        IDockable? candidate,
        out WorkspacePaneViewModel? pane,
        out GraphDocumentViewModel? document)
    {
        switch (candidate)
        {
            case GraphDockDocument gDoc:
                foreach (var p in Panes)
                {
                    if (p.Tabs.Contains(gDoc.Document))
                    {
                        pane = p;
                        document = gDoc.Document;
                        return true;
                    }
                }
                break;

            case IDocumentDock dDock when _paneCache.TryGetValue(dDock, out var mapped) && Panes.Contains(mapped):
                pane = mapped;
                document = mapped.ActiveTab;
                return true;
        }

        pane = null;
        document = null;
        return false;
    }

    private (IDocumentDock Dock, GraphDockDocument DockDoc)? FindDockDocument(GraphDocumentViewModel document)
    {
        foreach (var dock in DockFactory.GetAllDocumentDocks(DockLayout))
        {
            if (dock.VisibleDockables is null)
                continue;
            foreach (var dockDoc in dock.VisibleDockables.OfType<GraphDockDocument>())
            {
                if (ReferenceEquals(dockDoc.Document, document))
                    return (dock, dockDoc);
            }
        }
        return null;
    }

    private List<GraphDocumentViewModel> CollectOpenDocuments()
    {
        var collected = new List<GraphDocumentViewModel>();
        var seen = new HashSet<GraphDocumentViewModel>();
        foreach (var dock in DockFactory.GetAllDocumentDocks(DockLayout))
        {
            if (dock.VisibleDockables is null)
                continue;
            foreach (var dockDoc in dock.VisibleDockables.OfType<GraphDockDocument>())
            {
                if (seen.Add(dockDoc.Document))
                    collected.Add(dockDoc.Document);
            }
        }
        return collected;
    }

    private GraphDockDocument CreateGraphDockDocument(GraphDocumentViewModel document) =>
        new(document, OpenSubMachineSide, NotifyOpenCodeRequested);

    private void CloseFloatingWindows()
    {
        if (DockLayout.Windows is not { Count: > 0 } windows)
            return;

        foreach (var window in windows.ToList())
            DockFactory.CloseWindow(window);
        windows.Clear();
    }

    private GraphDocumentViewModel? FindDocument(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : Documents.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    // ------------------------------------------------------------
    // Design-mode document lifecycle
    // ------------------------------------------------------------

    public bool CreateNewDocument(string? name = null)
    {
        if (!CanEditDocuments)
            return false;

        DocumentOperationError = null;
        if (!TryResolveNewDocumentName(name, "NewMachine", out var targetName))
            return false;

        var document = GraphDocumentViewModel.CreateBlank(targetName);
        RegisterDocument(document);
        OpenDocument(document.Name);
        return true;
    }

    public bool CloneDocument(GraphDocumentViewModel? source = null, string? newName = null)
    {
        if (!CanEditDocuments)
            return false;

        DocumentOperationError = null;
        var origin = source ?? ActiveDocument;
        if (origin is null || !Documents.Contains(origin))
        {
            DocumentOperationError = "沒有可複製的文件。";
            return false;
        }

        if (!TryResolveNewDocumentName(newName, origin.Name + "Copy", out var targetName))
            return false;

        var copy = GraphDocumentViewModel.FromDefinition(origin.ToDefinition() with { Name = targetName });
        RegisterDocument(copy);
        OpenDocument(copy.Name);
        return true;
    }

    /// <summary>
    /// 工作區層級改名：驗證識別字與跨文件唯一性，更新目標文件名稱、級聯修正其他文件的
    /// SubMachineRef，並同步 Dock 標題/Id 與左側機器樹。失敗時不產生任何狀態變更。
    /// 不納入單文件 Undo 棧（避免跨文件撞名、Dock 標題脫鉤與斷鏈）。
    /// </summary>
    public bool RenameDocument(GraphDocumentViewModel? document, string? newName)
    {
        DocumentOperationError = null;

        if (document is null || !Documents.Contains(document))
            return false;

        if (!CanEditDocuments)
        {
            DocumentOperationError = "只有在 Design 模式且非唯讀監控時才能改名。";
            return false;
        }

        if (_coordinator is not null)
        {
            // 執行期快照以 document.Name 對應站別，改名會斷掉 runtime 綁定。
            DocumentOperationError = "已掛載 ScanCoordinator，請先停止執行或改用離線 Designer 再改名。";
            return false;
        }

        var trimmed = newName?.Trim() ?? string.Empty;
        if (string.Equals(trimmed, document.Name, StringComparison.Ordinal))
            return false;

        if (!GraphValidator.IsValidIdentifier(trimmed))
        {
            DocumentOperationError = $"名稱 '{newName}' 不是合法的狀態機識別字。";
            return false;
        }

        if (!IsNameAvailable(trimmed))
        {
            DocumentOperationError = $"文件名稱 '{trimmed}' 已存在。";
            return false;
        }

        var oldName = document.Name;
        _suppressTreeRebuild = true;
        try
        {
            document.ApplyRename(trimmed);
            foreach (var other in Documents)
            {
                if (!ReferenceEquals(other, document))
                    other.ApplySubMachineRename(oldName, trimmed);
            }

            foreach (var dock in DockFactory.GetAllDocumentDocks(DockLayout))
            {
                if (dock.VisibleDockables is null)
                    continue;
                foreach (var dockDoc in dock.VisibleDockables.OfType<GraphDockDocument>())
                {
                    if (!ReferenceEquals(dockDoc.Document, document))
                        continue;
                    dockDoc.Title = document.DisplayTitle;
                    dockDoc.Id = trimmed;
                }
            }
        }
        finally
        {
            _suppressTreeRebuild = false;
        }

        BuildTree();
        SyncFromDockTree();
        return true;
    }

    public bool RemoveDocument(GraphDocumentViewModel? document = null)
    {
        if (!CanEditDocuments)
            return false;

        DocumentOperationError = null;
        var target = document ?? ActiveDocument;
        if (target is null || !Documents.Contains(target))
            return false;

        target.StructureChanged -= OnDocumentStructureChanged;
        target.PropertyChanged -= OnRegisteredDocumentPropertyChanged;

        _bypassDirtyCloseGuard = true;
        try
        {
            foreach (var dock in DockFactory.GetAllDocumentDocks(DockLayout))
            {
                if (dock.VisibleDockables is null)
                    continue;
                foreach (var dockDoc in dock.VisibleDockables
                         .OfType<GraphDockDocument>()
                         .Where(d => ReferenceEquals(d.Document, target))
                         .ToList())
                {
                    DockFactory.CloseDockable(dockDoc);
                }
            }
        }
        finally
        {
            _bypassDirtyCloseGuard = false;
        }

        Documents.Remove(target);
        BuildTree();
        SyncFromDockTree();

        if (_coordinator is not null)
            AttachCoordinator(_coordinator);

        return true;
    }

    public bool OpenDocumentFromFile(string? path)
    {
        if (!CanEditDocuments)
            return false;

        DocumentOperationError = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            DocumentOperationError = "未指定檔案路徑。";
            return false;
        }

        if (!TryReadDefinitionFrom(path, out var definition) || definition is null)
            return false;

        if (FirstBlockingValidationMessage(definition) is { } failure)
        {
            DocumentOperationError = failure;
            return false;
        }

        if (FindDocument(definition.Name) is { } existing)
        {
            existing.ResetToDefinition(definition);
            existing.SourceFilePath = path;
            OpenDocument(existing.Name);
            return true;
        }

        var document = GraphDocumentViewModel.FromDefinition(definition);
        document.SourceFilePath = path;
        if (!RegisterDocument(document))
        {
            DocumentOperationError = $"文件名稱 '{definition.Name}' 已存在，無法重複註冊。";
            return false;
        }

        OpenDocument(document.Name);
        return true;
    }

    public bool ReloadDocumentFromFile(GraphDocumentViewModel? document = null)
    {
        if (!CanEditDocuments)
            return false;

        DocumentOperationError = null;
        var target = document ?? ActiveDocument;
        if (target is null || !Documents.Contains(target))
        {
            DocumentOperationError = "沒有可重載的文件。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(target.SourceFilePath))
        {
            DocumentOperationError = $"文件 '{target.Name}' 尚未關聯 .sm.json 檔案，無法重載。";
            return false;
        }

        if (!TryReadDefinitionFrom(target.SourceFilePath, out var definition) || definition is null)
            return false;

        if (!string.Equals(definition.Name, target.Name, StringComparison.Ordinal))
        {
            DocumentOperationError = $"檔案內容的機器名稱 '{definition.Name}' 與目前文件不符，已取消重載。";
            return false;
        }

        if (FirstBlockingValidationMessage(definition) is { } failure)
        {
            DocumentOperationError = failure;
            return false;
        }

        target.ResetToDefinition(definition);
        return true;
    }

    private bool TryResolveNewDocumentName(string? requestedName, string stem, out string name)
    {
        if (!string.IsNullOrWhiteSpace(requestedName))
        {
            if (!GraphValidator.IsValidIdentifier(requestedName))
            {
                DocumentOperationError = $"名稱 '{requestedName}' 不是合法的狀態機識別字。";
                name = string.Empty;
                return false;
            }

            if (!IsNameAvailable(requestedName))
            {
                DocumentOperationError = $"文件名稱 '{requestedName}' 已存在。";
                name = string.Empty;
                return false;
            }

            name = requestedName;
            return true;
        }

        name = UniqueName(stem);
        return true;
    }

    private bool IsNameAvailable(string name) =>
        !Documents.Any(d => string.Equals(d.Name, name, StringComparison.Ordinal));

    private string UniqueName(string stem)
    {
        for (var n = 1; ; n++)
        {
            var candidate = $"{stem}{n}";
            if (IsNameAvailable(candidate))
                return candidate;
        }
    }

    private bool TryReadDefinitionFrom(string path, out StateMachineDefinition? definition)
    {
        definition = null;
        try
        {
            if (!File.Exists(path))
            {
                DocumentOperationError = $"找不到檔案：{path}";
                return false;
            }

            if (new FileInfo(path).Length > StateMachineJsonSerializer.MaxFileSizeBytes)
            {
                DocumentOperationError = $"檔案大小超過上限（{StateMachineJsonSerializer.MaxFileSizeBytes / (1024 * 1024)} MB）。";
                return false;
            }

            var result = StateMachineJsonSerializer.Deserialize(File.ReadAllText(path));
            if (!result.Success || result.Definition is null)
            {
                DocumentOperationError = result.Diagnostics.FirstOrDefault()?.Message ?? "無法解析 .sm.json 檔案。";
                return false;
            }

            definition = result.Definition;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DocumentOperationError = $"讀取檔案失敗：{ex.Message}";
            return false;
        }
    }

    private static string? FirstBlockingValidationMessage(StateMachineDefinition definition) =>
        GraphValidator.Validate(definition).Diagnostics
            .FirstOrDefault(d => d.Severity == GraphDiagnosticSeverity.Error)?
            .Message;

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

        if (_lastSnapshotIndex is { } index)
            UpdateTreeStates(index);
        else if (_lastSystem is { } system)
        {
            _fallbackSnapshotIndex.Clear();
            RuntimeSnapshotPoller.CollectSnapshots(system, _fallbackSnapshotIndex);
            UpdateTreeStates(_fallbackSnapshotIndex);
        }

        UpdateTreeSelection();
    }

    private void UpdateTreeSelection()
    {
        foreach (var item in TreeItems)
            item.IsSelected = ReferenceEquals(item.Document, ActiveDocument);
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
            _poller.SystemSnapshotIndexed -= OnSystemSnapshotIndexed;
            _poller.Dispose();
            _poller = null;
        }

        _coordinator = coordinator;
        if (coordinator is null)
        {
            ActiveInterrupt = InterruptSignal.None;
            NotifyControlCommandsCanExecuteChanged();
            OnPropertyChanged(nameof(IsPollingActive));
            return;
        }

        _poller = new RuntimeSnapshotPoller(coordinator, Documents);
        _poller.SystemSnapshotIndexed += OnSystemSnapshotIndexed;
        if (!IsPollingPaused)
            _poller.Start();
        ActiveInterrupt = coordinator.ActiveInterrupt;
        NotifyControlCommandsCanExecuteChanged();
        OnPropertyChanged(nameof(IsPollingActive));
    }

    public void ApplySystemSnapshot(SystemRuntimeSnapshot system)
    {
        ArgumentNullException.ThrowIfNull(system);
        _lastSystem = system;

        IReadOnlyDictionary<string, MachineRuntimeSnapshot> byName;
        if (_poller is not null)
        {
            byName = _poller.ApplySystemSnapshotAndIndex(system);
        }
        else
        {
            _fallbackSnapshotIndex.Clear();
            RuntimeSnapshotPoller.CollectSnapshots(system, _fallbackSnapshotIndex);
            foreach (var document in Documents)
            {
                if (_fallbackSnapshotIndex.TryGetValue(document.Name, out var snapshot))
                    document.ApplySnapshot(snapshot);
                else
                    document.ClearRuntimeHighlight();
            }
            byName = _fallbackSnapshotIndex;
        }

        _lastSnapshotIndex = byName;
        UpdateTelemetry(system);
        UpdateTreeStates(byName);
        UpdateRecentTransitions(byName);
        NotifyControlCommandsCanExecuteChanged();
    }

    private bool CanStart() =>
        _coordinator is not null
        && _coordinator.ActiveInterrupt == InterruptSignal.None
        && _coordinator.Stations.Any(s => s.State == MachineRunState.Idle);

    private bool CanPause() =>
        _coordinator is not null
        && _coordinator.Stations.Any(s => s.State == MachineRunState.Running);

    private bool CanResume() =>
        _coordinator is not null
        && _coordinator.Stations.Any(s => s.State == MachineRunState.Paused);

    private bool CanSingleStep() =>
        _coordinator is not null
        && _coordinator.Stations.Any(s => s.State == MachineRunState.Paused);

    private bool CanReset() =>
        _coordinator is not null
        && (_coordinator.ActiveInterrupt != InterruptSignal.None
            || _coordinator.Stations.Any(s => s.State != MachineRunState.Idle));

    private bool CanTriggerEStop() =>
        _coordinator is not null
        && _coordinator.ActiveInterrupt == InterruptSignal.None;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start() => RunStationCommand(c => c.StartAll());

    [RelayCommand(CanExecute = nameof(CanPause))]
    private void Pause() => RunStationCommand(c => c.PauseAll());

    [RelayCommand(CanExecute = nameof(CanResume))]
    private void Resume() => RunStationCommand(c => c.ResumeAll());

    [RelayCommand(CanExecute = nameof(CanSingleStep))]
    private void SingleStep() => RunStationCommand(c => c.StepAllOnce());

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void Reset() => RunStationCommand(c => c.ResetAll());

    [RelayCommand(CanExecute = nameof(CanTriggerEStop))]
    private void TriggerEStop()
    {
        if (_coordinator is null)
            return;
        _coordinator.TriggerInterrupt(InterruptSignal.EStop);
        ApplyCurrentSnapshot();
        ActiveInterrupt = _coordinator.ActiveInterrupt;
        NotifyControlCommandsCanExecuteChanged();
    }

    private void RunStationCommand(Action<ScanCoordinator> action)
    {
        if (_coordinator is null)
            return;
        action(_coordinator);
        ActiveInterrupt = _coordinator.ActiveInterrupt;
        ApplyCurrentSnapshot();
        NotifyControlCommandsCanExecuteChanged();
    }

    private void NotifyControlCommandsCanExecuteChanged()
    {
        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        SingleStepCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
        TriggerEStopCommand.NotifyCanExecuteChanged();
    }

    private void ApplyCurrentSnapshot()
    {
        if (_coordinator?.CurrentSnapshot is { } system)
            ApplySystemSnapshot(system);
    }

    private void OnSystemSnapshotIndexed(
        SystemRuntimeSnapshot system,
        IReadOnlyDictionary<string, MachineRuntimeSnapshot> byName)
    {
        _lastSystem = system;
        _lastSnapshotIndex = byName;
        UpdateTelemetry(system);
        UpdateTreeStates(byName);
        UpdateRecentTransitions(byName);
        NotifyControlCommandsCanExecuteChanged();
    }

    private void UpdateTelemetry(SystemRuntimeSnapshot system)
    {
        TickCount = system.TickCount;
        LastScanTimeMs = system.LastScanTimeMs;
        MaxScanTimeMs = system.MaxScanTimeMs;
        AvgScanTimeMs = system.AvgScanTimeMs;
        ActiveInterrupt = _coordinator is { ActiveInterrupt: var liveInterrupt } && liveInterrupt != InterruptSignal.None
            ? liveInterrupt
            : system.ActiveInterrupt;
        OverrunCount = system.OverrunCount;
    }

    private void UpdateTreeStates(IReadOnlyDictionary<string, MachineRuntimeSnapshot> byName)
    {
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
        if (_lastSnapshotIndex is { } index)
        {
            UpdateRecentTransitions(index);
            return;
        }

        _lastTransitionDocumentName = ActiveDocument?.Name;
        if (RecentTransitions.Count > 0)
            RecentTransitions.Clear();
    }

    private void UpdateRecentTransitions(IReadOnlyDictionary<string, MachineRuntimeSnapshot> byName)
    {
        var name = ActiveDocument?.Name;
        if (name is null || !byName.TryGetValue(name, out var snapshot) || snapshot.History.Count == 0)
        {
            _lastTransitionDocumentName = name;
            if (RecentTransitions.Count > 0)
                RecentTransitions.Clear();
            return;
        }

        var history = snapshot.History;
        var sameDocument = string.Equals(_lastTransitionDocumentName, name, StringComparison.Ordinal);
        _lastTransitionDocumentName = name;

        if (sameDocument
            && RecentTransitions.Count == history.Count
            && RecentTransitions[0] == history[0]
            && RecentTransitions[^1] == history[^1])
        {
            return;
        }

        if (sameDocument
            && history.Count > RecentTransitions.Count
            && (RecentTransitions.Count == 0
                || (RecentTransitions[0] == history[0]
                    && RecentTransitions[^1] == history[RecentTransitions.Count - 1])))
        {
            for (var i = RecentTransitions.Count; i < history.Count; i++)
                RecentTransitions.Add(history[i]);
            return;
        }

        RecentTransitions.Clear();
        for (var i = 0; i < history.Count; i++)
            RecentTransitions.Add(history[i]);
    }

    // ------------------------------------------------------------
    // Design-mode inspector helpers
    // ------------------------------------------------------------

    private bool CanAddConnection() =>
        ActiveDocument is not null
        && ConnectionSource is not null
        && ConnectionTarget is not null
        && !ReferenceEquals(ConnectionSource, ConnectionTarget);

    [RelayCommand(CanExecute = nameof(CanAddConnection))]
    private void AddConnection()
    {
        var document = ActiveDocument;
        if (document is null
            || ConnectionSource is null || ConnectionTarget is null
            || ReferenceEquals(ConnectionSource, ConnectionTarget))
            return;

        document.AddTransition(ConnectionSource, ConnectionTarget, ConnectionPort);
    }

    private void OnDocumentStructureChanged(object? sender, EventArgs e)
    {
        if (sender is GraphDocumentViewModel doc && ReferenceEquals(doc, ActiveDocument))
        {
            if (ConnectionSource is not null && !doc.Nodes.Contains(ConnectionSource))
                ConnectionSource = null;
            if (ConnectionTarget is not null && !doc.Nodes.Contains(ConnectionTarget))
                ConnectionTarget = null;
        }

        if (!_suppressTreeRebuild)
            BuildTree();
    }

    [RelayCommand]
    private void OpenTreeItem(MachineTreeItemViewModel? item) => OpenDocument(item?.Name);

    [RelayCommand]
    private void OpenTreeItemToSide(MachineTreeItemViewModel? item) => OpenDocumentToSide(item?.Name);

    [RelayCommand]
    private void SelectDiagnostic(GraphDiagnostic? diagnostic)
    {
        if (diagnostic?.NodeId is { } nodeId)
            ActiveDocument?.SelectNodeById(nodeId);
    }

    private void OnRegisteredDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not GraphDocumentViewModel doc
            || e.PropertyName is not (nameof(GraphDocumentViewModel.DisplayTitle)
                or nameof(GraphDocumentViewModel.IsDirty)
                or nameof(GraphDocumentViewModel.Name)))
        {
            return;
        }

        foreach (var dock in DockFactory.GetAllDocumentDocks(DockLayout))
        {
            if (dock.VisibleDockables is null)
                continue;
            foreach (var dockDoc in dock.VisibleDockables.OfType<GraphDockDocument>())
            {
                if (ReferenceEquals(dockDoc.Document, doc))
                    dockDoc.Title = doc.DisplayTitle;
            }
        }
    }

    private bool CanCloseDockDocument(GraphDockDocument dockDoc)
    {
        if (_bypassDirtyCloseGuard || !dockDoc.Document.IsDirty || ConfirmCloseDirtyDocumentAsync is null)
            return true;

        if (_closingDirtyDocuments.Add(dockDoc.Document))
            _ = HandleDirtyDockCloseAsync(dockDoc);

        return false;
    }

    private async Task HandleDirtyDockCloseAsync(GraphDockDocument dockDoc)
    {
        try
        {
            var choice = await ConfirmCloseDirtyDocumentAsync!(dockDoc.Document);
            if (choice == UnsavedChangesChoice.Cancel)
                return;

            if (choice == UnsavedChangesChoice.Save)
            {
                if (SaveDocumentAsyncHandler is null)
                    return;
                var saved = await SaveDocumentAsyncHandler(dockDoc.Document);
                if (!saved)
                    return;
            }
            else if (choice == UnsavedChangesChoice.Discard)
            {
                dockDoc.Document.DiscardChanges();
            }

            _bypassDirtyCloseGuard = true;
            try
            {
                DockFactory.CloseDockable(dockDoc);
            }
            finally
            {
                _bypassDirtyCloseGuard = false;
            }
        }
        finally
        {
            _closingDirtyDocuments.Remove(dockDoc.Document);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        AttachCoordinator(null);

        if (ActiveDocument is not null)
            ActiveDocument.PropertyChanged -= OnActiveDocumentPropertyChanged;

        foreach (var document in Documents)
        {
            document.StructureChanged -= OnDocumentStructureChanged;
            document.PropertyChanged -= OnRegisteredDocumentPropertyChanged;
        }

        DockFactory.SuppressSync = true;
        try
        {
            CloseFloatingWindows();
        }
        finally
        {
            DockFactory.SuppressSync = false;
        }
    }
}
