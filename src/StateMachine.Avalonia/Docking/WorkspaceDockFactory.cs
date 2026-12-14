using Avalonia.Controls.Templates;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.ViewModels;
using DockOrientation = Dock.Model.Core.Orientation;

namespace StateMachine.Avalonia.Docking;

internal sealed class WorkspaceDockFactory : Factory
{
    private readonly Action _onLayoutStateChanged;
    private readonly Func<IDataTemplate> _createDocumentTemplate;
    private readonly Func<GraphDockDocument, bool>? _canCloseDockDocument;
    private IRootDock? _mainRootDock;

    internal bool SuppressSync { get; set; }
    internal IDockable? LastActivatedDockable { get; private set; }

    public WorkspaceDockFactory(
        Action onLayoutStateChanged,
        Func<IDataTemplate> createDocumentTemplate,
        Func<GraphDockDocument, bool>? canCloseDockDocument = null)
    {
        ArgumentNullException.ThrowIfNull(onLayoutStateChanged);
        ArgumentNullException.ThrowIfNull(createDocumentTemplate);

        _onLayoutStateChanged = onLayoutStateChanged;
        _createDocumentTemplate = createDocumentTemplate;
        _canCloseDockDocument = canCloseDockDocument;

        DefaultHostWindowLocator = () =>
        {
            var host = new HostWindow();
            host.DataTemplates.Add(_createDocumentTemplate());
            return host;
        };
    }

    internal static IDataTemplate CreateDocumentTemplate() =>
        new FuncDataTemplate<GraphDockDocument>((doc, _) =>
        {
            var canvas = new StateMachineCanvas
            {
                GraphDocument = doc?.Document,
                AutoFitOnLoad = true,
            };
            if (doc is not null)
            {
                canvas.OpenSubMachineRequested += (_, e) => doc.RequestOpenSubMachine(e.SubMachineRef);
                canvas.OpenCodeRequested += (_, e) => doc.RequestOpenCode(e.NodeId);
            }
            return canvas;
        }, supportsRecycling: false);

    public override IDocumentDock CreateDocumentDock() => new DocumentDock
    {
        CanCreateDocument = false,
        CanCloseLastDockable = true,
        IsCollapsable = true,
        VisibleDockables = CreateList<IDockable>(),
    };

    internal IRootDock BuildPresetLayout(
        WorkspaceLayoutMode mode,
        out IReadOnlyList<IDocumentDock> panes)
    {
        var paneList = new List<IDocumentDock>();
        IDock mainContent;

        switch (mode)
        {
            case WorkspaceLayoutMode.Single:
            {
                var p0 = CreatePaneDock("Pane0", 1.0, isCollapsable: false);
                paneList.Add(p0);
                mainContent = new ProportionalDock
                {
                    Id = "MainProportional",
                    Orientation = DockOrientation.Horizontal,
                    IsCollapsable = false,
                    VisibleDockables = CreateList<IDockable>(p0),
                    ActiveDockable = p0,
                    DefaultDockable = p0,
                };
                break;
            }
            case WorkspaceLayoutMode.SplitHorizontal:
            {
                var p0 = CreatePaneDock("Pane0", 0.5, isCollapsable: true);
                var p1 = CreatePaneDock("Pane1", 0.5, isCollapsable: true);
                paneList.Add(p0);
                paneList.Add(p1);
                mainContent = new ProportionalDock
                {
                    Id = "MainProportional",
                    Orientation = DockOrientation.Horizontal,
                    IsCollapsable = false,
                    VisibleDockables = CreateList<IDockable>(p0, CreateSplitter(), p1),
                    ActiveDockable = p0,
                    DefaultDockable = p0,
                };
                break;
            }
            case WorkspaceLayoutMode.SplitVertical:
            {
                var p0 = CreatePaneDock("Pane0", 0.5, isCollapsable: true);
                var p1 = CreatePaneDock("Pane1", 0.5, isCollapsable: true);
                paneList.Add(p0);
                paneList.Add(p1);
                mainContent = new ProportionalDock
                {
                    Id = "MainProportional",
                    Orientation = DockOrientation.Vertical,
                    IsCollapsable = false,
                    VisibleDockables = CreateList<IDockable>(p0, CreateSplitter(), p1),
                    ActiveDockable = p0,
                    DefaultDockable = p0,
                };
                break;
            }
            case WorkspaceLayoutMode.ThreePane:
            {
                var p0 = CreatePaneDock("Pane0", 0.5, isCollapsable: true);
                var p1 = CreatePaneDock("Pane1", 0.5, isCollapsable: true);
                var p2 = CreatePaneDock("Pane2", 0.5, isCollapsable: true);
                paneList.Add(p0);
                paneList.Add(p1);
                paneList.Add(p2);

                var rightSplit = new ProportionalDock
                {
                    Id = "RightSplit",
                    Orientation = DockOrientation.Vertical,
                    Proportion = 0.5,
                    IsCollapsable = true,
                    VisibleDockables = CreateList<IDockable>(p1, CreateSplitter(), p2),
                    ActiveDockable = p1,
                    DefaultDockable = p1,
                };

                mainContent = new ProportionalDock
                {
                    Id = "MainProportional",
                    Orientation = DockOrientation.Horizontal,
                    IsCollapsable = false,
                    VisibleDockables = CreateList<IDockable>(p0, CreateSplitter(), rightSplit),
                    ActiveDockable = p0,
                    DefaultDockable = p0,
                };
                break;
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        var root = new RootDock
        {
            Id = "WorkspaceRoot",
            Title = "WorkspaceRoot",
            IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(mainContent),
            ActiveDockable = mainContent,
            DefaultDockable = mainContent,
            Windows = CreateList<IDockWindow>(),
        };

        _mainRootDock = root;
        LastActivatedDockable = paneList[0];
        var previousSuppress = SuppressSync;
        SuppressSync = true;
        try
        {
            InitLayout(root);
            EnforceMainHostNonEmpty(root);
        }
        finally
        {
            SuppressSync = previousSuppress;
        }
        panes = paneList;
        return root;
    }

    internal IReadOnlyList<IDocumentDock> GetMainDocumentDocks(IRootDock? root)
    {
        var result = new List<IDocumentDock>();
        if (root?.VisibleDockables is null)
            return result;

        CollectDocumentDocks(root.VisibleDockables, result);
        return result;
    }

    internal IReadOnlyList<IDocumentDock> GetAllDocumentDocks(IRootDock? root)
    {
        var result = new List<IDocumentDock>();
        if (root is null)
            return result;

        if (root.VisibleDockables is not null)
            CollectDocumentDocks(root.VisibleDockables, result);

        if (root.Windows is not null)
        {
            foreach (var window in root.Windows)
            {
                if (window.Layout?.VisibleDockables is not null)
                    CollectDocumentDocks(window.Layout.VisibleDockables, result);
            }
        }

        return result;
    }

    internal void EnforceMainHostNonEmpty(IRootDock? root)
    {
        if (root is null)
            return;

        var mainDocks = GetMainDocumentDocks(root);
        if (mainDocks.Count == 0)
            return;

        if (mainDocks.Count == 1)
        {
            mainDocks[0].IsCollapsable = false;
            var cursor = mainDocks[0].Owner;
            while (cursor is IDock ownerDock && !ReferenceEquals(ownerDock, root))
            {
                ownerDock.IsCollapsable = false;
                cursor = ownerDock.Owner;
            }
        }
        else
        {
            foreach (var dock in mainDocks)
            {
                dock.IsCollapsable = true;
                var cursor = dock.Owner;
                while (cursor is IDock ownerDock && !ReferenceEquals(ownerDock, root))
                {
                    ownerDock.IsCollapsable = !ReferenceEquals(ownerDock.Owner, root);
                    cursor = ownerDock.Owner;
                }
            }
        }
    }

    internal bool IsInMainHost(IDock dock) =>
        _mainRootDock is { } root && ContainsDockInSubtree(root.VisibleDockables, dock);

    public override void CollapseDock(IDock dock)
    {
        if (IsInMainHost(dock) && _mainRootDock is { } root)
        {
            var mainDocks = GetMainDocumentDocks(root);
            var docsInside = CountDocumentDocksInDock(dock);
            if (mainDocks.Count > 0 && docsInside >= mainDocks.Count)
                return;
        }

        base.CollapseDock(dock);
        EnforceMainHostNonEmpty(_mainRootDock);
    }

    public override void OnActiveDockableChanged(IDockable? dockable)
    {
        base.OnActiveDockableChanged(dockable);
        if (dockable is GraphDockDocument)
            LastActivatedDockable = dockable;
        NotifyStateChanged();
    }

    public override void OnFocusedDockableChanged(IDockable? dockable)
    {
        base.OnFocusedDockableChanged(dockable);
        if (dockable is GraphDockDocument or IDocumentDock)
            LastActivatedDockable = dockable;
        NotifyStateChanged();
    }

    public override void OnDockableActivated(IDockable? dockable)
    {
        base.OnDockableActivated(dockable);
        if (dockable is GraphDockDocument)
            LastActivatedDockable = dockable;
        NotifyStateChanged();
    }

    public override void OnDockableAdded(IDockable? dockable)
    {
        base.OnDockableAdded(dockable);
        NotifyStateChanged();
    }

    public override void OnDockableRemoved(IDockable? dockable)
    {
        base.OnDockableRemoved(dockable);
        if (ReferenceEquals(LastActivatedDockable, dockable))
            LastActivatedDockable = null;
        NotifyStateChanged();
    }

    public override void CloseDockable(IDockable? dockable)
    {
        if (!SuppressSync
            && dockable is GraphDockDocument graphDoc
            && _canCloseDockDocument is not null
            && !_canCloseDockDocument(graphDoc))
        {
            return;
        }

        base.CloseDockable(dockable);
    }

    public override void OnDockableClosed(IDockable? dockable)
    {
        base.OnDockableClosed(dockable);
        if (ReferenceEquals(LastActivatedDockable, dockable))
            LastActivatedDockable = null;
        NotifyStateChanged();
    }

    public override void OnDockableMoved(IDockable? dockable)
    {
        base.OnDockableMoved(dockable);
        NotifyStateChanged();
    }

    public override void OnDockableDocked(IDockable? dockable, DockOperation operation)
    {
        base.OnDockableDocked(dockable, operation);
        if (dockable is GraphDockDocument)
            LastActivatedDockable = dockable;
        NotifyStateChanged();
    }

    public override void OnDockableUndocked(IDockable? dockable, DockOperation operation)
    {
        base.OnDockableUndocked(dockable, operation);
        NotifyStateChanged();
    }

    public override void OnDockableSwapped(IDockable? dockable)
    {
        base.OnDockableSwapped(dockable);
        NotifyStateChanged();
    }

    public override void OnWindowAdded(IDockWindow? window)
    {
        base.OnWindowAdded(window);
        NotifyStateChanged();
    }

    public override void OnWindowRemoved(IDockWindow? window)
    {
        base.OnWindowRemoved(window);
        NotifyStateChanged();
    }

    public override void OnWindowClosed(IDockWindow? window)
    {
        base.OnWindowClosed(window);
        if (LastActivatedDockable is not null && !IsDockableInRoot(_mainRootDock, LastActivatedDockable))
            LastActivatedDockable = null;
        NotifyStateChanged();
    }

    public override void OnWindowActivated(IDockWindow? window)
    {
        base.OnWindowActivated(window);
        var candidate = window?.Layout?.FocusedDockable ?? window?.Layout?.ActiveDockable;
        if (candidate is GraphDockDocument or IDocumentDock)
            LastActivatedDockable = candidate;
        NotifyStateChanged();
    }

    internal void ClearLastActivatedDockable() => LastActivatedDockable = null;

    private void NotifyStateChanged()
    {
        if (SuppressSync)
            return;

        EnforceMainHostNonEmpty(_mainRootDock);
        _onLayoutStateChanged();
    }

    private DocumentDock CreatePaneDock(string id, double proportion, bool isCollapsable) => new()
    {
        Id = id,
        Title = id,
        Proportion = proportion,
        IsCollapsable = isCollapsable,
        CanCreateDocument = false,
        CanCloseLastDockable = true,
        VisibleDockables = CreateList<IDockable>(),
    };

    private IProportionalDockSplitter CreateSplitter()
    {
        var splitter = CreateProportionalDockSplitter();
        splitter.CanResize = true;
        return splitter;
    }

    private static void CollectDocumentDocks(IList<IDockable> items, List<IDocumentDock> result)
    {
        foreach (var item in items)
        {
            if (item is IDocumentDock docDock)
            {
                result.Add(docDock);
            }
            else if (item is IDock nested && nested.VisibleDockables is not null)
            {
                CollectDocumentDocks(nested.VisibleDockables, result);
            }
        }
    }

    private static bool ContainsDockInSubtree(IList<IDockable>? items, IDock target)
    {
        if (items is null)
            return false;

        foreach (var item in items)
        {
            if (ReferenceEquals(item, target))
                return true;
            if (item is IDock nested && ContainsDockInSubtree(nested.VisibleDockables, target))
                return true;
        }
        return false;
    }

    private static int CountDocumentDocksInDock(IDock dock)
    {
        if (dock is IDocumentDock)
            return 1;
        if (dock.VisibleDockables is null)
            return 0;

        var list = new List<IDocumentDock>();
        CollectDocumentDocks(dock.VisibleDockables, list);
        return list.Count;
    }

    private bool IsDockableInRoot(IRootDock? root, IDockable target)
    {
        foreach (var dock in GetAllDocumentDocks(root))
        {
            if (ReferenceEquals(dock, target))
                return true;
            if (dock.VisibleDockables is not null && dock.VisibleDockables.Any(d => ReferenceEquals(d, target)))
                return true;
        }
        return false;
    }
}
