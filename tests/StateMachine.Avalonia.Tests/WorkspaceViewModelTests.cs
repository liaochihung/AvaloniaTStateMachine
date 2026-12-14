using System.Collections.Specialized;
using System.Reflection;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.Docking;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class WorkspaceViewModelTests
{


    private static GraphDocumentViewModel MakeDocument(string name, params (string Source, string Target)[] edges)
    {
        var builder = new StateMachineBuilder(name)
            .Start("start")
            .Step("work")
            .Stop("stop");
        foreach (var (source, target) in edges)
            builder.Transition(source, target);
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
    public void LayoutMode_SwitchesPaneCount()
    {
        var workspace = CreateWorkspace();
        Assert.Equal(WorkspaceLayoutMode.Single, workspace.LayoutMode);
        Assert.Single(workspace.Panes);

        workspace.LayoutMode = WorkspaceLayoutMode.SplitHorizontal;
        Assert.Equal(2, workspace.Panes.Count);

        workspace.LayoutMode = WorkspaceLayoutMode.SplitVertical;
        Assert.Equal(2, workspace.Panes.Count);

        workspace.LayoutMode = WorkspaceLayoutMode.ThreePane;
        Assert.Equal(3, workspace.Panes.Count);

        workspace.LayoutMode = WorkspaceLayoutMode.Single;
        Assert.Single(workspace.Panes);
        Assert.Same(workspace.Panes[0], workspace.ActivePane);
    }

    [Fact]
    public void OpenDocument_OpensOrFocusesTabInActivePane()
    {
        var first = MakeDocument("MachineA");
        var second = MakeDocument("MachineB");
        var workspace = CreateWorkspace(first, second);

        Assert.True(workspace.OpenDocument("MachineA"));
        var pane = workspace.ActivePane!;
        Assert.Contains(first, pane.Tabs);
        Assert.Same(first, pane.ActiveTab);
        Assert.Same(first, workspace.ActiveDocument);

        Assert.True(workspace.OpenDocument("MachineA"));
        Assert.Single(pane.Tabs);

        Assert.True(workspace.OpenDocument("MachineB"));
        Assert.Equal(2, pane.Tabs.Count);
        Assert.Same(second, pane.ActiveTab);

        Assert.False(workspace.OpenDocument("NoSuchMachine"));
    }

    [Fact]
    public void Pane_CloseTab_SelectsNeighbor()
    {
        var first = MakeDocument("MachineA");
        var second = MakeDocument("MachineB");
        var workspace = CreateWorkspace(first, second);
        workspace.OpenDocument("MachineA");
        workspace.OpenDocument("MachineB");
        var pane = workspace.ActivePane!;

        pane.CloseTab(second);
        Assert.Single(pane.Tabs);
        Assert.Same(first, pane.ActiveTab);
    }

    [Fact]
    public void OpenDocumentToSide_AutoSplitsAndOpensNeighborPane()
    {
        var first = MakeDocument("MachineA");
        var second = MakeDocument("MachineB");
        var workspace = CreateWorkspace(first, second);
        workspace.OpenDocument("MachineA");

        Assert.True(workspace.OpenDocumentToSide("MachineB"));
        Assert.Equal(WorkspaceLayoutMode.SplitHorizontal, workspace.LayoutMode);
        Assert.Equal(2, workspace.Panes.Count);
        Assert.Contains(second, workspace.Panes[1].Tabs);
        Assert.Same(second, workspace.Panes[1].ActiveTab);
        Assert.Same(workspace.Panes[1], workspace.ActivePane);

        // 已在並排模式下再次呼叫：聚焦相鄰窗格而不是新增
        Assert.True(workspace.OpenDocumentToSide("MachineA"));
        Assert.Equal(2, workspace.Panes.Count);
        Assert.Contains(first, workspace.Panes[0].Tabs);
        Assert.Same(workspace.Panes[0], workspace.ActivePane);
    }

    [Fact]
    public void OpenDocumentToSide_SubMachineDoubleClickChain()
    {
        var parent = MakeDocument("PickHead");
        var child = MakeDocument("PickDieSub");
        var workspace = CreateWorkspace(parent, child);
        workspace.OpenDocument("PickHead");

        workspace.OpenSubMachineSide("PickDieSub");
        Assert.Equal(WorkspaceLayoutMode.SplitHorizontal, workspace.LayoutMode);
        Assert.Contains(child, workspace.Panes[1].Tabs);

        workspace.OpenSubMachineSide(null);
        Assert.Equal(2, workspace.Panes.Count);
    }

    [Fact]
    public void EditorMode_SyncsAllRegisteredDocuments()
    {
        var first = MakeDocument("MachineA");
        var second = MakeDocument("MachineB");
        var workspace = CreateWorkspace(first, second);

        workspace.EditorMode = EditorMode.Design;
        Assert.Equal(EditorMode.Design, first.EditorMode);
        Assert.Equal(EditorMode.Design, second.EditorMode);
        Assert.True(workspace.IsDesignMode);

        var late = MakeDocument("MachineC");
        workspace.RegisterDocument(late);
        Assert.Equal(EditorMode.Design, late.EditorMode);

        workspace.EditorMode = EditorMode.Monitor;
        Assert.True(workspace.IsMonitorMode);
        Assert.All(workspace.Documents, d => Assert.Equal(EditorMode.Monitor, d.EditorMode));
    }

    [Fact]
    public void Tree_BuiltWithHierarchyAndStates()
    {
        var parentDef = new StateMachineBuilder("Parent")
            .Start("start")
            .SubMachine("child", "ChildMachine")
            .Stop("stop")
            .Transition("start", "child")
            .Transition("child", "stop")
            .BuildDefinition();
        var parent = GraphDocumentViewModel.FromDefinition(parentDef);
        var child = MakeDocument("ChildMachine");

        var workspace = CreateWorkspace(parent, child);

        Assert.Equal(2, workspace.TreeItems.Count);
        var childItem = workspace.TreeItems.Single(i => i.Name == "ChildMachine");
        Assert.Equal(1, childItem.Depth);
        var parentItem = workspace.TreeItems.Single(i => i.Name == "Parent");
        Assert.Equal(0, parentItem.Depth);
        Assert.Contains(childItem, parentItem.Children);
    }

    [Fact]
    public void CoordinatorCommands_DriveStationsAndSnapshotSync()
    {
        using var coordinator = new ScanCoordinator();
        var builderA = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop");
        var builderB = new StateMachineBuilder("StationB")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop");
        coordinator.AddStation(builderA.BuildInstance());
        coordinator.AddStation(builderB.BuildInstance());

        var workspace = CreateWorkspace(
            GraphDocumentViewModel.FromDefinition(builderA.BuildDefinition()),
            GraphDocumentViewModel.FromDefinition(builderB.BuildDefinition()));
        workspace.AttachCoordinator(coordinator);
        workspace.OpenDocument("StationA");

        workspace.StartCommand.Execute(null);
        Assert.Equal(MachineRunState.Running, TreeItem(workspace, "StationA").RunState);
        Assert.Equal(MachineRunState.Running, TreeItem(workspace, "StationB").RunState);

        workspace.PauseCommand.Execute(null);
        Assert.Equal(MachineRunState.Paused, TreeItem(workspace, "StationA").RunState);

        var ticksBefore = workspace.TickCount;
        workspace.SingleStepCommand.Execute(null);
        coordinator.ExecuteSingleCycle();
        workspace.ApplySystemSnapshot(coordinator.CurrentSnapshot!);
        Assert.True(workspace.TickCount > ticksBefore);

        workspace.TriggerEStopCommand.Execute(null);
        Assert.Equal(InterruptSignal.EStop, coordinator.ActiveInterrupt);
        coordinator.ExecuteSingleCycle();
        workspace.ApplySystemSnapshot(coordinator.CurrentSnapshot!);
        Assert.Equal(MachineRunState.Aborted, TreeItem(workspace, "StationA").RunState);
        Assert.Equal("E-STOP", workspace.ActiveInterruptText);

        workspace.ResetCommand.Execute(null);
        Assert.Equal(MachineRunState.Idle, TreeItem(workspace, "StationA").RunState);
        Assert.Equal(InterruptSignal.None, coordinator.ActiveInterrupt);
    }

    [Fact]
    public void ApplySystemSnapshot_UpdatesTelemetryAndHistory()
    {
        var document = MakeDocument("StationA", ("start", "work"), ("work", "stop"));
        var workspace = CreateWorkspace(document);
        workspace.OpenDocument("StationA");

        var snapshot = new MachineRuntimeSnapshot(
            "StationA",
            MachineRunState.Running,
            "work",
            TimeSpan.FromMilliseconds(12),
            null, null, null, null,
            [new TransitionRecord("start", null, "work", DateTimeOffset.UnixEpoch)]);
        var system = new SystemRuntimeSnapshot([snapshot], 42, 1.5, 3.25, 2.0, InterruptSignal.None);

        workspace.ApplySystemSnapshot(system);

        Assert.Equal(42, workspace.TickCount);
        Assert.Equal("42", workspace.TickCountText);
        Assert.Equal("1.50 ms", workspace.LastScanTimeText);
        Assert.Equal("3.25 ms", workspace.MaxScanTimeText);
        Assert.Equal("2.00 ms", workspace.AvgScanTimeText);
        Assert.Equal("None", workspace.ActiveInterruptText);
        Assert.Equal(MachineRunState.Running.ToString(), workspace.ActiveDocumentState);
        Assert.Single(workspace.RecentTransitions);
        Assert.Equal("work", workspace.RecentTransitions[0].ToNodeId);

        Assert.True(document.Nodes.Single(n => n.Id == "work").IsActive);
    }

    [Fact]
    public void OpenCodeRequested_IsForwardedFromDocuments()
    {
        var workspace = CreateWorkspace();
        OpenCodeRequestedEventArgs? received = null;
        workspace.OpenCodeRequested += (_, e) => received = e;

        workspace.NotifyOpenCodeRequested("StationA", "work");

        Assert.NotNull(received);
        Assert.Equal("StationA", received.MachineName);
        Assert.Equal("work", received.NodeId);
    }

    [Fact]
    public void PublicApi_DoesNotLeakThirdPartyUiTypes()
    {
        var assembly = typeof(StateMachineWorkspaceViewModel).Assembly;

        // Deep-module guardrail: no Nodify.* or Dock.* type may appear in the
        // public API surface (types, bases, interfaces, members, events).
        Assert.Empty(NodifyLeakScanner.ScanForLeaks(assembly));
        Assert.Empty(NodifyLeakScanner.ScanForNodifyLeaks(assembly));
        Assert.Empty(NodifyLeakScanner.ScanForDockLeaks(assembly));

        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.StateMachineWorkspaceViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.WorkspacePaneViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.MachineTreeItemViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.Controls.StateMachineWorkspaceView"));
    }

    [Fact]
    public void BuildTree_AttachesMultipleSubMachinesUnderSameParent()
    {
        var childA = MakeDocument("SubA", ("start", "stop"));
        var childB = MakeDocument("SubB", ("start", "stop"));
        var parentDef = new StateMachineDefinition
        {
            Name = "Parent",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "callA", Kind = NodeKind.SubMachine, SubMachineRef = "SubA" },
                new NodeDefinition { Id = "callB", Kind = NodeKind.SubMachine, SubMachineRef = "SubB" },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "callA" },
                new TransitionDefinition { Source = "callA", Target = "callB" },
                new TransitionDefinition { Source = "callB", Target = "stop" },
            ],
        };
        var parent = GraphDocumentViewModel.FromDefinition(parentDef);

        using var workspace = CreateWorkspace(parent, childA, childB);

        var root = Assert.Single(workspace.Tree);
        Assert.Equal("Parent", root.Name);
        Assert.Equal(2, root.Children.Count);
        Assert.Contains(root.Children, c => c.Name == "SubA");
        Assert.Contains(root.Children, c => c.Name == "SubB");
    }

    [Fact]
    public void ApplyLayoutPreset_PreservesAllOpenDocumentsAndRestoresActiveDocument()
    {
        var docA = MakeDocument("MachineA");
        var docB = MakeDocument("MachineB");
        var docC = MakeDocument("MachineC");
        using var workspace = CreateWorkspace(docA, docB, docC);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.ThreePane);
        workspace.Panes[0].OpenTab(docA);
        workspace.Panes[1].OpenTab(docB);
        workspace.Panes[2].OpenTab(docC);
        workspace.Panes[1].SelectTab(docB);
        Assert.Same(docB, workspace.ActiveDocument);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.Single);
        Assert.Equal(WorkspaceLayoutMode.Single, workspace.LayoutMode);
        Assert.Single(workspace.Panes);
        Assert.Equal(3, workspace.Panes[0].Tabs.Count);
        Assert.Contains(docA, workspace.Panes[0].Tabs);
        Assert.Contains(docB, workspace.Panes[0].Tabs);
        Assert.Contains(docC, workspace.Panes[0].Tabs);
        Assert.Same(docB, workspace.ActiveDocument);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.ThreePane);
        Assert.Equal(3, workspace.Panes.Count);
        var allOpen = workspace.Panes.SelectMany(p => p.Tabs).ToList();
        Assert.Equal(3, allOpen.Count);
        Assert.Same(docB, workspace.ActiveDocument);
    }

    [Fact]
    public void OpenDocument_WhenAlreadyOpenInAnotherPane_FocusesWithoutDuplicate()
    {
        var docA = MakeDocument("MachineA");
        var docB = MakeDocument("MachineB");
        using var workspace = CreateWorkspace(docA, docB);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
        workspace.Panes[0].OpenTab(docA);
        workspace.Panes[1].OpenTab(docB);
        Assert.Same(docB, workspace.ActiveDocument);

        Assert.True(workspace.OpenDocument("MachineA"));
        Assert.Same(docA, workspace.ActiveDocument);
        Assert.Same(workspace.Panes[0], workspace.ActivePane);
        Assert.Single(workspace.Panes[0].Tabs);
        Assert.Single(workspace.Panes[1].Tabs);
    }

    [Fact]
    public void CloseLastTab_RetainsAtLeastOneEmptyPaneAndClearsActiveDocument()
    {
        var docA = MakeDocument("MachineA");
        using var workspace = CreateWorkspace(docA);
        workspace.OpenDocument("MachineA");

        workspace.Panes[0].CloseTab(docA);

        Assert.Single(workspace.Panes);
        Assert.Empty(workspace.Panes[0].Tabs);
        Assert.Null(workspace.Panes[0].ActiveTab);
        Assert.Null(workspace.ActiveDocument);

        Assert.True(workspace.OpenDocument("MachineA"));
        Assert.Single(workspace.Panes[0].Tabs);
        Assert.Same(docA, workspace.ActiveDocument);
    }

    [Fact]
    public void SubMachineRef_EditThroughDocument_RebuildsWorkspaceTree_AndSupportsUndo()
    {
        var parentDef = new StateMachineBuilder("Parent")
            .Start("start")
            .SubMachine("child", "Unassigned")
            .Stop("stop")
            .Transition("start", "child")
            .Transition("child", "stop")
            .BuildDefinition();
        var parent = GraphDocumentViewModel.FromDefinition(parentDef);
        var child = MakeDocument("ChildMachine", ("start", "work"), ("work", "stop"));

        using var workspace = CreateWorkspace(parent, child);
        Assert.Equal(0, TreeItem(workspace, "ChildMachine").Depth);

        parent.SelectedNode = parent.Nodes.Single(n => n.Id == "child");
        parent.SelectedNodeSubMachineRef = "ChildMachine";

        Assert.Equal(1, TreeItem(workspace, "ChildMachine").Depth);
        Assert.Contains(TreeItem(workspace, "Parent").Children, c => c.Name == "ChildMachine");

        parent.Undo();
        Assert.Equal(0, TreeItem(workspace, "ChildMachine").Depth);
    }

    [Fact]
    public void ApplySystemSnapshot_AvoidsResettingRecentTransitions_WhenUnchangedOrAppended()
    {
        var document = MakeDocument("StationA", ("start", "work"), ("work", "stop"));
        using var workspace = CreateWorkspace(document);
        workspace.OpenDocument("StationA");

        var r1 = new TransitionRecord("start", null, "work", DateTimeOffset.UnixEpoch);
        var r2 = new TransitionRecord("work", null, "stop", DateTimeOffset.UnixEpoch.AddSeconds(1));

        workspace.ApplySystemSnapshot(new SystemRuntimeSnapshot(
            [new MachineRuntimeSnapshot("StationA", MachineRunState.Running, "work", null, null, null, null, null, [r1])],
            1, 0.1, 0.1, 0.1, InterruptSignal.None));
        Assert.Single(workspace.RecentTransitions);

        var actions = new List<NotifyCollectionChangedAction>();
        workspace.RecentTransitions.CollectionChanged += (_, e) => actions.Add(e.Action);

        // 歷程未變更的週期：不應觸發任何 CollectionChanged
        workspace.ApplySystemSnapshot(new SystemRuntimeSnapshot(
            [new MachineRuntimeSnapshot("StationA", MachineRunState.Running, "work", null, null, null, null, null, [r1])],
            2, 0.1, 0.1, 0.1, InterruptSignal.None));
        Assert.Empty(actions);

        // 增量追加一筆轉換：應只發出 Add，而非 Reset
        workspace.ApplySystemSnapshot(new SystemRuntimeSnapshot(
            [new MachineRuntimeSnapshot("StationA", MachineRunState.Completed, "stop", null, "Done", null, null, null, [r1, r2])],
            3, 0.1, 0.1, 0.1, InterruptSignal.None));
        Assert.Equal([NotifyCollectionChangedAction.Add], actions);
        Assert.Equal(2, workspace.RecentTransitions.Count);
        Assert.Equal("stop", workspace.RecentTransitions[1].ToNodeId);
    }

    [Fact]
    public void ControlCommands_UpdateCanExecute_AndInterruptBannerPropertiesAcrossLifecycle()
    {
        using var workspace = CreateWorkspace();
        Assert.False(workspace.StartCommand.CanExecute(null));
        Assert.False(workspace.PauseCommand.CanExecute(null));
        Assert.False(workspace.ResumeCommand.CanExecute(null));
        Assert.False(workspace.SingleStepCommand.CanExecute(null));
        Assert.False(workspace.ResetCommand.CanExecute(null));
        Assert.False(workspace.TriggerEStopCommand.CanExecute(null));
        Assert.False(workspace.IsInterruptActive);

        using var coordinator = new ScanCoordinator();
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        workspace.AttachCoordinator(coordinator);
        Assert.True(workspace.StartCommand.CanExecute(null));
        Assert.False(workspace.PauseCommand.CanExecute(null));
        Assert.False(workspace.ResetCommand.CanExecute(null));
        Assert.True(workspace.TriggerEStopCommand.CanExecute(null));

        workspace.StartCommand.Execute(null);
        Assert.False(workspace.StartCommand.CanExecute(null));
        Assert.True(workspace.PauseCommand.CanExecute(null));
        Assert.True(workspace.ResetCommand.CanExecute(null));

        workspace.PauseCommand.Execute(null);
        Assert.False(workspace.PauseCommand.CanExecute(null));
        Assert.True(workspace.ResumeCommand.CanExecute(null));
        Assert.True(workspace.SingleStepCommand.CanExecute(null));

        workspace.TriggerEStopCommand.Execute(null);
        Assert.True(workspace.IsInterruptActive);
        Assert.Contains("E-STOP", workspace.InterruptBannerMessage);
        Assert.False(workspace.StartCommand.CanExecute(null));
        Assert.False(workspace.TriggerEStopCommand.CanExecute(null));
        Assert.True(workspace.ResetCommand.CanExecute(null));

        workspace.ApplySystemSnapshot(new SystemRuntimeSnapshot([], 10, 0.5, 1.2, 0.7, InterruptSignal.EStop, OverrunCount: 3));
        Assert.True(workspace.HasOverruns);
        Assert.Equal("3", workspace.OverrunCountText);
    }

    [Fact]
    public void SelectDiagnosticCommand_SelectsReferencedNode_AndIgnoresMissingNode()
    {
        var document = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        using var workspace = CreateWorkspace(document);
        workspace.OpenDocument("FlowA");
        Assert.Null(document.SelectedNode);

        workspace.SelectDiagnosticCommand.Execute(new GraphDiagnostic(
            GraphIssue.DeadEndNode, "Dead end", NodeId: "work", Severity: GraphDiagnosticSeverity.Warning));
        Assert.Equal("work", document.SelectedNode?.Id);

        workspace.SelectDiagnosticCommand.Execute(new GraphDiagnostic(
            GraphIssue.MissingStart, "Global", NodeId: null));
        Assert.Equal("work", document.SelectedNode?.Id);
    }

    [Fact]
    public void IsReadOnlyMonitor_LocksEditorMode_AndBlocksDesignSwitch()
    {
        var first = MakeDocument("MachineA");
        using var workspace = CreateWorkspace(first);
        Assert.False(workspace.IsReadOnlyMonitor);
        Assert.True(workspace.ShowModeAndExecutionToolbar);

        workspace.IsReadOnlyMonitor = true;
        Assert.Equal(EditorMode.Monitor, workspace.EditorMode);
        Assert.False(workspace.ShowModeAndExecutionToolbar);
        Assert.Equal(EditorMode.Monitor, first.EditorMode);

        // 冪等：重複設定不抛例外、狀態不變
        workspace.IsReadOnlyMonitor = true;
        Assert.Equal(EditorMode.Monitor, workspace.EditorMode);

        // 外部切換至 Design 被忽略，且文件不同步 Design
        workspace.EditorMode = EditorMode.Design;
        Assert.Equal(EditorMode.Monitor, workspace.EditorMode);
        Assert.Equal(EditorMode.Monitor, first.EditorMode);
        Assert.False(workspace.ShowModeAndExecutionToolbar);

        // 解除後恢復可切換
        workspace.IsReadOnlyMonitor = false;
        Assert.True(workspace.ShowModeAndExecutionToolbar);
        workspace.EditorMode = EditorMode.Design;
        Assert.Equal(EditorMode.Design, workspace.EditorMode);
        Assert.Equal(EditorMode.Design, first.EditorMode);
    }

    [Fact]
    public void IsPollingPaused_BeforeAttach_DelaysPollerStart_AndResumeAppliesLatestSnapshot()
    {
        using var coordinator = new ScanCoordinator();
        var builder = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop");
        coordinator.AddStation(builder.BuildInstance());

        var document = GraphDocumentViewModel.FromDefinition(builder.BuildDefinition());
        using var workspace = CreateWorkspace(document);

        // AttachCoordinator 前已暫停：附加後不自動啟動計時器
        workspace.IsPollingPaused = true;
        workspace.AttachCoordinator(coordinator);
        Assert.False(workspace.IsPollingActive);

        coordinator.StartAll();
        coordinator.ExecuteSingleCycle();
        Assert.Equal(0, workspace.TickCount);
        Assert.False(document.Nodes.Single(n => n.Id == "work").IsActive);

        // 解除暫停：恢復輪詢並立即套用最新快照
        workspace.IsPollingPaused = false;
        Assert.True(workspace.IsPollingActive);
        Assert.True(workspace.TickCount > 0);
        Assert.True(document.Nodes.Single(n => n.Id == "work").IsActive);
    }

    [Fact]
    public void IsPollingPaused_TogglesPollerLifecycle_AndIsIdempotent()
    {
        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance());

        using var workspace = CreateWorkspace();
        workspace.AttachCoordinator(coordinator);
        Assert.True(workspace.IsPollingActive);

        workspace.IsPollingPaused = true;
        Assert.False(workspace.IsPollingActive);

        // 冪等：重複設定相同值不抛例外
        workspace.IsPollingPaused = true;
        Assert.False(workspace.IsPollingActive);

        workspace.IsPollingPaused = false;
        Assert.True(workspace.IsPollingActive);

        // 卸除 coordinator 後輪詢終止
        workspace.AttachCoordinator(null);
        Assert.False(workspace.IsPollingActive);
    }

    [Fact]
    public void CreateBlank_BuildsMinimalValidGraphAndCarriesNamespace()
    {
        var document = GraphDocumentViewModel.CreateBlank("FreshFlow", "Plant.Line2");

        Assert.Equal("FreshFlow", document.Name);
        Assert.Equal("Plant.Line2", document.GraphNamespace);
        Assert.Equal([NodeKind.Start, NodeKind.Stop], document.Nodes.Select(n => n.Kind).ToList());
        Assert.Single(document.Transitions);
        Assert.True(document.Validate().IsValid);
        Assert.Empty(document.Diagnostics);
        Assert.Null(document.SourceFilePath);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void CreateNewDocument_GeneratesUniqueNamesAndOpensValidBlankGraph()
    {
        using var workspace = CreateDesignWorkspace();

        Assert.True(workspace.CreateNewDocument());
        var first = Assert.Single(workspace.Documents);
        Assert.Equal("NewMachine1", first.Name);
        Assert.True(first.Validate().IsValid);
        Assert.Null(first.SourceFilePath);
        Assert.Contains(first, workspace.Panes[0].Tabs);
        Assert.Same(first, workspace.ActiveDocument);

        Assert.True(workspace.CreateNewDocument());
        Assert.True(workspace.CreateNewDocument("CustomFlow"));
        Assert.Equal(3, workspace.Documents.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(workspace.Documents, d => d.Name == "NewMachine2");
        Assert.Contains(workspace.Documents, d => d.Name == "CustomFlow");

        Assert.False(workspace.CreateNewDocument("CustomFlow"));
        Assert.Contains("已存在", workspace.DocumentOperationError);
        Assert.False(workspace.CreateNewDocument("Bad Name"));
        Assert.Contains("識別字", workspace.DocumentOperationError);
        Assert.Equal(3, workspace.Documents.Count);
    }

    [Fact]
    public void CloneDocument_DeepCopiesGraphAndNeverSharesSourceFilePath()
    {
        var path = TempJsonPath();
        try
        {
            var original = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
            original.SaveToFile(path);
            using var workspace = CreateDesignWorkspace(original);
            workspace.OpenDocument("FlowA");

            Assert.True(workspace.CloneDocument());
            var copy = workspace.Documents.Single(d => d.Name == "FlowACopy1");
            Assert.Null(copy.SourceFilePath);
            Assert.Equal(original.Nodes.Select(n => n.Id), copy.Nodes.Select(n => n.Id));
            Assert.Equal(original.Transitions.Select(t => t.SourcePort.NodeId), copy.Transitions.Select(t => t.SourcePort.NodeId));
            Assert.Same(copy, workspace.ActiveDocument);

            copy.AddNode(NodeKind.Step);
            Assert.Equal(3, original.Nodes.Count);
            Assert.Equal(4, copy.Nodes.Count);

            Assert.True(workspace.CloneDocument(copy, "RenamedCopy"));
            Assert.Contains("RenamedCopy", workspace.Documents.Select(d => d.Name));
            Assert.False(workspace.CloneDocument(copy, "RenamedCopy"));
            Assert.False(workspace.CloneDocument(MakeDocument("NotRegistered")));
            Assert.Equal(3, workspace.Documents.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RemoveDocument_ClosesTabsRebuildsTreeAndUnsubscribes_AndIsIdempotent()
    {
        var child = MakeDocument("ChildFlow", ("start", "work"), ("work", "stop"));
        var parentDefinition = new StateMachineBuilder("ParentFlow")
            .Start("start")
            .SubMachine("child", "ChildFlow")
            .Stop("stop")
            .Transition("start", "child")
            .Transition("child", "stop")
            .BuildDefinition();
        var parent = GraphDocumentViewModel.FromDefinition(parentDefinition);
        using var workspace = CreateDesignWorkspace(parent, child);

        workspace.ApplyLayoutPreset(WorkspaceLayoutMode.SplitHorizontal);
        workspace.Panes[0].OpenTab(parent);
        workspace.Panes[1].OpenTab(child);
        Assert.Same(child, workspace.ActiveDocument);
        Assert.Contains("ChildFlow", workspace.TreeItems.Select(i => i.Name));
        Assert.True(IsSubscribedToWorkspace(child, workspace));

        Assert.True(workspace.RemoveDocument());

        Assert.DoesNotContain(child, workspace.Documents);
        Assert.All(workspace.Panes, pane => Assert.DoesNotContain(child, pane.Tabs));
        Assert.DoesNotContain("ChildFlow", workspace.TreeItems.Select(i => i.Name));
        Assert.Same(parent, workspace.ActiveDocument);
        Assert.False(IsSubscribedToWorkspace(child, workspace));

        Assert.False(workspace.RemoveDocument(child));
        Assert.Single(workspace.Documents);
    }

    [Fact]
    public void RemoveDocument_DetachesDocumentFromPoller()
    {
        using var coordinator = new ScanCoordinator();
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop");
        coordinator.AddStation(station.BuildInstance());

        var document = GraphDocumentViewModel.FromDefinition(station.BuildDefinition());
        using var workspace = CreateDesignWorkspace(document);
        workspace.AttachCoordinator(coordinator);

        Assert.True(workspace.RemoveDocument(document));
        Assert.True(workspace.IsPollingActive);

        coordinator.StartAll();
        coordinator.ExecuteSingleCycle();
        workspace.ApplySystemSnapshot(coordinator.CurrentSnapshot!);

        Assert.DoesNotContain(document.Nodes, n => n.IsActive);
    }

    [Fact]
    public void ReloadDocumentFromFile_OverwritesGraphAndResetsUndoRedo()
    {
        var path = TempJsonPath();
        try
        {
            var document = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
            document.SaveToFile(path);
            Assert.Equal(path, document.SourceFilePath);
            using var workspace = CreateDesignWorkspace(document);
            workspace.OpenDocument("FlowA");

            document.AddNode(NodeKind.Step);
            Assert.True(document.CanUndo);

            var replacement = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
            {
                Name = "FlowA",
                Nodes =
                [
                    new NodeDefinition { Id = "go", Kind = NodeKind.Start, X = 40, Y = 40 },
                    new NodeDefinition { Id = "end", Kind = NodeKind.Stop, X = 40, Y = 240 },
                ],
                Transitions = [new TransitionDefinition { Source = "go", Target = "end" }],
            });
            File.WriteAllText(path, replacement.ToJson());

            Assert.True(workspace.ReloadDocumentFromFile());
            Assert.Equal(["go", "end"], document.Nodes.Select(n => n.Id).ToList());
            Assert.Single(document.Transitions);
            Assert.False(document.CanUndo);
            Assert.False(document.CanRedo);
            Assert.True(document.Validate().IsValid);
            Assert.Equal(path, document.SourceFilePath);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReloadDocumentFromFile_CorruptOrMissingFileKeepsDocumentAndReportsError()
    {
        var path = TempJsonPath();
        try
        {
            var document = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
            document.SaveToFile(path);
            using var workspace = CreateDesignWorkspace(document);

            document.AddNode(NodeKind.Decision);
            var nodeCount = document.Nodes.Count;
            var currentJson = document.ToJson();

            File.WriteAllText(path, "{ this is not valid json");
            Assert.False(workspace.ReloadDocumentFromFile(document));
            Assert.Contains("JSON", workspace.DocumentOperationError);

            File.Delete(path);
            Assert.False(workspace.ReloadDocumentFromFile(document));
            Assert.Contains(path, workspace.DocumentOperationError);

            var detached = MakeDocument("NoFileFlow", ("start", "work"), ("work", "stop"));
            Assert.False(workspace.ReloadDocumentFromFile(detached));
            Assert.NotNull(workspace.DocumentOperationError);

            Assert.Equal(nodeCount, document.Nodes.Count);
            Assert.Equal(currentJson, document.ToJson());
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void OpenDocumentFromFile_RegistersNewOrUpdateExistingWithSourceFilePath()
    {
        var path = TempJsonPath();
        try
        {
            var definition = new StateMachineBuilder("ImportedFlow")
                .Start("start")
                .Step("work")
                .Stop("stop")
                .Transition("start", "work")
                .Transition("work", "stop")
                .BuildDefinition();
            File.WriteAllText(path, StateMachineJsonSerializer.Serialize(definition));

            using var workspace = CreateDesignWorkspace();
            Assert.True(workspace.OpenDocumentFromFile(path));
            var document = Assert.Single(workspace.Documents);
            Assert.Equal("ImportedFlow", document.Name);
            Assert.Equal(path, document.SourceFilePath);
            Assert.True(document.Validate().IsValid);
            Assert.Same(document, workspace.ActiveDocument);
            Assert.Contains(document, workspace.Panes[0].Tabs);

            File.WriteAllText(path, StateMachineJsonSerializer.Serialize(definition with { Version = 2 }));
            Assert.True(workspace.OpenDocumentFromFile(path));
            Assert.Single(workspace.Documents);
            Assert.Same(document, workspace.Documents[0]);
            Assert.Equal(2, document.Version);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OpenDocumentFromFile_MissingOrInvalidFilePreservesWorkspaceAndReportsError()
    {
        var existing = MakeDocument("Existing", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(existing);
        workspace.OpenDocument("Existing");
        var beforeJson = existing.ToJson();

        Assert.False(workspace.OpenDocumentFromFile("/nonexistent/dir/missing.sm.json"));
        Assert.Contains("找不到檔案", workspace.DocumentOperationError);

        var corruptPath = TempJsonPath();
        var invalidPath = TempJsonPath();
        try
        {
            File.WriteAllText(corruptPath, "{{{");
            Assert.False(workspace.OpenDocumentFromFile(corruptPath));
            Assert.Contains("JSON", workspace.DocumentOperationError);

            var brokenDefinition = new StateMachineDefinition
            {
                Name = "BrokenFlow",
                Nodes = [new NodeDefinition { Id = "orphan", Kind = NodeKind.Step }],
                Transitions = [],
            };
            File.WriteAllText(invalidPath, StateMachineJsonSerializer.Serialize(brokenDefinition));
            Assert.False(workspace.OpenDocumentFromFile(invalidPath));
            Assert.False(string.IsNullOrWhiteSpace(workspace.DocumentOperationError));
        }
        finally
        {
            File.Delete(corruptPath);
            File.Delete(invalidPath);
        }

        Assert.Single(workspace.Documents);
        Assert.DoesNotContain("BrokenFlow", workspace.Documents.Select(d => d.Name));
        Assert.Equal(beforeJson, existing.ToJson());
        Assert.Same(existing, workspace.ActiveDocument);
    }

    [Fact]
    public void OpenDocumentFromFile_DanglingSubMachineRefStillRegisters()
    {
        var path = TempJsonPath();
        try
        {
            var definition = new StateMachineBuilder("ParentImport")
                .Start("start")
                .SubMachine("child", "NotYetOpened")
                .Stop("stop")
                .Transition("start", "child")
                .Transition("child", "stop")
                .BuildDefinition();
            File.WriteAllText(path, StateMachineJsonSerializer.Serialize(definition));

            using var workspace = CreateDesignWorkspace();
            Assert.True(workspace.OpenDocumentFromFile(path));
            var document = Assert.Single(workspace.Documents);
            Assert.Empty(document.Diagnostics);
            Assert.Null(workspace.DocumentOperationError);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SourceFilePath_FollowsSuccessfulSaveAndLoadButNotFailedLoad()
    {
        var firstPath = TempJsonPath();
        var secondPath = TempJsonPath();
        var brokenPath = TempJsonPath();
        try
        {
            var document = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
            Assert.Null(document.SourceFilePath);

            document.SaveToFile(firstPath);
            Assert.Equal(firstPath, document.SourceFilePath);

            var other = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
            {
                Name = "Other",
                Nodes =
                [
                    new NodeDefinition { Id = "go", Kind = NodeKind.Start },
                    new NodeDefinition { Id = "end", Kind = NodeKind.Stop },
                ],
                Transitions = [new TransitionDefinition { Source = "go", Target = "end" }],
            });
            other.SaveToFile(secondPath);

            document.LoadFromFile(secondPath);
            Assert.Equal(secondPath, document.SourceFilePath);
            Assert.Equal(other.Nodes.Select(n => n.Id), document.Nodes.Select(n => n.Id));

            File.WriteAllText(brokenPath, "{ not valid json");
            Assert.Throws<InvalidDataException>(() => document.LoadFromFile(brokenPath));
            Assert.Equal(secondPath, document.SourceFilePath);
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
            File.Delete(brokenPath);
        }
    }

    [Fact]
    public void DocumentLifecycleOperationsGuardedByDesignModeAndReadOnlyMonitor()
    {
        var document = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        using var workspace = CreateWorkspace(document);

        Assert.False(workspace.CreateNewDocument());
        Assert.False(workspace.CloneDocument(document, "FlowACopy1"));
        Assert.False(workspace.RemoveDocument(document));
        Assert.False(workspace.OpenDocumentFromFile("missing.sm.json"));
        Assert.False(workspace.ReloadDocumentFromFile(document));
        workspace.CreateNewDocumentCommand.Execute(null);
        Assert.Single(workspace.Documents);
        Assert.Empty(workspace.Panes[0].Tabs);

        workspace.EditorMode = EditorMode.Design;
        workspace.IsReadOnlyMonitor = true;
        Assert.Equal(EditorMode.Monitor, workspace.EditorMode);
        Assert.False(workspace.CreateNewDocument("Whatever"));
        Assert.False(workspace.CloneDocument(document));
        Assert.False(workspace.RemoveDocument());
        Assert.False(workspace.OpenDocumentFromFile("missing.sm.json"));
        Assert.False(workspace.ReloadDocumentFromFile(document));
        Assert.Single(workspace.Documents);

        workspace.IsReadOnlyMonitor = false;
        workspace.EditorMode = EditorMode.Design;
        Assert.True(workspace.IsDesignMode);

        workspace.CreateNewDocumentCommand.Execute(null);
        Assert.Contains("NewMachine1", workspace.Documents.Select(d => d.Name));

        workspace.OpenDocument("FlowA");
        workspace.CloneActiveDocumentCommand.Execute(null);
        Assert.Contains("FlowACopy1", workspace.Documents.Select(d => d.Name));

        workspace.RemoveDocumentCommand.Execute(null);
        Assert.DoesNotContain("FlowACopy1", workspace.Documents.Select(d => d.Name));
        Assert.Equal(2, workspace.Documents.Count);
    }

    private static GraphDocumentViewModel MakeParentWithSubRef(string parentName, string subMachineRef) =>
        GraphDocumentViewModel.FromDefinition(new StateMachineBuilder(parentName)
            .Start("start")
            .SubMachine("child", subMachineRef)
            .Stop("stop")
            .Transition("start", "child")
            .Transition("child", "stop")
            .BuildDefinition());

    private static GraphDockDocument FindDockDocument(
        StateMachineWorkspaceViewModel workspace,
        GraphDocumentViewModel document) =>
        workspace.DockFactory.GetAllDocumentDocks(workspace.DockLayout)
            .SelectMany(dock => dock.VisibleDockables?.OfType<GraphDockDocument>() ?? Enumerable.Empty<GraphDockDocument>())
            .Single(dockDoc => ReferenceEquals(dockDoc.Document, document));

    [Fact]
    public void RenameDocument_UpdatesNameTreeAndCascadesSubMachineReferences()
    {
        var child = MakeDocument("KitchenStation", ("start", "work"), ("work", "stop"));
        var parent = MakeParentWithSubRef("PizzaOrder", "KitchenStation");
        using var workspace = CreateDesignWorkspace(parent, child);

        var beforeRename = TreeItem(workspace, "KitchenStation");
        Assert.Equal(1, beforeRename.Depth);

        workspace.OpenDocument("KitchenStation");
        workspace.RenameActiveDocumentCommand.Execute("KitchenPrep");

        Assert.Null(workspace.DocumentOperationError);
        Assert.Equal("KitchenPrep", child.Name);
        Assert.Contains("KitchenPrep", workspace.Documents.Select(d => d.Name));
        Assert.DoesNotContain("KitchenStation", workspace.Documents.Select(d => d.Name));
        Assert.Equal(2, workspace.Documents.Count);
        Assert.Equal("KitchenPrep", parent.Nodes.Single(n => n.Kind == NodeKind.SubMachine).SubMachineRef);

        // 巢狀父子結構在改名後仍成立
        var renamedChild = TreeItem(workspace, "KitchenPrep");
        var parentItem = TreeItem(workspace, "PizzaOrder");
        Assert.Equal(1, renamedChild.Depth);
        Assert.Contains(renamedChild, parentItem.Children);

        // 同名 no-op：安全回傳 false，不產生变化
        Assert.False(workspace.RenameDocument(child, "KitchenPrep"));
        Assert.Null(workspace.DocumentOperationError);
    }

    [Fact]
    public void RenameDocument_UpdatesOwnSelfReferenceAndDockTitleAndId()
    {
        var selfRef = MakeParentWithSubRef("KitchenStation", "KitchenStation");
        using var workspace = CreateDesignWorkspace(selfRef);
        workspace.OpenDocument("KitchenStation");
        var dockDoc = FindDockDocument(workspace, selfRef);
        Assert.Equal("KitchenStation", dockDoc.Title);
        Assert.Equal("KitchenStation", dockDoc.Id);

        Assert.True(workspace.RenameDocument(selfRef, "KitchenPrep"));

        Assert.Equal("KitchenPrep", selfRef.Name);
        Assert.Equal("KitchenPrep", selfRef.Nodes.Single(n => n.Kind == NodeKind.SubMachine).SubMachineRef);
        Assert.Equal("KitchenPrep *", dockDoc.Title);
        Assert.Equal("KitchenPrep", dockDoc.Id);
        Assert.Same(selfRef, workspace.ActiveDocument);
        Assert.Contains(selfRef, workspace.ActivePane!.Tabs);
    }

    [Fact]
    public void RenameDocument_RejectsInvalidDuplicatesAndMissingDocumentWithoutChanges()
    {
        var child = MakeDocument("KitchenStation", ("start", "work"), ("work", "stop"));
        var other = MakeDocument("OtherFlow", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(child, other);
        workspace.OpenDocument("KitchenStation");
        var nodeIdsBefore = child.Nodes.Select(n => n.Id).ToList();

        Assert.False(workspace.RenameDocument(null, "Whatever"));
        Assert.Null(workspace.DocumentOperationError);
        Assert.False(workspace.RenameDocument(MakeDocument("NotRegistered"), "Whatever"));
        Assert.Null(workspace.DocumentOperationError);

        Assert.False(workspace.RenameDocument(child, "KitchenStation"));
        Assert.False(workspace.RenameDocument(child, "  KitchenStation  "));
        Assert.Null(workspace.DocumentOperationError);

        foreach (var invalid in new[] { "Pizza Prep", "", "   ", "1Kitchen", "Kitchen-New", "class" })
        {
            Assert.False(workspace.RenameDocument(child, invalid));
            Assert.Contains("識別字", workspace.DocumentOperationError);
        }

        Assert.False(workspace.RenameDocument(child, "OtherFlow"));
        Assert.Contains("已存在", workspace.DocumentOperationError);

        Assert.Equal("KitchenStation", child.Name);
        Assert.Equal(nodeIdsBefore, child.Nodes.Select(n => n.Id));
        Assert.Equal(2, workspace.Documents.Count);
        Assert.Equal(2, workspace.TreeItems.Count);
        Assert.Equal("KitchenStation", FindDockDocument(workspace, child).Title);
    }

    [Fact]
    public void RenameDocument_IsBlockedInMonitorReadOnlyAndCoordinatorAttached()
    {
        var document = MakeDocument("StationA", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(document);
        Assert.True(workspace.RenameDocument(document, "StationB"));

        workspace.EditorMode = EditorMode.Monitor;
        Assert.False(workspace.RenameDocument(document, "StationC"));
        Assert.Contains("Design", workspace.DocumentOperationError);

        workspace.IsReadOnlyMonitor = true;
        Assert.Equal(EditorMode.Monitor, workspace.EditorMode);
        Assert.False(workspace.RenameDocument(document, "StationD"));

        workspace.IsReadOnlyMonitor = false;
        workspace.EditorMode = EditorMode.Design;

        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(new StateMachineBuilder("StationB")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance());
        workspace.AttachCoordinator(coordinator);

        Assert.False(workspace.RenameDocument(document, "StationE"));
        Assert.Contains("ScanCoordinator", workspace.DocumentOperationError);
        Assert.Equal("StationB", document.Name);
        Assert.Equal("StationB", TreeItem(workspace, "StationB").Name);
        Assert.Single(workspace.Documents);
    }

    [Fact]
    public void RenameDocument_TrimsWhitespaceAndSaveWritesRenamedName()
    {
        var path = TempJsonPath();
        try
        {
            var child = MakeDocument("KitchenStation", ("start", "work"), ("work", "stop"));
            var parent = MakeParentWithSubRef("PizzaOrder", "KitchenStation");
            using var workspace = CreateDesignWorkspace(child, parent);
            child.SaveToFile(path);

            Assert.True(workspace.RenameDocument(child, "  KitchenPrep  "));
            Assert.Equal("KitchenPrep", child.Name);

            child.SaveToFile(path);
            var json = File.ReadAllText(path);
            Assert.Contains("\"name\": \"KitchenPrep\"", json);
            Assert.DoesNotContain("KitchenStation", json);
            Assert.Equal("KitchenPrep", parent.Nodes.Single(n => n.Kind == NodeKind.SubMachine).SubMachineRef);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TreeItems_IsSelectedTracksActiveDocumentAcrossOpenSwitchRenameAndClose()
    {
        var docA = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        var docB = MakeDocument("FlowB", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(docA, docB);

        Assert.False(TreeItem(workspace, "FlowA").IsSelected);
        Assert.False(TreeItem(workspace, "FlowB").IsSelected);

        workspace.OpenDocument("FlowA");
        Assert.True(TreeItem(workspace, "FlowA").IsSelected);
        Assert.False(TreeItem(workspace, "FlowB").IsSelected);

        workspace.OpenDocument("FlowB");
        Assert.False(TreeItem(workspace, "FlowA").IsSelected);
        Assert.True(TreeItem(workspace, "FlowB").IsSelected);

        Assert.True(workspace.RenameDocument(docB, "FlowBRenamed"));
        Assert.False(TreeItem(workspace, "FlowA").IsSelected);
        Assert.True(TreeItem(workspace, "FlowBRenamed").IsSelected);

        workspace.Panes[0].CloseTab(docB);
        workspace.Panes[0].CloseTab(docA);
        Assert.Null(workspace.ActiveDocument);
        Assert.False(TreeItem(workspace, "FlowA").IsSelected);
        Assert.False(TreeItem(workspace, "FlowBRenamed").IsSelected);
    }

    [Fact]
    public void ConnectionSource_SyncsWithActiveDocumentSelectedNodeAndAvoidsTargetCollision()
    {
        var docA = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        var docB = MakeDocument("FlowB", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(docA, docB);

        workspace.OpenDocument("FlowA");
        var startA = docA.Nodes.Single(n => n.Id == "start");
        var workA = docA.Nodes.Single(n => n.Id == "work");
        var stopA = docA.Nodes.Single(n => n.Id == "stop");

        docA.SelectedNode = startA;
        Assert.Same(startA, workspace.ConnectionSource);

        // Selecting the node currently in ConnectionTarget clears ConnectionTarget
        workspace.ConnectionTarget = workA;
        docA.SelectedNode = workA;
        Assert.Same(workA, workspace.ConnectionSource);
        Assert.Null(workspace.ConnectionTarget);

        // Clicking blank canvas (SelectedNode = null) clears ConnectionSource
        docA.SelectedNode = null;
        Assert.Null(workspace.ConnectionSource);

        // Deleting the node held in ConnectionSource clears ConnectionSource
        docA.SelectedNode = stopA;
        Assert.Same(stopA, workspace.ConnectionSource);
        docA.DeleteSelected();
        Assert.Null(workspace.ConnectionSource);

        // Switching ActiveDocument updates ConnectionSource and clears stale ConnectionTarget
        workspace.ConnectionTarget = startA;
        var startB = docB.Nodes.Single(n => n.Id == "start");
        docB.SelectedNode = startB;
        workspace.OpenDocument("FlowB");
        Assert.Same(startB, workspace.ConnectionSource);
        Assert.Null(workspace.ConnectionTarget);
    }

    [Fact]
    public void DocumentAndConnectionCommands_DisabledWhenNoActiveDocument()
    {
        var doc = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(doc);

        Assert.False(workspace.HasActiveDocument);
        Assert.False(workspace.CanReloadActiveDocument);
        Assert.False(workspace.CloneActiveDocumentCommand.CanExecute(null));
        Assert.False(workspace.RemoveDocumentCommand.CanExecute(null));
        Assert.False(workspace.ReloadDocumentFromFileCommand.CanExecute(null));
        Assert.False(workspace.AddConnectionCommand.CanExecute(null));

        workspace.OpenDocument("FlowA");
        Assert.True(workspace.HasActiveDocument);
        Assert.False(workspace.CanReloadActiveDocument);
        Assert.True(workspace.CloneActiveDocumentCommand.CanExecute(null));
        Assert.True(workspace.RemoveDocumentCommand.CanExecute(null));
        Assert.False(workspace.ReloadDocumentFromFileCommand.CanExecute(null));

        doc.SourceFilePath = TempJsonPath();
        Assert.True(workspace.CanReloadActiveDocument);
        Assert.True(workspace.ReloadDocumentFromFileCommand.CanExecute(null));

        var start = doc.Nodes.Single(n => n.Id == "start");
        var stop = doc.Nodes.Single(n => n.Id == "stop");
        doc.SelectedNode = start;
        Assert.False(workspace.AddConnectionCommand.CanExecute(null));
        workspace.ConnectionTarget = stop;
        Assert.True(workspace.AddConnectionCommand.CanExecute(null));

        workspace.Panes[0].CloseTab(doc);
        Assert.False(workspace.HasActiveDocument);
        Assert.False(workspace.CloneActiveDocumentCommand.CanExecute(null));
        Assert.False(workspace.RemoveDocumentCommand.CanExecute(null));
        Assert.False(workspace.AddConnectionCommand.CanExecute(null));
    }

    [Fact]
    public async Task DirtyDocument_UpdatesDockTabTitleAndGuardsTabCloseWithUnsavedPrompt()
    {
        var doc = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        using var workspace = CreateDesignWorkspace(doc);
        workspace.OpenDocument("FlowA");

        var dockDoc = FindDockDocument(workspace, doc);
        Assert.Equal("FlowA", dockDoc.Title);

        doc.AddNode(NodeKind.Step);
        Assert.True(doc.IsDirty);
        Assert.Equal("FlowA *", dockDoc.Title);

        // 1. Cancel keeps tab open
        var promptChoice = UnsavedChangesChoice.Cancel;
        workspace.ConfirmCloseDirtyDocumentAsync = _ => Task.FromResult(promptChoice);
        workspace.DockFactory.CloseDockable(dockDoc);
        await Task.Yield();
        Assert.Contains(doc, workspace.Panes[0].Tabs);

        // 2. Save with failing/cancelled save keeps tab open
        promptChoice = UnsavedChangesChoice.Save;
        var saveResult = false;
        var saveCalled = 0;
        workspace.SaveDocumentAsyncHandler = _ =>
        {
            saveCalled++;
            return Task.FromResult(saveResult);
        };
        workspace.DockFactory.CloseDockable(dockDoc);
        await Task.Yield();
        Assert.Equal(1, saveCalled);
        Assert.Contains(doc, workspace.Panes[0].Tabs);

        // 3. Save succeeding closes tab
        saveResult = true;
        workspace.DockFactory.CloseDockable(dockDoc);
        await Task.Yield();
        Assert.Equal(2, saveCalled);
        Assert.DoesNotContain(doc, workspace.Panes[0].Tabs);

        // 4. Reopen still dirty and Discard reverts changes and closes without saving
        workspace.OpenDocument("FlowA");
        var reopenedDockDoc = FindDockDocument(workspace, doc);
        promptChoice = UnsavedChangesChoice.Discard;
        workspace.DockFactory.CloseDockable(reopenedDockDoc);
        await Task.Yield();
        Assert.Equal(2, saveCalled);
        Assert.DoesNotContain(doc, workspace.Panes[0].Tabs);
        Assert.False(doc.IsDirty);
        Assert.Equal(3, doc.Nodes.Count);

        workspace.OpenDocument("FlowA");
        Assert.Equal("FlowA", FindDockDocument(workspace, doc).Title);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void Dispose_UnsubscribesActiveDocumentSelectedNodeSync()
    {
        var doc = MakeDocument("FlowA", ("start", "work"), ("work", "stop"));
        var workspace = CreateDesignWorkspace(doc);
        workspace.OpenDocument("FlowA");

        var start = doc.Nodes.Single(n => n.Id == "start");
        var work = doc.Nodes.Single(n => n.Id == "work");
        doc.SelectedNode = start;
        Assert.Same(start, workspace.ConnectionSource);

        workspace.Dispose();

        doc.SelectedNode = work;
        Assert.Same(start, workspace.ConnectionSource);
    }

    private static StateMachineWorkspaceViewModel CreateDesignWorkspace(params GraphDocumentViewModel[] documents)
    {
        var workspace = CreateWorkspace(documents);
        workspace.EditorMode = EditorMode.Design;
        return workspace;
    }

    private static string TempJsonPath() =>
        Path.Combine(Path.GetTempPath(), $"sm-ws-{Guid.NewGuid():N}.sm.json");

    private static bool IsSubscribedToWorkspace(
        GraphDocumentViewModel document,
        StateMachineWorkspaceViewModel workspace)
    {
        var field = typeof(GraphDocumentViewModel)
            .GetField("StructureChanged", BindingFlags.Instance | BindingFlags.NonPublic);
        var handlers = (MulticastDelegate?)field?.GetValue(document);
        return handlers is not null
            && handlers.GetInvocationList().Any(handler => ReferenceEquals(handler.Target, workspace));
    }

    private static MachineTreeItemViewModel TreeItem(StateMachineWorkspaceViewModel workspace, string name) =>
        workspace.TreeItems.Single(i => i.Name == name);

}