using Xunit;

namespace StateMachine.Core.Tests;

public class StateMachineBuilderTests
{
    [Fact]
    public void FluentChain_BuildsRunnableMachine_EndToEnd()
    {
        var entered = false;
        var instance = new StateMachineBuilder("PickHead")
            .Start()
            .Step("Align", onEnter: _ => entered = true, onTick: _ => StepOutcome.Next)
            .Decision("Ready", _ => "OK")
            .Transition("start", "Align")
            .Transition("Align", "Ready")
            .Transition("Ready", "Done", port: "OK")
            .Transition("Ready", "stop", port: "Fail")
            .Step("Done", onTick: _ => StepOutcome.Next)
            .Transition("Done", "stop")
            .Stop(outcome: "Passed")
            .BuildInstance();

        Assert.True(instance.Start());
        Assert.True(entered); // Start 進入 Align 時觸發 onEnter
        Assert.Equal("Align", instance.CurrentNodeId);

        instance.Tick(); // Align Next → Ready
        instance.Tick(); // Ready OK → Done
        instance.Tick(); // Done → stop(Passed)

        Assert.Equal(MachineRunState.Completed, instance.State);
        Assert.Equal("Passed", instance.FinalOutcome);
    }

    [Fact]
    public void Nodes_GetAutomaticGridCoordinates()
    {
        var definition = new StateMachineBuilder("Grid")
            .Start()
            .Step("a", title: "Step A")
            .Step("b")
            .Stop()
            .BuildDefinition();

        Assert.Equal("Step A", definition.NodeById("a")!.Title);
        Assert.All(definition.Nodes, n => Assert.Equal(0, n.X));
        Assert.Equal([0d, 130d, 260d, 390d], definition.Nodes.Select(n => n.Y));

        var wrapped = new StateMachineBuilder("Wrap");
        for (var i = 0; i < 7; i++)
            wrapped.Step($"n{i}");
        var nodes = wrapped.BuildDefinition().Nodes;
        Assert.Equal(240d, nodes[6].X);
        Assert.Equal(0d, nodes[6].Y);
    }

    [Fact]
    public void SubMachine_WithFactory_RunsNestedAndRoutesByOutcome()
    {
        var instance = new StateMachineBuilder("Parent")
            .Start()
            .Step("prep", onTick: _ => StepOutcome.Next)
            .SubMachine("grab", "PickDieSub", factory: _ => new StateMachineBuilder("PickDieSub")
                .Start()
                .Step("vacuum", onTick: _ => StepOutcome.To("Pass"))
                .Transition("start", "vacuum")
                .Transition("vacuum", "stop", port: "Pass")
                .Stop(outcome: "Pass")
                .BuildInstance())
            .Transition("start", "prep")
            .Transition("prep", "grab")
            .Transition("grab", "finish", port: "Pass")
            .Transition("finish", "stop")
            .Step("finish", onTick: _ => StepOutcome.Next)
            .Stop(outcome: "AllDone")
            .BuildInstance();

        instance.Start();
        instance.Tick(); // prep Next → grab（子機啟動）
        Assert.Equal(MachineRunState.Running, instance.CaptureSnapshot().ActiveSubMachine!.State);

        instance.Tick(); // 子 vacuum To("Pass") → 子 stop(Pass) → 父沿 Pass → finish
        instance.Tick(); // finish → stop(AllDone)

        Assert.Equal(MachineRunState.Completed, instance.State);
        Assert.Equal("AllDone", instance.FinalOutcome);
    }

    [Fact]
    public void BuildInstance_InvalidGraph_Throws()
    {
        // 缺 Stop 節點 → 圖驗證失敗
        Assert.Throws<ArgumentException>(() => new StateMachineBuilder("Broken")
            .Start()
            .Step("work")
            .Transition("start", "work")
            .BuildInstance());

        // 無任何 Transition → 圖驗證失敗
        Assert.Throws<ArgumentException>(() => new StateMachineBuilder("Broken")
            .Start()
            .Step("work")
            .BuildInstance());
    }

    [Fact]
    public void DuplicateNodeId_Throws()
    {
        Assert.Throws<ArgumentException>(() => new StateMachineBuilder("Dup")
            .Start("s1")
            .Step("work")
            .Step("work"));
    }

    [Fact]
    public void Link_And_Transition_Chain_WorksThroughBuilder()
    {
        var instance = new StateMachineBuilder("Chained")
            .Start()
            .Link("jump", "work")
            .Step("work", onTick: _ => StepOutcome.Next)
            .Transition("start", "jump")
            .Step("end")
            .Stop()
            .BuildInstance();

        Assert.True(instance.Start());
        Assert.Equal("work", instance.CurrentNodeId); // start → jump(Link) → work
    }

    [Fact]
    public void InvalidName_Throws()
    {
        Assert.Throws<ArgumentException>(() => new StateMachineBuilder("1abc"));
    }

    [Fact]
    public void SubMachine_TwoNodesWithSameRef_UseDistinctFactoriesByNodeId()
    {
        var ranNodes = new List<string>();
        var machine = new StateMachineBuilder("Parent")
            .Start()
            .SubMachine("subOne", "Worker", factory: _ => new StateMachineBuilder("Worker")
                .Start()
                .Step("work", onTick: _ => { ranNodes.Add("one"); return StepOutcome.Next; })
                .Stop("stop", outcome: "Next")
                .Transition("start", "work")
                .Transition("work", "stop")
                .BuildInstance())
            .SubMachine("subTwo", "Worker", factory: _ => new StateMachineBuilder("Worker")
                .Start()
                .Step("work", onTick: _ => { ranNodes.Add("two"); return StepOutcome.Next; })
                .Stop("stop", outcome: "Next")
                .Transition("start", "work")
                .Transition("work", "stop")
                .BuildInstance())
            .Stop()
            .Transition("start", "subOne")
            .Transition("subOne", "subTwo")
            .Transition("subTwo", "stop")
            .BuildInstance();

        machine.Start();
        for (var i = 0; i < 6 && machine.State == MachineRunState.Running; i++)
            machine.Tick();

        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal(["one", "two"], ranNodes);
    }
}