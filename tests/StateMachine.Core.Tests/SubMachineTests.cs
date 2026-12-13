using Xunit;

namespace StateMachine.Core.Tests;

public class SubMachineTests
{
    private static StateMachineDefinition ChildMachine(string stopOutcome = "Pass") => new()
    {
        Name = "Child",
        Nodes =
        [
            new NodeDefinition { Id = "start", Kind = NodeKind.Start },
            new NodeDefinition { Id = "work", Kind = NodeKind.Step },
            new NodeDefinition { Id = "stop", Kind = NodeKind.Stop, StopOutcome = stopOutcome },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "start", Target = "work" },
            new TransitionDefinition { Source = "work", Target = "stop" },
        ],
    };

    private static MachineStepHandlers WorkThenNext =>
        new() { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => StepOutcome.Next } };

    private static StateMachineDefinition TwoStepChild() => new()
    {
        Name = "Child",
        Nodes =
        [
            new NodeDefinition { Id = "start", Kind = NodeKind.Start },
            new NodeDefinition { Id = "w1", Kind = NodeKind.Step },
            new NodeDefinition { Id = "w2", Kind = NodeKind.Step },
            new NodeDefinition { Id = "stop", Kind = NodeKind.Stop, StopOutcome = "Pass" },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "start", Target = "w1" },
            new TransitionDefinition { Source = "w1", Target = "w2" },
            new TransitionDefinition { Source = "w2", Target = "stop" },
        ],
    };

    private static MachineStepHandlers TwoStepHandlers =>
        new()
        {
            Steps = new Dictionary<string, StepHandler>
            {
                ["w1"] = _ => StepOutcome.Next,
                ["w2"] = _ => StepOutcome.Next,
            },
        };

    private static StateMachineDefinition ParentMachine(
        IReadOnlyList<TransitionDefinition> subExits,
        IReadOnlyList<NodeDefinition>? extraNodes = null)
    {
        var nodes = new List<NodeDefinition>
        {
            new() { Id = "start", Kind = NodeKind.Start },
            new() { Id = "run", Kind = NodeKind.Step },
            new() { Id = "sub", Kind = NodeKind.SubMachine, SubMachineRef = "Child" },
        };
        nodes.AddRange(extraNodes ?? []);

        var transitions = new List<TransitionDefinition>
        {
            new() { Source = "start", Target = "run" },
            new() { Source = "run", Target = "sub" },
        };
        transitions.AddRange(subExits);

        return new StateMachineDefinition
        {
            Name = "Parent",
            Nodes = nodes,
            Transitions = transitions,
        };
    }

    private static StateMachineInstance BuildParent(
        StateMachineDefinition parent,
        StateMachineDefinition child,
        MachineStepHandlers? childHandlers = null,
        Microsoft.Extensions.Time.Testing.FakeTimeProvider? time = null) =>
        new(
            parent,
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["run"] = _ => StepOutcome.Next } },
            time,
            subMachineFactory: node => node.SubMachineRef == "Child" ? new StateMachineInstance(child, childHandlers ?? WorkThenNext, time) : null);

    [Fact]
    public void CompletedChild_RoutesParentByFinalOutcomePort()
    {
        var parent = ParentMachine(
        [
            new TransitionDefinition { Source = "sub", Port = "Pass", Target = "ok" },
            new TransitionDefinition { Source = "sub", Port = "Next", Target = "err" },
        ],
        [
            new NodeDefinition { Id = "ok", Kind = NodeKind.Stop, StopOutcome = "Passed" },
            new NodeDefinition { Id = "err", Kind = NodeKind.Stop, StopOutcome = "Failed" },
        ]);
        var machine = BuildParent(parent, ChildMachine("Pass"));

        machine.Start();          // run
        machine.Tick();           // run Next → sub（子機啟動）
        machine.Tick();           // 子 work Next
        machine.Tick();           // 子 stop("Pass") → 父沿 "Pass" → ok → done

        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("Passed", machine.FinalOutcome);
        Assert.Null(machine.CaptureSnapshot().ActiveSubMachine);
    }

    [Fact]
    public void ChildOutcomeWithoutExactPort_FallsBackToNext()
    {
        var parent = ParentMachine(
        [
            new TransitionDefinition { Source = "sub", Port = "Next", Target = "done" },
        ],
        [new NodeDefinition { Id = "done", Kind = NodeKind.Stop, StopOutcome = "Finished" }]);
        var machine = BuildParent(parent, ChildMachine("Weird"));

        machine.Start();
        machine.Tick();
        machine.Tick();
        machine.Tick();

        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("Finished", machine.FinalOutcome);
    }

    [Fact]
    public void ChildOutcomeWithoutExactOrNextPort_FaultsMissingExit()
    {
        var parent = ParentMachine(
        [
            new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" },
        ],
        [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]);
        var machine = BuildParent(parent, ChildMachine("Weird"));

        machine.Start();
        machine.Tick();
        machine.Tick();
        machine.Tick();

        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("MISSING_EXIT", machine.FaultCode);
    }

    [Fact]
    public void FaultedChild_WithFaultPort_TakesExit()
    {
        var parent = ParentMachine(
        [
            new TransitionDefinition { Source = "sub", Port = "Fault", Target = "recover" },
            new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" },
            new TransitionDefinition { Source = "recover", Target = "done" },
        ],
        [
            new NodeDefinition { Id = "recover", Kind = NodeKind.Step },
            new NodeDefinition { Id = "done", Kind = NodeKind.Stop },
        ]);
        var childFaulting = new StateMachineDefinition
        {
            Name = "Child",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "work", Kind = NodeKind.Step },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "work" },
                new TransitionDefinition { Source = "work", Target = "stop" },
            ],
        };
        var machine = BuildParent(parent, childFaulting, new MachineStepHandlers
        {
            Steps = new Dictionary<string, StepHandler> { ["work"] = _ => StepOutcome.Fault("VAC", "vacuum fail") },
        });

        machine.Start();
        machine.Tick();
        machine.Tick(); // 子 Fault("VAC") → 父沿 "Fault" → recover

        Assert.Equal(MachineRunState.Running, machine.State);
        Assert.Equal("recover", machine.CurrentNodeId);
    }

    [Fact]
    public void FaultedChild_WithoutFaultPort_ParentFaultsKeepingChildCode()
    {
        var parent = ParentMachine(
        [
            new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" },
        ],
        [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]);
        var childFaulting = new StateMachineDefinition
        {
            Name = "Child",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "work", Kind = NodeKind.Step },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "work" },
                new TransitionDefinition { Source = "work", Target = "stop" },
            ],
        };
        var machine = BuildParent(parent, childFaulting, new MachineStepHandlers
        {
            Steps = new Dictionary<string, StepHandler> { ["work"] = _ => StepOutcome.Fault("VAC", "vacuum fail") },
        });

        machine.Start();
        machine.Tick();
        machine.Tick();

        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("VAC", machine.FaultCode);
        Assert.Equal("vacuum fail", machine.FaultMessage);
        Assert.NotNull(machine.CaptureSnapshot().ActiveSubMachine);
    }

    [Fact]
    public void ParentCascade_PauseResumeStepOnceResetAbort_SyncChild()
    {
        var machine = BuildParent(
            ParentMachine([new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]),
            TwoStepChild(),
            TwoStepHandlers);

        machine.Start();
        machine.Tick();          // run → sub（子 w1）
        Assert.Equal("w1", machine.CaptureSnapshot().ActiveSubMachine!.CurrentNodeId);

        Assert.True(machine.Pause());
        Assert.Equal(MachineRunState.Paused, machine.CaptureSnapshot().ActiveSubMachine!.State);
        Assert.False(machine.Tick());

        Assert.True(machine.StepOnce()); // 子 w1 Next → w2，父維持 Paused
        var afterStep = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Paused, machine.State);
        Assert.Equal("w2", afterStep.ActiveSubMachine!.CurrentNodeId);

        machine.Resume();
        machine.Tick();          // 子 w2 Next → 子 stop(Pass)
        machine.Tick();          // 父沿 "Pass" → done
        Assert.Equal(MachineRunState.Completed, machine.State);
    }

    [Fact]
    public void StepOnce_AtSubMachineNode_AdvancesChildExactlyOneTickAndStaysPaused()
    {
        var machine = BuildParent(
            ParentMachine([new TransitionDefinition { Source = "sub", Port = "Next", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]),
            TwoStepChild(),
            TwoStepHandlers);

        machine.Start();
        machine.Tick();          // → sub（子 w1）
        machine.Pause();

        Assert.True(machine.StepOnce());
        var snapshot = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Paused, machine.State);
        Assert.Equal(MachineRunState.Paused, snapshot.ActiveSubMachine!.State);
        Assert.Equal("w2", snapshot.ActiveSubMachine.CurrentNodeId);
        Assert.Equal("sub", snapshot.CurrentNodeId);
    }

    [Fact]
    public void ParentAbort_CascadesAbortWithReason()
    {
        var machine = BuildParent(ParentMachine([new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]), ChildMachine());

        machine.Start();
        machine.Tick();

        Assert.True(machine.Abort("E-Stop"));
        var snapshot = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Aborted, snapshot.State);
        Assert.Equal(MachineRunState.Aborted, snapshot.ActiveSubMachine!.State);
        Assert.Equal("E-Stop", snapshot.ActiveSubMachine.AbortReason);
    }

    [Fact]
    public void ParentReset_CascadesChildToIdle()
    {
        var machine = BuildParent(ParentMachine([new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]), ChildMachine());

        machine.Start();
        machine.Tick();
        Assert.True(machine.Reset());

        var snapshot = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Idle, snapshot.State);
        Assert.Null(snapshot.ActiveSubMachine);
    }

    [Fact]
    public void ReEnter_SubMachine_ResetsChildBeforeStart()
    {
        StateMachineInstance? sharedChild = null;
        var parent = ParentMachine([new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]);
        var machine = new StateMachineInstance(
            parent,
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["run"] = _ => StepOutcome.Next } },
            subMachineFactory: node => node.SubMachineRef == "Child"
                ? sharedChild ??= new StateMachineInstance(TwoStepChild(), TwoStepHandlers)
                : null);

        machine.Start();
        machine.Tick();               // run → sub
        machine.Tick();               // 子 w1 Next
        machine.Tick();               // 子 w2 Next → 子 stop(Pass) → 父 done
        Assert.Equal(MachineRunState.Completed, machine.State);

        Assert.True(machine.Reset());
        Assert.True(machine.Start());
        Assert.Equal("run", machine.CurrentNodeId);

        machine.Tick();               // run → sub（共用子機實例被 Reset 後重新 Start）
        var snapshot = machine.CaptureSnapshot();
        Assert.NotNull(snapshot.ActiveSubMachine);
        Assert.Equal(MachineRunState.Running, snapshot.ActiveSubMachine.State);
        Assert.Equal("w1", snapshot.ActiveSubMachine.CurrentNodeId);
    }

    [Fact]
    public void ThreeLevelNesting_CascadesPerTickAndPause()
    {
        var machineC = new StateMachineDefinition
        {
            Name = "C",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "work", Kind = NodeKind.Step },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop, StopOutcome = "Pass" },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "work" },
                new TransitionDefinition { Source = "work", Target = "stop" },
            ],
        };
        var machineB = new StateMachineDefinition
        {
            Name = "B",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "subC", Kind = NodeKind.SubMachine, SubMachineRef = "C" },
                new NodeDefinition { Id = "done", Kind = NodeKind.Stop, StopOutcome = "Pass" },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "subC" },
                new TransitionDefinition { Source = "subC", Port = "Pass", Target = "done" },
            ],
        };
        var machineA = new StateMachineDefinition
        {
            Name = "A",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "subB", Kind = NodeKind.SubMachine, SubMachineRef = "B" },
                new NodeDefinition { Id = "done", Kind = NodeKind.Stop, StopOutcome = "AllPass" },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "subB" },
                new TransitionDefinition { Source = "subB", Port = "Pass", Target = "done" },
            ],
        };

        var machine = new StateMachineInstance(
            machineA,
            subMachineFactory: node => node.SubMachineRef switch
            {
                "B" => new StateMachineInstance(machineB, subMachineFactory: c => c.SubMachineRef == "C" ? new StateMachineInstance(machineC, WorkThenNext) : null),
                _ => null,
            });

        Assert.True(machine.Start());
        Assert.Equal(MachineRunState.Running, machine.State);
        var started = machine.CaptureSnapshot();
        Assert.Equal("work", started.ActiveSubMachine!.ActiveSubMachine!.CurrentNodeId);

        machine.Pause();
        var paused = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Paused, paused.ActiveSubMachine!.State);
        Assert.Equal(MachineRunState.Paused, paused.ActiveSubMachine.ActiveSubMachine!.State);

        machine.Resume();
        machine.Tick();  // C work Next → C stop(Pass) → B 沿 Pass → B done(Pass) → A 沿 Pass → A done
        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("AllPass", machine.FinalOutcome);
    }

    [Fact]
    public void PausedParent_StepOnceIntoSubMachine_KeepsChildPaused_ThenAdvances()
    {
        var machine = BuildParent(
            ParentMachine([new TransitionDefinition { Source = "sub", Port = "Next", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]),
            TwoStepChild(),
            TwoStepHandlers);

        machine.Start();
        Assert.True(machine.Pause());

        // 父 Paused 下 StepOnce：run Next → 進入 SubMachine，子機應同步 Paused（而非 Running）
        Assert.True(machine.StepOnce());
        var entered = machine.CaptureSnapshot();
        Assert.Equal("sub", entered.CurrentNodeId);
        Assert.Equal(MachineRunState.Paused, entered.State);
        Assert.Equal(MachineRunState.Paused, entered.ActiveSubMachine!.State);
        Assert.Equal("w1", entered.ActiveSubMachine.CurrentNodeId);

        // 下一次 StepOnce 必須能正常推進子機台（若子機停在 Running 則會卡死）
        Assert.True(machine.StepOnce());
        var advanced = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Paused, advanced.State);
        Assert.Equal("w2", advanced.ActiveSubMachine!.CurrentNodeId);
        Assert.Equal(MachineRunState.Paused, advanced.ActiveSubMachine.State);
    }

    [Fact]
    public void SubMachineFactory_Throws_BecomesFaultedUnhandledException()
    {
        var parent = ParentMachine([new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]);
        var machine = new StateMachineInstance(
            parent,
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["run"] = _ => StepOutcome.Next } },
            subMachineFactory: _ => throw new InvalidOperationException("factory boom"));
        machine.Start();

        Assert.True(machine.Tick());
        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("UNHANDLED_EXCEPTION", machine.FaultCode);
        Assert.Equal("factory boom", machine.FaultMessage);
    }

    [Fact]
    public void Constructor_CircularSubMachineHierarchy_Throws()
    {
        var machineA = new StateMachineDefinition
        {
            Name = "A",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "sub", Kind = NodeKind.SubMachine, SubMachineRef = "B" },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "sub" },
                new TransitionDefinition { Source = "sub", Port = "Pass", Target = "stop" },
            ],
        };
        var machineB = new StateMachineDefinition
        {
            Name = "B",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "sub", Kind = NodeKind.SubMachine, SubMachineRef = "A" },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "sub" },
                new TransitionDefinition { Source = "sub", Port = "Pass", Target = "stop" },
            ],
        };
        var registry = new DictResolver(new Dictionary<string, StateMachineDefinition> { ["A"] = machineA, ["B"] = machineB });

        Assert.Throws<ArgumentException>(() => new StateMachineInstance(machineA, subMachineResolver: registry));
    }

    [Fact]
    public void SubMachineNode_WithoutFactory_FaultsMissingSubMachine()
    {
        var parent = ParentMachine([new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }], [new NodeDefinition { Id = "done", Kind = NodeKind.Stop }]);
        var machine = new StateMachineInstance(parent, new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["run"] = _ => StepOutcome.Next } });

        machine.Start();
        machine.Tick();  // run → sub（無 factory）

        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("MISSING_SUBMACHINE", machine.FaultCode);
    }

    [Fact]
    public void SubMachine_TimeoutMs_RoutesToTimeoutPort_AndAbortsChild()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var parent = new StateMachineDefinition
        {
            Name = "Parent",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "run", Kind = NodeKind.Step },
                new NodeDefinition { Id = "sub", Kind = NodeKind.SubMachine, SubMachineRef = "Child", TimeoutMs = 1000 },
                new NodeDefinition { Id = "ok", Kind = NodeKind.Stop, StopOutcome = "Passed" },
                new NodeDefinition { Id = "timedOut", Kind = NodeKind.Stop, StopOutcome = "TimedOut" },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "run" },
                new TransitionDefinition { Source = "run", Target = "sub" },
                new TransitionDefinition { Source = "sub", Port = "Pass", Target = "ok" },
                new TransitionDefinition { Source = "sub", Port = "Timeout", Target = "timedOut" },
            ],
        };

        StateMachineInstance? capturedChild = null;
        var machine = new StateMachineInstance(
            parent,
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["run"] = _ => StepOutcome.Next } },
            time,
            subMachineFactory: _ => capturedChild = new StateMachineInstance(
                ChildMachine(),
                new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => StepOutcome.Stay } },
                time));

        machine.Start();
        machine.Tick(); // run -> sub
        Assert.NotNull(capturedChild);

        time.Advance(TimeSpan.FromMilliseconds(1001));
        machine.Tick();

        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("TimedOut", machine.FinalOutcome);
        Assert.Equal(MachineRunState.Aborted, capturedChild!.State);
        Assert.Equal("SubMachineTimeout:sub", capturedChild.AbortReason);
    }

    [Fact]
    public void SubMachine_TimeoutMs_WithoutTimeoutPort_FaultsSubMachineTimeout()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var parent = new StateMachineDefinition
        {
            Name = "Parent",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "run", Kind = NodeKind.Step },
                new NodeDefinition { Id = "sub", Kind = NodeKind.SubMachine, SubMachineRef = "Child", TimeoutMs = 500 },
                new NodeDefinition { Id = "ok", Kind = NodeKind.Stop, StopOutcome = "Passed" },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "run" },
                new TransitionDefinition { Source = "run", Target = "sub" },
                new TransitionDefinition { Source = "sub", Port = "Pass", Target = "ok" },
            ],
        };

        StateMachineInstance? capturedChild = null;
        var machine = new StateMachineInstance(
            parent,
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["run"] = _ => StepOutcome.Next } },
            time,
            subMachineFactory: _ => capturedChild = new StateMachineInstance(
                ChildMachine(),
                new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => StepOutcome.Stay } },
                time));

        machine.Start();
        machine.Tick();
        time.Advance(TimeSpan.FromMilliseconds(501));
        machine.Tick();

        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("SUBMACHINE_TIMEOUT", machine.FaultCode);
        Assert.Equal(MachineRunState.Aborted, capturedChild!.State);
    }

    [Fact]
    public void SubMachine_SyncCompletionOnStart_AdvancesParentImmediately()
    {
        var instantChildDef = new StateMachineDefinition
        {
            Name = "Instant",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop, StopOutcome = "Pass" },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "stop" },
            ],
        };

        var parent = ParentMachine(
            [new TransitionDefinition { Source = "sub", Port = "Pass", Target = "done" }],
            [new NodeDefinition { Id = "done", Kind = NodeKind.Stop, StopOutcome = "InstantOk" }]);

        var machine = BuildParent(parent, instantChildDef);
        machine.Start();
        machine.Tick(); // run -> sub -> child Start() immediately completes -> done

        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("InstantOk", machine.FinalOutcome);
    }

    private sealed class DictResolver(Dictionary<string, StateMachineDefinition> map) : ISubMachineResolver
    {
        public StateMachineDefinition? Resolve(string name) =>
            map.TryGetValue(name, out var def) ? def : null;
    }
}