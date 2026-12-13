using Avalonia.Media;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class RuntimeSnapshotPollerTests
{
    private static MachineRuntimeSnapshot ParentSnapshot(
        MachineRunState state = MachineRunState.Running,
        MachineRuntimeSnapshot? activeSub = null) =>
        new("FlowA", state, "RunChild", null, null, null, null, null, [], activeSub);

    private static MachineRuntimeSnapshot ChildSnapshot(
        MachineRunState state = MachineRunState.Running,
        string? currentNodeId = "Polish") =>
        new("ChildFlow", state, currentNodeId, null, null, null, null, null, []);

    private static SystemRuntimeSnapshot System(params MachineRuntimeSnapshot[] stations) =>
        new(stations, 0, 0, 0, 0, InterruptSignal.None);

    private static (RuntimeSnapshotPoller Poller, GraphDocumentViewModel Parent, GraphDocumentViewModel Child) CreatePair()
    {
        var parent = GraphDocumentViewModel.FromDefinition(TestGraphs.FlowA, new ChildResolver(TestGraphs.ChildFlow));
        var child = GraphDocumentViewModel.FromDefinition(TestGraphs.ChildFlow);
        using var coordinator = new ScanCoordinator();
        var poller = new RuntimeSnapshotPoller(coordinator, parent, child);
        return (poller, parent, child);
    }

    [Fact]
    public void ApplySystemSnapshot_HighlightsParentAndNestedSubMachineSideBySide()
    {
        var (poller, parent, child) = CreatePair();

        poller.ApplySystemSnapshot(System(ParentSnapshot(activeSub: ChildSnapshot())));

        Assert.True(parent.Nodes.Single(n => n.Id == "RunChild").IsActive);
        Assert.Equal("打磨站", parent.Nodes.Single(n => n.Id == "RunChild").SubMachineActiveNodeTitle);
        Assert.True(child.Nodes.Single(n => n.Id == "Polish").IsActive);
    }

    [Fact]
    public void ApplySystemSnapshot_ClearsHighlight_WhenSubMachineNoLongerActive()
    {
        var (poller, parent, child) = CreatePair();

        poller.ApplySystemSnapshot(System(ParentSnapshot(activeSub: ChildSnapshot())));
        Assert.True(child.Nodes.Single(n => n.Id == "Polish").IsActive);

        // 子狀態機結束：父站快照不再帶 ActiveSubMachine
        poller.ApplySystemSnapshot(System(ParentSnapshot(activeSub: null)));

        Assert.True(parent.Nodes.Single(n => n.Id == "RunChild").IsActive);
        Assert.Null(parent.Nodes.Single(n => n.Id == "RunChild").SubMachineActiveNodeTitle);
        Assert.All(child.Nodes, n =>
        {
            Assert.False(n.IsActive);
            Assert.False(n.IsPaused);
            Assert.False(n.IsFaulted);
            Assert.False(n.IsAborted);
        });
    }

    [Fact]
    public void ApplySystemSnapshot_UnknownMachineDocumentGetsCleared()
    {
        var parent = GraphDocumentViewModel.FromDefinition(TestGraphs.FlowA);
        using var coordinator = new ScanCoordinator();
        var poller = new RuntimeSnapshotPoller(coordinator, parent);

        parent.ApplySnapshot(ParentSnapshot());
        Assert.True(parent.Nodes.Single(n => n.Id == "RunChild").IsActive);

        // 系統快照沒有 FlowA 站別 → 清除高亮
        poller.ApplySystemSnapshot(System(new MachineRuntimeSnapshot(
            "Other", MachineRunState.Idle, null, null, null, null, null, null, [])));

        Assert.All(parent.Nodes, n => Assert.False(n.IsActive));
    }
}

public class RuntimeHighlightTests
{
    [Fact]
    public void ApplySnapshot_AbortedState_MarksIsAbortedWithAlertBrush()
    {
        var document = GraphDocumentViewModel.FromDefinition(TestGraphs.FlowA);

        document.ApplySnapshot(new MachineRuntimeSnapshot(
            "FlowA", MachineRunState.Aborted, "ReadInput", null, null, null, "E-Stop pressed", "E-Stop", []));

        var step = document.Nodes.Single(n => n.Id == "ReadInput");
        Assert.True(step.IsAborted);
        Assert.False(step.IsActive);
        Assert.False(step.IsPaused);
        Assert.False(step.IsFaulted);
        Assert.Equal(Color.Parse("#FF2D55"), Assert.IsAssignableFrom<ISolidColorBrush>(step.HighlightBrush).Color);
    }

    [Fact]
    public void HighlightBrush_FaultedUsesRedPausedUsesAmberActiveUsesGreen()
    {
        var document = GraphDocumentViewModel.FromDefinition(TestGraphs.FlowA);
        var step = document.Nodes.Single(n => n.Id == "ReadInput");

        document.ApplySnapshot(new MachineRuntimeSnapshot(
            "FlowA", MachineRunState.Faulted, "ReadInput", null, null, "STEP_TIMEOUT", null, null, []));
        Assert.Equal(Color.Parse("#E74C3C"), Assert.IsAssignableFrom<ISolidColorBrush>(step.HighlightBrush).Color);

        document.ApplySnapshot(new MachineRuntimeSnapshot(
            "FlowA", MachineRunState.Paused, "ReadInput", null, null, null, null, null, []));
        Assert.Equal(Color.Parse("#F5A623"), Assert.IsAssignableFrom<ISolidColorBrush>(step.HighlightBrush).Color);

        document.ApplySnapshot(new MachineRuntimeSnapshot(
            "FlowA", MachineRunState.Running, "ReadInput", null, null, null, null, null, []));
        Assert.Equal(Color.Parse("#35D07F"), Assert.IsAssignableFrom<ISolidColorBrush>(step.HighlightBrush).Color);

        document.ApplySnapshot(new MachineRuntimeSnapshot(
            "FlowA", MachineRunState.Idle, null, null, null, null, null, null, []));
        Assert.Null(step.HighlightBrush);
    }

    [Fact]
    public void PortNameLabels_ShowForDecisionExitsAndHideForSingleNext()
    {
        var document = GraphDocumentViewModel.FromDefinition(TestGraphs.FlowA);

        var decision = document.Nodes.Single(n => n.Id == "CheckOk");
        Assert.All(decision.OutputPorts, p => Assert.True(p.ShowNameLabel));

        var go = document.Nodes.Single(n => n.Id == "Go");
        Assert.False(go.OutputPorts.Single().ShowNameLabel);
    }

    [Fact]
    public void NodeViewModel_SharesStaticBrushesAcrossInstances()
    {
        var a = new NodeViewModel { Id = "A", Kind = NodeKind.Step, IsActive = true };
        var b = new NodeViewModel { Id = "B", Kind = NodeKind.Step, IsActive = true };

        Assert.Same(a.NodeBackground, b.NodeBackground);
        Assert.Same(a.NodeBorderBrush, b.NodeBorderBrush);
        Assert.Same(a.HighlightBrush, b.HighlightBrush);
    }

    [Fact]
    public void MachineTreeItem_DifferentiatesRunningAndCompleted_AndExposesBadgeText()
    {
        var item = new MachineTreeItemViewModel { Name = "StationA", RunState = MachineRunState.Running };
        var runningBrush = item.StateBrush;
        Assert.Equal("RUN", item.StateBadgeText);

        item.RunState = MachineRunState.Completed;
        var completedBrush = item.StateBrush;
        Assert.Equal("DONE", item.StateBadgeText);
        Assert.NotEqual(
            Assert.IsAssignableFrom<ISolidColorBrush>(runningBrush).Color,
            Assert.IsAssignableFrom<ISolidColorBrush>(completedBrush).Color);

        item.RunState = MachineRunState.Paused;
        Assert.Equal("PAUSE", item.StateBadgeText);
        item.RunState = MachineRunState.Faulted;
        Assert.Equal("FAULT", item.StateBadgeText);
        item.RunState = MachineRunState.Aborted;
        Assert.Equal("ABORT", item.StateBadgeText);
        item.RunState = MachineRunState.Idle;
        Assert.Equal("IDLE", item.StateBadgeText);
    }

    [Fact]
    public void NodeViewModel_ExposesNonColorRuntimeStatusBadge()
    {
        var node = new NodeViewModel { Id = "Work", Kind = NodeKind.Step };
        Assert.False(node.HasRuntimeStatusBadge);
        Assert.Null(node.RuntimeStatusBadge);

        node.IsActive = true;
        Assert.True(node.HasRuntimeStatusBadge);
        Assert.Equal("ACTIVE", node.RuntimeStatusBadge);

        node.IsPaused = true;
        Assert.Equal("PAUSED", node.RuntimeStatusBadge);

        node.IsFaulted = true;
        Assert.Equal("FAULT", node.RuntimeStatusBadge);

        node.IsAborted = true;
        Assert.Equal("ABORT", node.RuntimeStatusBadge);
    }
}

internal sealed class ChildResolver(StateMachineDefinition child) : ISubMachineResolver
{
    public StateMachineDefinition? Resolve(string name) =>
        string.Equals(name, child.Name, StringComparison.Ordinal) ? child : null;
}

internal static class TestGraphs
{
    public static StateMachineDefinition FlowA => new()
    {
        Name = "FlowA",
        Nodes =
        [
            new NodeDefinition { Id = "Go", Kind = NodeKind.Start },
            new NodeDefinition { Id = "ReadInput", Kind = NodeKind.Step, TimeoutMs = 2000 },
            new NodeDefinition { Id = "CheckOk", Kind = NodeKind.Decision },
            new NodeDefinition { Id = "RunChild", Kind = NodeKind.SubMachine, SubMachineRef = "ChildFlow" },
            new NodeDefinition { Id = "JumpAhead", Kind = NodeKind.Link, LinkTarget = "Done" },
            new NodeDefinition { Id = "Done", Kind = NodeKind.Stop, StopOutcome = "Ok" },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "Go", Target = "ReadInput" },
            new TransitionDefinition { Source = "ReadInput", Port = "Next", Target = "CheckOk" },
            new TransitionDefinition { Source = "CheckOk", Port = "True", Target = "RunChild" },
            new TransitionDefinition { Source = "CheckOk", Port = "False", Target = "JumpAhead" },
            new TransitionDefinition { Source = "RunChild", Port = "Done", Target = "Done" },
        ],
    };

    public static StateMachineDefinition ChildFlow => new()
    {
        Name = "ChildFlow",
        Nodes =
        [
            new NodeDefinition { Id = "C1", Kind = NodeKind.Start },
            new NodeDefinition { Id = "Polish", Kind = NodeKind.Step, Title = "打磨站" },
            new NodeDefinition { Id = "C2", Kind = NodeKind.Stop },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "C1", Target = "Polish" },
            new TransitionDefinition { Source = "Polish", Target = "C2" },
        ],
    };
}