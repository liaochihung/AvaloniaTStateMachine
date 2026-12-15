using Xunit;

namespace StateMachine.Core.Tests;

public class ScanCoordinatorTests
{
    private static StateMachineDefinition SimpleMachine(string name = "M") => new()
    {
        Name = name,
        Nodes =
        [
            new NodeDefinition { Id = "start", Kind = NodeKind.Start },
            new NodeDefinition { Id = "work", Kind = NodeKind.Step },
            new NodeDefinition { Id = "stop", Kind = NodeKind.Stop, StopOutcome = "Done" },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "start", Target = "work" },
            new TransitionDefinition { Source = "work", Target = "stop" },
        ],
    };

    private static StateMachineInstance Machine(string name) =>
        new(
            SimpleMachine(name),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => StepOutcome.Stay } });

    [Fact]
    public void ExecuteSingleCycle_TicksAllRunningStationsInOneCycle()
    {
        var a = Machine("PickHead");
        var b = Machine("TapeIndexer");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(a);
        coordinator.AddStation(b);

        var beforeTick = false;
        var afterTick = false;
        coordinator.OnBeforeScan = () => beforeTick = true;
        coordinator.OnAfterScan = () => afterTick = true;

        coordinator.StartAll();
        coordinator.ExecuteSingleCycle();

        Assert.True(beforeTick);
        Assert.True(afterTick);
        Assert.Equal(1, coordinator.TickCount);
        var snapshot = coordinator.CurrentSnapshot!;
        Assert.Equal(2, snapshot.Stations.Count);
        Assert.Equal(["PickHead", "TapeIndexer"], snapshot.Stations.Select(s => s.MachineName));
        Assert.Equal(InterruptSignal.None, snapshot.ActiveInterrupt);
        // Start 時已記錄 start→work 一筆轉換；本週期 Stay 不產生新轉換
        var record = Assert.Single(a.CaptureSnapshot().History);
        Assert.Equal(("start", "work"), (record.FromNodeId, record.ToNodeId));
    }

    [Fact]
    public void Cycle_OnlyTicksRunningStations()
    {
        var ticked = false;
        var running = new StateMachineInstance(
            SimpleMachine("Running"),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => { ticked = true; return StepOutcome.Stay; } } });
        var idle = Machine("Idle");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(running);
        coordinator.AddStation(idle);

        running.Start();
        coordinator.ExecuteSingleCycle();

        Assert.True(ticked);
        Assert.Equal(MachineRunState.Running, running.State);
        Assert.Equal(MachineRunState.Idle, idle.State);
    }

    [Fact]
    public void CompletedStation_StopsBeingTickedInLaterCycles()
    {
        var scripted = new Queue<StepOutcome>([StepOutcome.Next, StepOutcome.Stay]);
        var machine = new StateMachineInstance(
            SimpleMachine(),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => scripted.Dequeue() } });
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        coordinator.StartAll();

        coordinator.ExecuteSingleCycle(); // work Next → stop（Completed）
        Assert.Equal(MachineRunState.Completed, machine.State);

        coordinator.ExecuteSingleCycle(); // 不再被 Tick，狀態不變
        Assert.Equal(MachineRunState.Completed, machine.State);
        Assert.Equal(2, coordinator.TickCount);
    }

    [Fact]
    public void PauseAllResumeAllStepAllOnce_ResetAll_CoordinateAllStations()
    {
        var a = Machine("A");
        var b = Machine("B");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(a);
        coordinator.AddStation(b);

        Assert.Equal(2, coordinator.StartAll());
        Assert.Equal(2, coordinator.PauseAll());
        Assert.Equal(MachineRunState.Paused, a.State);
        Assert.Equal(MachineRunState.Paused, b.State);

        Assert.Equal(2, coordinator.StepAllOnce());
        Assert.Equal(MachineRunState.Paused, a.State);

        Assert.Equal(2, coordinator.ResumeAll());
        Assert.Equal(MachineRunState.Running, a.State);

        Assert.Equal(2, coordinator.ResetAll());
        Assert.Equal(MachineRunState.Idle, a.State);
        Assert.Equal(MachineRunState.Idle, b.State);
    }

    [Fact]
    public void StartAllPaused_TransitionsIdleStationsToPausedAtInitialStep_WithoutTicking()
    {
        var tickCount = 0;
        var a = new StateMachineInstance(
            SimpleMachine("A"),
            new MachineStepHandlers
            {
                Steps = new Dictionary<string, StepHandler>
                {
                    ["work"] = _ => { tickCount++; return StepOutcome.Next; }
                }
            });
        var b = Machine("B");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(a);
        coordinator.AddStation(b);

        Assert.Equal(2, coordinator.StartAllPaused());
        Assert.Equal(MachineRunState.Paused, a.State);
        Assert.Equal(MachineRunState.Paused, b.State);
        Assert.Equal("work", a.CurrentNodeId);
        Assert.Equal(0, tickCount);
        Assert.NotNull(coordinator.CurrentSnapshot);

        Assert.Equal(2, coordinator.StepAllOnce());
        Assert.Equal(1, tickCount);
        Assert.Equal(MachineRunState.Completed, a.State);
        Assert.Equal(MachineRunState.Paused, b.State);
    }

    [Fact]
    public void TriggerInterrupt_FromOtherThread_NextCycleAbortsAllStations_SkipsTicks()
    {
        var ticked = false;
        var machine = new StateMachineInstance(
            SimpleMachine(),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => { ticked = true; return StepOutcome.Stay; } } });
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        InterruptSignal? abortSignal = null;
        coordinator.OnSafetyAbort = s => abortSignal = s;
        coordinator.StartAll();

        var triggerThread = new Thread(() => coordinator.TriggerInterrupt(InterruptSignal.EStop));
        triggerThread.Start();
        Assert.True(triggerThread.Join(TimeSpan.FromSeconds(5)));

        coordinator.ExecuteSingleCycle();

        Assert.False(ticked); // 中斷週期跳過所有站別 Tick
        Assert.Equal(MachineRunState.Aborted, machine.State);
        Assert.Equal("SafetyAbort:EStop", machine.AbortReason);
        Assert.Equal(InterruptSignal.EStop, abortSignal);
        Assert.Equal(InterruptSignal.EStop, coordinator.CurrentSnapshot!.ActiveInterrupt);
    }

    [Fact]
    public void RepeatedInterrupt_KeepsAbortedStateAndFirstReason()
    {
        var machine = Machine("M");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        var abortCount = 0;
        coordinator.OnSafetyAbort = _ => abortCount++;
        coordinator.StartAll();

        coordinator.TriggerInterrupt(InterruptSignal.EStop);
        coordinator.ExecuteSingleCycle();
        coordinator.TriggerInterrupt(InterruptSignal.SafetyGuard);
        coordinator.ExecuteSingleCycle();

        Assert.Equal(MachineRunState.Aborted, machine.State);
        Assert.Equal("SafetyAbort:EStop", machine.AbortReason);
        Assert.Equal(InterruptSignal.EStop, coordinator.ActiveInterrupt);
        Assert.Equal(1, abortCount);
    }

    [Fact]
    public void PreTickSafetyGuard_FiresBeforeAnyStationTick_AndAbortsAll()
    {
        var ticked = false;
        var a = new StateMachineInstance(
            SimpleMachine("A"),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => { ticked = true; return StepOutcome.Stay; } } });
        var b = Machine("B");
        var coordinator = new ScanCoordinator
        {
            PreTickSafetyGuard = () => InterruptSignal.SafetyGuard,
        };
        coordinator.AddStation(a);
        coordinator.AddStation(b);
        coordinator.StartAll();

        coordinator.ExecuteSingleCycle();

        Assert.False(ticked);
        Assert.Equal(MachineRunState.Aborted, a.State);
        Assert.Equal(MachineRunState.Aborted, b.State);
        Assert.Equal("SafetyAbort:SafetyGuard", a.AbortReason);
    }

    [Fact]
    public void AddOrRemoveStation_WhileLoopRunning_IsRejected()
    {
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(Machine("M"));

        coordinator.StartLoop(10);
        try
        {
            Assert.Throws<InvalidOperationException>(() => coordinator.AddStation(Machine("Late")));
            Assert.Throws<InvalidOperationException>(() => coordinator.RemoveStation(coordinator.Stations[0]));
        }
        finally
        {
            coordinator.StopLoop();
        }

        Assert.True(coordinator.AddStation(Machine("After")));
    }

    [Fact]
    public void AddStation_WhileStationRunning_IsRejected()
    {
        var running = Machine("Running");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(running);
        coordinator.StartAll();

        Assert.Throws<InvalidOperationException>(() => coordinator.AddStation(Machine("Late")));
        Assert.Throws<InvalidOperationException>(() => coordinator.RemoveStation(running));
    }

    [Fact]
    public void StartLoop_PublishesSnapshotsWithScanStats_ThenStopsCleanly()
    {
        var machine = Machine("M");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        coordinator.StartAll();

        coordinator.StartLoop(5);
        try
        {
            Assert.True(SpinWait(() => coordinator.TickCount >= 3, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            coordinator.StopLoop();
        }

        var ticksAtStop = coordinator.TickCount;
        Assert.True(ticksAtStop >= 3);
        var snapshot = coordinator.CurrentSnapshot!;
        Assert.Equal(ticksAtStop, snapshot.TickCount);
        Assert.True(snapshot.MaxScanTimeMs >= 0);
        Assert.True(snapshot.AvgScanTimeMs >= 0);

        Thread.Sleep(30);
        Assert.Equal(ticksAtStop, coordinator.TickCount); // StopLoop 後不再推進
        Assert.Single(coordinator.Stations);
    }

    [Fact]
    public void EStopAbort_ThenResetAllAndStartAll_ResumesNormalTicking()
    {
        var ticked = false;
        var machine = new StateMachineInstance(
            SimpleMachine(),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => { ticked = true; return StepOutcome.Stay; } } });
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        coordinator.StartAll();

        coordinator.TriggerInterrupt(InterruptSignal.EStop);
        coordinator.ExecuteSingleCycle();
        Assert.Equal(MachineRunState.Aborted, machine.State);

        // 中斷排除後：ResetAll 必須一併清除中斷 lock 存，否則後續週期永遠跳過 Tick
        coordinator.ResetAll();
        Assert.Equal(MachineRunState.Idle, machine.State);
        Assert.Equal(InterruptSignal.None, coordinator.ActiveInterrupt);
        Assert.Equal(InterruptSignal.None, coordinator.CurrentSnapshot!.ActiveInterrupt);

        coordinator.StartAll();
        ticked = false;
        coordinator.ExecuteSingleCycle();

        Assert.True(ticked); // 恢復正常 Tick
        Assert.Equal(MachineRunState.Running, machine.State);
    }

    [Fact]
    public void ControlCommands_PublishSnapshotImmediately()
    {
        var machine = Machine("M");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);

        coordinator.StartAll();
        Assert.Equal(MachineRunState.Running, coordinator.CurrentSnapshot!.Stations[0].State);

        coordinator.PauseAll();
        Assert.Equal(MachineRunState.Paused, coordinator.CurrentSnapshot!.Stations[0].State);

        coordinator.StepAllOnce();
        Assert.Equal(MachineRunState.Paused, coordinator.CurrentSnapshot!.Stations[0].State);

        coordinator.ResetAll();
        Assert.Equal(MachineRunState.Idle, coordinator.CurrentSnapshot!.Stations[0].State);
    }

    [Fact]
    public void TriggerInterrupt_None_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScanCoordinator().TriggerInterrupt(InterruptSignal.None));
    }

    [Fact]
    public void ResetAll_InvokesOnResetAfterStationsResetAndBeforeClearingInterrupt()
    {
        var machine = Machine("M");
        var handshake = new StationHandshake<string, string>();
        Assert.True(handshake.TryRequest("Bake", out var reqId));
        Assert.True(handshake.TryAccept(out _, out _));

        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        coordinator.StartAll();
        coordinator.TriggerInterrupt(InterruptSignal.EStop);
        coordinator.ExecuteSingleCycle();
        Assert.Equal(MachineRunState.Aborted, machine.State);

        var onResetCalled = false;
        MachineRunState? stationStateDuringOnReset = null;
        InterruptSignal? interruptDuringOnReset = null;
        coordinator.OnReset = () =>
        {
            onResetCalled = true;
            stationStateDuringOnReset = machine.State;
            interruptDuringOnReset = coordinator.ActiveInterrupt;
            handshake.Reset();
        };

        coordinator.ResetAll();

        Assert.True(onResetCalled);
        Assert.Equal(MachineRunState.Idle, stationStateDuringOnReset);
        Assert.Equal(InterruptSignal.EStop, interruptDuringOnReset);
        Assert.Equal(InterruptSignal.None, coordinator.ActiveInterrupt);
        Assert.Equal(HandshakeState.Idle, handshake.State);
        Assert.False(handshake.Complete(reqId, "Late"));
    }

    [Fact]
    public void StartLoop_OverrunCycle_IncrementsOverrunCount_AndTracksEma()
    {
        var machine = Machine("M");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(machine);
        var slowCycles = 3;
        coordinator.OnBeforeScan = () =>
        {
            if (Interlocked.Decrement(ref slowCycles) >= 0)
                Thread.Sleep(12);
        };
        coordinator.StartAll();

        coordinator.StartLoop(4);
        try
        {
            Assert.True(SpinWait(() => coordinator.TickCount >= 10, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            coordinator.StopLoop();
        }

        Assert.True(coordinator.OverrunCount >= 3);
        var snapshot = coordinator.CurrentSnapshot!;
        Assert.Equal(coordinator.OverrunCount, snapshot.OverrunCount);
        Assert.True(snapshot.AvgScanTimeMs >= 0);
        Assert.True(snapshot.AvgScanTimeMs < snapshot.MaxScanTimeMs);
    }

    [Fact]
    public void LatchedInterrupt_BlocksStartAll_StartAllPaused_ResumeAll_AndStepAllOnce()
    {
        var idleStation = Machine("IdleStation");
        var pausedStation = Machine("PausedStation");
        var coordinator = new ScanCoordinator();
        coordinator.AddStation(idleStation);
        coordinator.AddStation(pausedStation);

        Assert.Equal(2, coordinator.StartAllPaused());
        Assert.True(idleStation.Reset());
        Assert.Equal(MachineRunState.Idle, idleStation.State);
        Assert.Equal(MachineRunState.Paused, pausedStation.State);

        coordinator.TriggerInterrupt(InterruptSignal.EStop);

        Assert.Equal(0, coordinator.StartAll());
        Assert.Equal(0, coordinator.StartAllPaused());
        Assert.Equal(0, coordinator.ResumeAll());
        Assert.Equal(0, coordinator.StepAllOnce());

        Assert.Equal(MachineRunState.Idle, idleStation.State);
        Assert.Equal(MachineRunState.Aborted, pausedStation.State);
    }

    [Fact]
    public void PreTickSafetyGuard_ThrowingException_FailSafesToSafetyGuardAbort()
    {
        var ticked = false;
        var machine = new StateMachineInstance(
            SimpleMachine(),
            new MachineStepHandlers { Steps = new Dictionary<string, StepHandler> { ["work"] = _ => { ticked = true; return StepOutcome.Stay; } } });

        var coordinator = new ScanCoordinator
        {
            PreTickSafetyGuard = () => throw new InvalidOperationException("sensor fault"),
        };
        coordinator.AddStation(machine);
        coordinator.StartAll();

        coordinator.ExecuteSingleCycle();

        Assert.False(ticked);
        Assert.Equal(InterruptSignal.SafetyGuard, coordinator.ActiveInterrupt);
        Assert.Equal(MachineRunState.Aborted, machine.State);
    }

    [Fact]
    public void ThrowingCallbacks_DoNotCrashExecuteSingleCycle_OrBackgroundLoop()
    {
        var machine = Machine("M");
        var coordinator = new ScanCoordinator
        {
            OnBeforeScan = () => throw new InvalidOperationException("before failed"),
            OnAfterScan = () => throw new InvalidOperationException("after failed"),
            OnSafetyAbort = _ => throw new InvalidOperationException("abort hook failed"),
        };
        coordinator.AddStation(machine);
        coordinator.StartAll();

        coordinator.ExecuteSingleCycle();
        Assert.Equal(1, coordinator.TickCount);

        coordinator.StartLoop(4);
        try
        {
            Assert.True(SpinWait(() => coordinator.TickCount >= 5, TimeSpan.FromSeconds(5)));
            coordinator.TriggerInterrupt(InterruptSignal.EStop);
            Assert.True(SpinWait(() => machine.State == MachineRunState.Aborted, TimeSpan.FromSeconds(5)));
            var ticksAfterAbort = coordinator.TickCount;
            Assert.True(SpinWait(() => coordinator.TickCount > ticksAfterAbort, TimeSpan.FromSeconds(5)));
        }
        finally
        {
            coordinator.StopLoop();
        }
    }

    private static bool SpinWait(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return true;
            Thread.SpinWait(64);
        }

        return condition();
    }
}