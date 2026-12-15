using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace StateMachine.Core.Tests;

public class EngineTests
{
    private static StateMachineDefinition FlowMachine(int? stepATimeoutMs = null) => new()
    {
        Name = "Flow",
        Nodes =
        [
            new NodeDefinition { Id = "start", Kind = NodeKind.Start },
            new NodeDefinition { Id = "stepA", Kind = NodeKind.Step, TimeoutMs = stepATimeoutMs },
            new NodeDefinition { Id = "judge", Kind = NodeKind.Decision },
            new NodeDefinition { Id = "stepB", Kind = NodeKind.Step },
            new NodeDefinition { Id = "stop", Kind = NodeKind.Stop, StopOutcome = "Done" },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "start", Target = "stepA" },
            new TransitionDefinition { Source = "stepA", Target = "judge" },
            new TransitionDefinition { Source = "judge", Port = "True", Target = "stepB" },
            new TransitionDefinition { Source = "judge", Port = "False", Target = "stop" },
            new TransitionDefinition { Source = "stepB", Target = "stop" },
        ],
    };

    private static MachineStepHandlers Steps(params (string Id, StepOutcome Outcome)[] script) =>
        new()
        {
            Steps = script.ToDictionary(s => s.Id, s => new StepHandler(_ => s.Outcome)),
        };

    private static MachineStepHandlers Decision(string port) =>
        new()
        {
            Steps = new Dictionary<string, StepHandler> { ["stepA"] = _ => StepOutcome.Next },
            Decisions = new Dictionary<string, DecisionEvaluator> { ["judge"] = _ => port },
        };

    [Fact]
    public void Constructor_RejectsInvalidGraph()
    {
        var invalid = FlowMachine() with { Transitions = [] };

        Assert.Throws<ArgumentException>(() => new StateMachineInstance(invalid));
    }

    [Fact]
    public void Start_FromIdle_TransitionsToRunningAndImmediatelyMovesPastStart()
    {
        var machine = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Stay)));

        Assert.True(machine.Start());

        Assert.Equal(MachineRunState.Running, machine.State);
        Assert.Equal("stepA", machine.CurrentNodeId);
        var snapshot = machine.CaptureSnapshot();
        Assert.Equal(("start", "stepA"), (snapshot.History[0].FromNodeId, snapshot.History[0].ToNodeId));
    }

    [Fact]
    public void Idle_RejectsPauseResumeStepOnceTick()
    {
        var machine = new StateMachineInstance(FlowMachine());

        Assert.False(machine.Pause());
        Assert.False(machine.Resume());
        Assert.False(machine.StepOnce());
        Assert.False(machine.Tick());
        Assert.Equal(MachineRunState.Idle, machine.State);
        Assert.Null(machine.CurrentNodeId);
    }

    [Fact]
    public void IdempotentCommands_DoNotChangeState()
    {
        var machine = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Stay)));
        machine.Start();

        Assert.False(machine.Start());
        Assert.Equal("stepA", machine.CurrentNodeId);

        machine.Pause();
        Assert.False(machine.Pause());
        Assert.Equal(MachineRunState.Paused, machine.State);

        machine.Resume();
        Assert.False(machine.Resume());
        Assert.Equal(MachineRunState.Running, machine.State);

        Assert.True(machine.Reset());
        Assert.Equal(MachineRunState.Idle, machine.State);
        Assert.False(machine.Reset());
    }

    [Fact]
    public void StepStay_RemainsOnNode_StepNext_MovesViaDefaultPort()
    {
        var staying = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Stay)));
        staying.Start();

        Assert.True(staying.Tick());
        Assert.Equal("stepA", staying.CurrentNodeId);

        var advancing = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Next)));
        advancing.Start();

        Assert.True(advancing.Tick());
        Assert.Equal("judge", advancing.CurrentNodeId);
    }

    [Fact]
    public void StepTo_MovesViaNamedPort_Decision_MovesViaEvaluatedPort()
    {
        var def = FlowMachine() with
        {
            Transitions =
            [
                .. FlowMachine().Transitions,
                new TransitionDefinition { Source = "stepA", Port = "Fast", Target = "stop" },
            ],
        };
        var machine = new StateMachineInstance(def, Steps(("stepA", StepOutcome.To("Fast"))));
        machine.Start();

        Assert.True(machine.Tick());
        Assert.Equal("stop", machine.CurrentNodeId);
        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("Done", machine.FinalOutcome);
    }

    [Fact]
    public void Decision_PortRoutesCorrectly()
    {
        var machine = new StateMachineInstance(FlowMachine(), Decision("True"));
        machine.Start();
        machine.Tick(); // stepA Next → judge

        Assert.True(machine.Tick());
        Assert.Equal("stepB", machine.CurrentNodeId);
    }

    [Fact]
    public void StepOutcomeFault_WithFaultPort_TakesExit_WithoutFaultPort_Faults()
    {
        var withFaultPort = FlowMachine() with
        {
            Nodes = [.. FlowMachine().Nodes, new NodeDefinition { Id = "recover", Kind = NodeKind.Step }],
            Transitions =
            [
                .. FlowMachine().Transitions,
                new TransitionDefinition { Source = "stepA", Port = "Fault", Target = "recover" },
                new TransitionDefinition { Source = "recover", Target = "stop" },
            ],
        };
        var ok = new StateMachineInstance(withFaultPort, Steps(("stepA", StepOutcome.Fault("VAC", "vacuum fail"))));
        ok.Start();
        ok.Tick();
        Assert.Equal("recover", ok.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, ok.State);

        var noFaultPort = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Fault("VAC", "vacuum fail"))));
        noFaultPort.Start();
        noFaultPort.Tick();
        Assert.Equal(MachineRunState.Faulted, noFaultPort.State);
        Assert.Equal("VAC", noFaultPort.FaultCode);
        Assert.Equal("vacuum fail", noFaultPort.FaultMessage);
        Assert.Equal("stepA", noFaultPort.CurrentNodeId);
    }

    [Fact]
    public void PauseFreezesStepElapsed_NoSpuriousTimeoutAfterResume()
    {
        var time = new FakeTimeProvider();
        var machine = new StateMachineInstance(FlowMachine(stepATimeoutMs: 1000), Steps(("stepA", StepOutcome.Stay)), time);
        machine.Start();

        time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.True(machine.Pause());

        time.Advance(TimeSpan.FromSeconds(5));
        var frozen = machine.CaptureSnapshot().StepElapsed;
        Assert.Equal(TimeSpan.FromMilliseconds(500), frozen);

        Assert.True(machine.Resume());
        Assert.True(machine.Tick());
        Assert.Equal(MachineRunState.Running, machine.State);
        Assert.Equal("stepA", machine.CurrentNodeId);
        Assert.Null(machine.FaultCode);
    }

    [Fact]
    public void StepEnterHook_Throws_BecomesFaultedUnhandledException()
    {
        var machine = new StateMachineInstance(FlowMachine(), new MachineStepHandlers
        {
            StepEnters = new Dictionary<string, Action<StepContext>> { ["stepA"] = _ => throw new InvalidOperationException("enter boom") },
        });

        Assert.True(machine.Start());
        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("UNHANDLED_EXCEPTION", machine.FaultCode);
        Assert.Equal("enter boom", machine.FaultMessage);
        Assert.Equal("stepA", machine.CurrentNodeId);
    }

    [Fact]
    public void StepExitHook_ThrowsOnTransition_BecomesFaultedUnhandledException()
    {
        var machine = new StateMachineInstance(FlowMachine(), new MachineStepHandlers
        {
            Steps = new Dictionary<string, StepHandler> { ["stepA"] = _ => StepOutcome.Next },
            StepExits = new Dictionary<string, Action<StepContext>> { ["stepA"] = _ => throw new InvalidOperationException("exit boom") },
        });
        machine.Start();

        Assert.True(machine.Tick());
        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("UNHANDLED_EXCEPTION", machine.FaultCode);
        Assert.Equal("exit boom", machine.FaultMessage);
        Assert.Equal("stepA", machine.CurrentNodeId);
    }

    [Fact]
    public void StepTimeout_WithTimeoutPort_TakesExit_WithoutPort_Faults()
    {
        var time = new FakeTimeProvider();
        var def = FlowMachine(stepATimeoutMs: 1000) with
        {
            Nodes = [.. FlowMachine(1000).Nodes, new NodeDefinition { Id = "recover", Kind = NodeKind.Step }],
            Transitions =
            [
                .. FlowMachine(1000).Transitions,
                new TransitionDefinition { Source = "stepA", Port = "Timeout", Target = "recover" },
                new TransitionDefinition { Source = "recover", Target = "stop" },
            ],
        };
        var machine = new StateMachineInstance(def, Steps(("stepA", StepOutcome.Stay), ("recover", StepOutcome.Stay)), time);
        machine.Start();

        time.Advance(TimeSpan.FromMilliseconds(1500));
        Assert.True(machine.Tick());
        Assert.Equal("recover", machine.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, machine.State);

        var noTimeoutPort = new StateMachineInstance(FlowMachine(1000), Steps(("stepA", StepOutcome.Stay)), time);
        noTimeoutPort.Start();
        time.Advance(TimeSpan.FromMilliseconds(1001));
        Assert.True(noTimeoutPort.Tick());
        Assert.Equal(MachineRunState.Faulted, noTimeoutPort.State);
        Assert.Equal("STEP_TIMEOUT", noTimeoutPort.FaultCode);
    }

    [Fact]
    public void StepElapsed_UsesInjectedTimeProvider()
    {
        var time = new FakeTimeProvider();
        var machine = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Stay)), time);
        machine.Start();

        time.Advance(TimeSpan.FromSeconds(2));
        var elapsed = machine.CaptureSnapshot().StepElapsed;

        Assert.NotNull(elapsed);
        Assert.Equal(TimeSpan.FromSeconds(2), elapsed!.Value);
    }

    [Fact]
    public void UnhandledException_InStep_BecomesFaultedUnhandledException()
    {
        var machine = new StateMachineInstance(FlowMachine(), new MachineStepHandlers
        {
            Steps = new Dictionary<string, StepHandler> { ["stepA"] = _ => throw new InvalidOperationException("boom") },
        });
        machine.Start();

        Assert.True(machine.Tick());
        Assert.Equal(MachineRunState.Faulted, machine.State);
        Assert.Equal("UNHANDLED_EXCEPTION", machine.FaultCode);
        Assert.Equal("boom", machine.FaultMessage);
    }

    [Fact]
    public void LinkChain_JumpsThroughLinks_AndSelfLoop_FaultsLinkLoop()
    {
        var chain = new StateMachineDefinition
        {
            Name = "Chain",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "l1", Kind = NodeKind.Link, LinkTarget = "l2" },
                new NodeDefinition { Id = "l2", Kind = NodeKind.Link, LinkTarget = "work" },
                new NodeDefinition { Id = "work", Kind = NodeKind.Step },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "l1" },
                new TransitionDefinition { Source = "work", Target = "stop" },
            ],
        };
        var machine = new StateMachineInstance(chain, Steps(("work", StepOutcome.Stay)));
        machine.Start();

        Assert.Equal("work", machine.CurrentNodeId);

        var selfLoop = new StateMachineDefinition
        {
            Name = "SelfLoop",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "l", Kind = NodeKind.Link, LinkTarget = "l" },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions = [new TransitionDefinition { Source = "start", Target = "l" }],
        };
        var looping = new StateMachineInstance(selfLoop);
        Assert.True(looping.Start());
        Assert.Equal(MachineRunState.Faulted, looping.State);
        Assert.Equal("LINK_LOOP", looping.FaultCode);
    }

    [Fact]
    public void Stop_RecordsFinalOutcome_CustomOrDefault()
    {
        var custom = FlowMachine() with
        {
            Nodes = [.. FlowMachine().Nodes.Select(n => n.Id == "stop" ? n with { StopOutcome = "VacuumFail" } : n)],
        };
        var machine = new StateMachineInstance(custom, Decision("False"));
        machine.Start();
        machine.Tick(); // judge → False → stop
        machine.Tick();

        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal("VacuumFail", machine.FinalOutcome);

        var defaultOutcome = FlowMachine() with
        {
            Nodes = [.. FlowMachine().Nodes.Select(n => n.Id == "stop" ? n with { StopOutcome = null } : n)],
        };
        var m2 = new StateMachineInstance(defaultOutcome, Decision("False"));
        m2.Start();
        m2.Tick();
        m2.Tick();
        Assert.Equal("Done", m2.FinalOutcome);
    }

    [Fact]
    public void Paused_IgnoresTick_AcceptsStepOnceAndResume()
    {
        var script = new Queue<StepOutcome>([StepOutcome.Next, StepOutcome.Next]);
        var machine = new StateMachineInstance(FlowMachine(), new MachineStepHandlers
        {
            Steps = new Dictionary<string, StepHandler> { ["stepA"] = _ => script.Dequeue(), ["stepB"] = _ => script.Dequeue() },
            Decisions = new Dictionary<string, DecisionEvaluator> { ["judge"] = _ => "True" },
        });
        machine.Start();
        machine.Pause();

        Assert.False(machine.Tick());
        Assert.Equal("stepA", machine.CurrentNodeId);

        Assert.True(machine.StepOnce()); // stepA Next → judge
        Assert.Equal("judge", machine.CurrentNodeId);
        Assert.Equal(MachineRunState.Paused, machine.State);

        Assert.True(machine.StepOnce()); // judge True → stepB
        Assert.Equal("stepB", machine.CurrentNodeId);

        Assert.True(machine.Resume());
        Assert.True(machine.Tick()); // stepB Next → stop
        Assert.Equal(MachineRunState.Completed, machine.State);
    }

    [Fact]
    public void TerminalStates_RejectResumeTickStepOnce_RequireResetBeforeRestart()
    {
        foreach (var terminal in new[] { "completed", "faulted", "aborted" })
        {
            var machine = terminal switch
            {
                "completed" => CompletedMachine(),
                "faulted" => FaultedMachine(),
                _ => AbortedMachine(),
            };

            Assert.False(machine.Resume());
            Assert.False(machine.Tick());
            Assert.False(machine.StepOnce());
            Assert.False(machine.Start());

            Assert.True(machine.Reset());
            Assert.Equal(MachineRunState.Idle, machine.State);
            Assert.True(machine.Start());
        }
    }

    [Fact]
    public void Abort_KeepsFirstReason_IdempotentFromAborted()
    {
        var machine = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Stay)));
        machine.Start();

        Assert.True(machine.Abort("E-Stop"));
        Assert.False(machine.Abort("second"));
        Assert.Equal("E-Stop", machine.AbortReason);
        Assert.Equal(MachineRunState.Aborted, machine.State);
        Assert.False(machine.Abort("third"));
    }

    [Fact]
    public void HistoryRingBuffer_KeepsLatestEntriesOnly()
    {
        var machine = new StateMachineInstance(
            FlowMachine(),
            new MachineStepHandlers
            {
                Steps = new Dictionary<string, StepHandler>
                {
                    ["stepA"] = _ => StepOutcome.Next,
                    ["stepB"] = _ => StepOutcome.Next,
                },
                Decisions = new Dictionary<string, DecisionEvaluator> { ["judge"] = _ => "True" },
            },
            historyCapacity: 2);
        machine.Start(); // start → stepA
        machine.Tick(); // stepA Stay
        machine.Tick(); // judge True → stepB
        machine.Tick(); // stepB Next → stop

        var history = machine.CaptureSnapshot().History;

        Assert.Equal(2, history.Count);
        Assert.Equal("judge", history[0].FromNodeId);
        Assert.Equal("stop", history[1].ToNodeId);
    }

    [Fact]
    public void Reset_ClearsNodeAndPreservesHistory_UntilNextStart()
    {
        var machine = new StateMachineInstance(FlowMachine(), Decision("False"));
        machine.Start();
        machine.Tick();
        machine.Tick();
        var historyBeforeReset = machine.CaptureSnapshot().History;
        Assert.NotEmpty(historyBeforeReset);

        Assert.True(machine.Reset());

        var afterReset = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Idle, afterReset.State);
        Assert.Null(afterReset.CurrentNodeId);
        Assert.Equal(historyBeforeReset, afterReset.History);

        Assert.True(machine.Start());
        var afterRestart = machine.CaptureSnapshot();
        Assert.Equal(MachineRunState.Running, afterRestart.State);
        Assert.Single(afterRestart.History);
    }

    private static StateMachineInstance CompletedMachine()
    {
        var machine = new StateMachineInstance(FlowMachine(), Decision("False"));
        machine.Start();
        machine.Tick(); // stepA → judge
        machine.Tick(); // judge False → stop
        return machine;
    }

    private static StateMachineInstance FaultedMachine()
    {
        var machine = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Fault("X", "x"))));
        machine.Start();
        machine.Tick();
        return machine;
    }

    private static StateMachineInstance AbortedMachine()
    {
        var machine = new StateMachineInstance(FlowMachine(), Steps(("stepA", StepOutcome.Stay)));
        machine.Start();
        machine.Abort("E-Stop");
        return machine;
    }

    [Fact]
    public void Abort_StopsStepTimer_InvokesStepExitAndOnAbort_WithExceptionIsolation()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var exitCalled = false;
        string? abortReason = null;
        var machine = new StateMachineInstance(
            FlowMachine(),
            new MachineStepHandlers
            {
                Steps = new Dictionary<string, StepHandler> { ["stepA"] = _ => StepOutcome.Stay },
                StepExits = new Dictionary<string, Action<StepContext>>
                {
                    ["stepA"] = _ =>
                    {
                        exitCalled = true;
                        throw new InvalidOperationException("exit boom");
                    },
                },
                OnAbort = reason => abortReason = reason,
            },
            time);

        machine.Start();
        time.Advance(TimeSpan.FromMilliseconds(500));

        Assert.True(machine.Abort("E-Stop"));
        Assert.True(exitCalled);
        Assert.Equal("E-Stop", abortReason);

        time.Advance(TimeSpan.FromMilliseconds(2000));
        Assert.Equal(TimeSpan.FromMilliseconds(500), machine.CaptureSnapshot().StepElapsed);
    }

    [Fact]
    public void Reset_InvokesOnResetHook_OnlyWhenNotAlreadyIdle()
    {
        var resetCount = 0;
        var machine = new StateMachineInstance(
            FlowMachine(),
            new MachineStepHandlers
            {
                Steps = new Dictionary<string, StepHandler> { ["stepA"] = _ => StepOutcome.Stay },
                OnReset = () => resetCount++,
            });

        Assert.False(machine.Reset());
        Assert.Equal(0, resetCount);

        machine.Start();
        Assert.True(machine.Reset());
        Assert.Equal(1, resetCount);
    }

    [Theory]
    [InlineData(-1, 16)]
    [InlineData(0, 0)]
    [InlineData(0, -5)]
    public void Constructor_InvalidLimits_ThrowsArgumentOutOfRangeException(int linkHopLimit, int historyCapacity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StateMachineInstance(FlowMachine(), linkHopLimit: linkHopLimit, historyCapacity: historyCapacity));
    }
}