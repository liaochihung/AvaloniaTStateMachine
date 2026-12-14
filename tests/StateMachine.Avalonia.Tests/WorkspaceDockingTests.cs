using Avalonia.Controls;
using Avalonia.Threading;
using AvaloniaTStateMachine.ViewModels;
using Dock.Model;
using Dock.Model.Core;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.Docking;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class WorkspaceDockingTests(HeadlessSessionFixture fixture) : IClassFixture<HeadlessSessionFixture>
{
    private static GraphDocumentViewModel MakeDocument(string name)
    {
        var builder = new StateMachineBuilder(name)
            .Start("start")
            .Step("work")
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop");
        return GraphDocumentViewModel.FromDefinition(builder.BuildDefinition());
    }

    private static StateMachineWorkspaceViewModel CreateWorkspace(params GraphDocumentViewModel[] documents)
    {
        var workspace = new StateMachineWorkspaceViewModel();
        foreach (var document in documents)
            workspace.RegisterDocument(document);
        return workspace;
    }

    [Fact]
    public void DragMergeTabsAcrossPanes_CollapsesEmptyPaneAndSyncsActiveDocument()
    {
        var pizza = MakeDocument("PizzaOrder");
        var address = MakeDocument("AddressVerification");
        var kitchen = MakeDocument("KitchenStation");
        using var workspace = CreateWorkspace(pizza, address, kitchen);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.ThreePane);
        workspace.Panes[0].OpenTab(pizza);
        workspace.Panes[1].OpenTab(address);
        workspace.Panes[2].OpenTab(kitchen);

        var sourceDock = workspace.Panes[2].Dock!;
        var targetDock = workspace.Panes[0].Dock!;
        var kitchenDockDoc = sourceDock.VisibleDockables!.OfType<GraphDockDocument>().Single();
        var pizzaDockDoc = targetDock.VisibleDockables!.OfType<GraphDockDocument>().Single();

        workspace.DockFactory.MoveDockable(sourceDock, targetDock, kitchenDockDoc, pizzaDockDoc);

        Assert.Equal(2, workspace.Panes.Count);
        Assert.Equal(2, workspace.Panes[0].Tabs.Count);
        Assert.Contains(pizza, workspace.Panes[0].Tabs);
        Assert.Contains(kitchen, workspace.Panes[0].Tabs);
        Assert.Single(workspace.Panes[1].Tabs);
        Assert.Contains(address, workspace.Panes[1].Tabs);

        workspace.Panes[0].SelectTab(kitchen);
        Assert.Same(kitchen, workspace.ActiveDocument);

        workspace.Panes[0].SelectTab(pizza);
        Assert.Same(pizza, workspace.ActiveDocument);
    }

    [Fact]
    public void DragSplitTabToRight_CreatesNewPaneWithoutDuplicates()
    {
        var docA = MakeDocument("MachineA");
        var docB = MakeDocument("MachineB");
        using var workspace = CreateWorkspace(docA, docB);

        workspace.OpenDocument("MachineA");
        workspace.OpenDocument("MachineB");
        Assert.Single(workspace.Panes);

        var pane0Dock = workspace.Panes[0].Dock!;
        var dockDocB = pane0Dock.VisibleDockables!
            .OfType<GraphDockDocument>()
            .Single(d => ReferenceEquals(d.Document, docB));

        var dockManager = new DockManager(new DockService());
        Assert.True(dockManager.ValidateDockable(dockDocB, pane0Dock, DragAction.Move, DockOperation.Right, bExecute: true));

        Assert.Equal(2, workspace.Panes.Count);
        var allTabs = workspace.Panes.SelectMany(p => p.Tabs).ToList();
        Assert.Equal(2, allTabs.Count);
        Assert.Contains(docA, workspace.Panes[0].Tabs);
        Assert.Contains(docB, workspace.Panes[1].Tabs);
    }

    [Fact]
    public async Task FloatDocument_OpensFloatingWindowAndClosingSyncsWorkspace()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            var docC = MakeDocument("MachineC");
            using var workspace = CreateWorkspace(docA, docB, docC);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.ThreePane);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);
            workspace.Panes[2].OpenTab(docC);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var dockDocC = workspace.Panes[2].Dock!.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();

            workspace.DockFactory.FloatDockable(dockDocC);
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(workspace.DockLayout.Windows);
            Assert.Single(workspace.DockLayout.Windows);
            Assert.Contains(workspace.Panes, p => p.Tabs.Contains(docC));

            var floatingWindow = workspace.DockLayout.Windows[0];
            workspace.DockFactory.CloseWindow(floatingWindow);
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows);
            Assert.DoesNotContain(workspace.Panes.SelectMany(p => p.Tabs), d => ReferenceEquals(d, docC));
            Assert.NotNull(workspace.ActiveDocument);

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ApplyLayoutPreset_ReclaimsFloatingWindowsWithoutLosingDocuments()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            var docC = MakeDocument("MachineC");
            using var workspace = CreateWorkspace(docA, docB, docC);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.ThreePane);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);
            workspace.Panes[2].OpenTab(docC);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var dockDocC = workspace.Panes[2].Dock!.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();
            workspace.DockFactory.FloatDockable(dockDocC);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(workspace.DockLayout.Windows!);

            workspace.ApplyLayoutPresetCommand.Execute(WorkspaceLayoutMode.ThreePane);
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Equal(3, workspace.Panes.Count);
            var openTabs = workspace.Panes.SelectMany(p => p.Tabs).ToList();
            Assert.Equal(3, openTabs.Count);
            Assert.Contains(docA, openTabs);
            Assert.Contains(docB, openTabs);
            Assert.Contains(docC, openTabs);

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void CloseAllTabs_RetainsUsableEmptyPaneAndAllowsReopening()
    {
        var pizza = MakeDocument("PizzaOrder");
        var address = MakeDocument("AddressVerification");
        using var workspace = CreateWorkspace(pizza, address);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
        workspace.Panes[0].OpenTab(pizza);
        workspace.Panes[1].OpenTab(address);

        workspace.Panes[1].CloseTab(address);
        Assert.Single(workspace.Panes);
        Assert.Single(workspace.Panes[0].Tabs);

        workspace.Panes[0].CloseTab(pizza);
        Assert.Single(workspace.Panes);
        Assert.Empty(workspace.Panes[0].Tabs);
        Assert.Null(workspace.ActiveDocument);

        Assert.True(workspace.OpenDocument("PizzaOrder"));
        Assert.Single(workspace.Panes[0].Tabs);
        Assert.Equal("PizzaOrder", workspace.ActiveDocument?.Name);
    }

    [Fact]
    public async Task Dispose_ClosesFloatingWindowsAndIsIdempotent()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            var workspace = CreateWorkspace(docA, docB);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var dockDocB = workspace.Panes[1].Dock!.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();
            workspace.DockFactory.FloatDockable(dockDocB);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(workspace.DockLayout.Windows!);

            workspace.Dispose();
            workspace.Dispose();
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public void MainViewModel_StartsWithSinglePanePizzaOrder_AndRegistersAllMachines()
    {
        var vm = new MainViewModel();
        try
        {
            Assert.Equal(WorkspaceLayoutMode.Single, vm.Workspace.LayoutMode);
            Assert.Single(vm.Workspace.Panes);
            Assert.Equal("PizzaOrder", vm.Workspace.Panes[0].ActiveTab?.Name);
            Assert.Equal("PizzaOrder", vm.Workspace.ActiveDocument?.Name);

            var registeredNames = vm.Workspace.Documents.Select(d => d.Name).ToArray();
            Assert.Contains("PizzaOrder", registeredNames);
            Assert.Contains("AddressVerification", registeredNames);
            Assert.Contains("KitchenStation", registeredNames);
        }
        finally
        {
            vm.Shutdown();
        }
    }

    [Theory]
    [InlineData(DockOperation.Fill)]
    [InlineData(DockOperation.Right)]
    public async Task DragFloatingDocumentBackToMainPane_AutoClosesEmptyFloatingWindow(DockOperation targetOperation)
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            using var workspace = CreateWorkspace(docA, docB);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var mainPaneDock = workspace.Panes[0].Dock!;
            var dockDocB = workspace.Panes[1].Dock!.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();

            workspace.DockFactory.SplitToWindow(workspace.Panes[1].Dock!, dockDocB, 100, 100, 400, 300);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(workspace.DockLayout.Windows!);

            var dockManager = new DockManager(new DockService());
            Assert.True(dockManager.ValidateDockable(dockDocB, mainPaneDock, DragAction.Move, targetOperation, bExecute: true));
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Contains(workspace.Panes.SelectMany(p => p.Tabs), d => ReferenceEquals(d, docA));
            Assert.Contains(workspace.Panes.SelectMany(p => p.Tabs), d => ReferenceEquals(d, docB));

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task FloatDocumentDockThenDragDocumentBack_AutoClosesEmptyFloatingWindow()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            using var workspace = CreateWorkspace(docA, docB);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var mainPaneDock = workspace.Panes[0].Dock!;
            var secondPaneDock = workspace.Panes[1].Dock!;
            var dockDocB = secondPaneDock.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();

            workspace.DockFactory.FloatDockable(secondPaneDock);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(workspace.DockLayout.Windows!);

            var dockManager = new DockManager(new DockService());
            Assert.True(dockManager.ValidateDockable(dockDocB, mainPaneDock, DragAction.Move, DockOperation.Fill, bExecute: true));
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Contains(workspace.Panes.SelectMany(p => p.Tabs), d => ReferenceEquals(d, docB));

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task CloseLastTabInFloatingWindow_AutoClosesEmptyFloatingWindow()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            using var workspace = CreateWorkspace(docA, docB);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var dockDocB = workspace.Panes[1].Dock!.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();

            workspace.DockFactory.FloatDockable(dockDocB);
            Dispatcher.UIThread.RunJobs();

            Assert.Single(workspace.DockLayout.Windows!);

            workspace.DockFactory.CloseDockable(dockDocB);
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Single(workspace.Panes);
            Assert.Contains(docA, workspace.Panes[0].Tabs);

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task DragOneOfTwoTabsFromFloatingWindow_KeepsWindowOpenUntilLastTabLeaves()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            var docC = MakeDocument("MachineC");
            using var workspace = CreateWorkspace(docA, docB, docC);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);
            workspace.Panes[1].OpenTab(docC);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var mainPaneDock = workspace.Panes[0].Dock!;
            var secondPaneDock = workspace.Panes[1].Dock!;
            var dockDocB = secondPaneDock.VisibleDockables!.OfType<GraphDockDocument>().Single(d => ReferenceEquals(d.Document, docB));
            var dockDocC = secondPaneDock.VisibleDockables!.OfType<GraphDockDocument>().Single(d => ReferenceEquals(d.Document, docC));

            workspace.DockFactory.FloatDockable(secondPaneDock);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(workspace.DockLayout.Windows!);

            var dockManager = new DockManager(new DockService());
            Assert.True(dockManager.ValidateDockable(dockDocB, mainPaneDock, DragAction.Move, DockOperation.Fill, bExecute: true));
            Dispatcher.UIThread.RunJobs();

            Assert.Single(workspace.DockLayout.Windows!);

            Assert.True(dockManager.ValidateDockable(dockDocC, mainPaneDock, DragAction.Move, DockOperation.Fill, bExecute: true));
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Equal(3, workspace.Panes.SelectMany(p => p.Tabs).Count());

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task DragFloatingDocumentDockBackToMainPane_AutoClosesEmptyFloatingWindow()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            using var workspace = CreateWorkspace(docA, docB);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var mainPaneDock = workspace.Panes[0].Dock!;
            var secondPaneDock = workspace.Panes[1].Dock!;

            workspace.DockFactory.FloatDockable(secondPaneDock);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(workspace.DockLayout.Windows!);

            var dockManager = new DockManager(new DockService());
            Assert.True(dockManager.ValidateDockable(secondPaneDock, mainPaneDock, DragAction.Move, DockOperation.Right, bExecute: true));
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Equal(2, workspace.Panes.Count);
            Assert.Contains(docA, workspace.Panes[0].Tabs);
            Assert.Contains(docB, workspace.Panes[1].Tabs);

            mainWindow.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task OpenFloatingDocumentInMainPane_AutoClosesEmptyFloatingWindow()
    {
        await fixture.Session.Dispatch(() =>
        {
            var docA = MakeDocument("MachineA");
            var docB = MakeDocument("MachineB");
            using var workspace = CreateWorkspace(docA, docB);

            workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
            workspace.Panes[0].OpenTab(docA);
            workspace.Panes[1].OpenTab(docB);

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var mainWindow = new Window { Width = 1200, Height = 800, Content = view };
            mainWindow.Show();
            Dispatcher.UIThread.RunJobs();

            var mainPane = workspace.Panes[0];
            var dockDocB = workspace.Panes[1].Dock!.VisibleDockables!
                .OfType<GraphDockDocument>()
                .Single();

            workspace.DockFactory.FloatDockable(dockDocB);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(workspace.DockLayout.Windows!);

            mainPane.OpenTab(docB);
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(workspace.DockLayout.Windows!);
            Assert.Single(workspace.Panes);
            Assert.Contains(docA, workspace.Panes[0].Tabs);
            Assert.Contains(docB, workspace.Panes[0].Tabs);

            mainWindow.Close();
        }, CancellationToken.None);
    }
}
