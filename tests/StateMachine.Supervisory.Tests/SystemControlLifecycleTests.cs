using StateMachine.Core;
using Xunit;

namespace StateMachine.Supervisory.Tests;

public sealed class SystemControlLifecycleTests
{
    private static StateMachineInstance CreateTwoStepStation(string name) =>
        new StateMachineBuilder(name)
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Next)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();

    [Fact]
    public async Task StartAsync_WithNoStations_IsRejectedWithNoStations()
    {
        using var coordinator = new ScanCoordinator();
        await using var host = new SupervisoryHost(coordinator);

        var result = await host.StartAsync();

        Assert.False(result.IsAccepted);
        Assert.Equal("NO_STATIONS", result.RejectionCode);
        Assert.Equal(SystemState.Standby, (await host.GetSnapshotAsync()).State);
    }

    [Fact]
    public async Task Lifecycle_AndModeSwitch_EnforcesIllegalTransitionsAndCompletesOnStepOnce()
    {
        using var coordinator = new ScanCoordinator();
        var stationA = CreateTwoStepStation("StationA");
        var stationB = CreateTwoStepStation("StationB");
        coordinator.AddStation(stationA);
        coordinator.AddStation(stationB);

        await using var host = new SupervisoryHost(coordinator);

        Assert.Equal(SystemState.Standby, host.CurrentSnapshot.State);
        Assert.Equal(SystemMode.Auto, host.CurrentSnapshot.Mode);

        Assert.Equal("INVALID_STATE", (await host.PauseAsync()).RejectionCode);
        Assert.Equal("INVALID_STATE", (await host.ResumeAsync()).RejectionCode);
        Assert.Equal("INVALID_STATE", (await host.StepOnceAsync()).RejectionCode);
        Assert.Equal("INVALID_STATE", (await host.StopAsync()).RejectionCode);
        Assert.Equal("INVALID_STATE", (await host.ResetAsync()).RejectionCode);

        Assert.True((await host.SetModeAsync(SystemMode.Manual)).IsAccepted);
        Assert.Equal(SystemMode.Manual, host.CurrentSnapshot.Mode);

        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.Equal(SystemState.Running, host.CurrentSnapshot.State);
        Assert.Equal(MachineRunState.Running, stationA.State);

        Assert.Equal("INVALID_STATE", (await host.SetModeAsync(SystemMode.Auto)).RejectionCode);
        Assert.Equal("INVALID_STATE", (await host.StepOnceAsync()).RejectionCode);

        Assert.True((await host.PauseAsync()).IsAccepted);
        Assert.Equal(SystemState.Paused, host.CurrentSnapshot.State);
        Assert.Equal(MachineRunState.Paused, stationA.State);

        Assert.True((await host.StepOnceAsync()).IsAccepted);
        var afterStep = await host.GetSnapshotAsync();
        Assert.Equal(SystemState.Completed, afterStep.State);
        Assert.Equal(MachineRunState.Completed, stationA.State);
        Assert.Equal(MachineRunState.Completed, stationB.State);

        Assert.True((await host.ResetAsync()).IsAccepted);
        Assert.Equal(SystemState.Standby, host.CurrentSnapshot.State);
        Assert.Equal(MachineRunState.Idle, stationA.State);
        Assert.Equal(MachineRunState.Idle, stationB.State);
    }

    [Fact]
    public async Task StepOnceAsync_IsRejectedInAutoMode_AndAllowedInMaintenanceMode()
    {
        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(CreateTwoStepStation("StationA"));
        await using var host = new SupervisoryHost(coordinator);

        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.True((await host.PauseAsync()).IsAccepted);

        var stepAuto = await host.StepOnceAsync();
        Assert.False(stepAuto.IsAccepted);
        Assert.Equal("INVALID_MODE", stepAuto.RejectionCode);

        Assert.True((await host.ResumeAsync()).IsAccepted);
        Assert.Equal(SystemState.Running, host.CurrentSnapshot.State);

        Assert.True((await host.StopAsync()).IsAccepted);
        Assert.Equal(SystemState.Standby, host.CurrentSnapshot.State);

        Assert.True((await host.SetModeAsync(SystemMode.Maintenance)).IsAccepted);
        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.True((await host.PauseAsync()).IsAccepted);
        Assert.True((await host.StepOnceAsync()).IsAccepted);
        Assert.Equal(SystemState.Completed, host.CurrentSnapshot.State);
    }

    [Fact]
    public async Task ConcurrentCommands_AreSerializedWithoutRaceOrInconsistency()
    {
        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(CreateTwoStepStation("StationA"));
        await using var host = new SupervisoryHost(coordinator);

        var startTasks = Enumerable.Range(0, 16).Select(_ => host.StartAsync()).ToArray();
        var results = await Task.WhenAll(startTasks);

        Assert.Equal(1, results.Count(r => r.IsAccepted));
        Assert.Equal(15, results.Count(r => !r.IsAccepted && r.RejectionCode == "INVALID_STATE"));
        Assert.Equal(SystemState.Running, (await host.GetSnapshotAsync()).State);
    }

    [Fact]
    public async Task CurrentSnapshot_ReflectsLiveCoordinatorTickCount_WithoutSupervisoryTransition()
    {
        using var coordinator = new ScanCoordinator();
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("hold", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "hold")
            .Transition("hold", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(coordinator);
        Assert.True((await host.StartAsync()).IsAccepted);

        for (var i = 0; i < 5; i++)
            coordinator.ExecuteSingleCycle();

        var live = host.CurrentSnapshot;
        Assert.NotNull(live.ControlSnapshot);
        Assert.Equal(5, live.ControlSnapshot!.TickCount);
    }

    [Fact]
    public async Task HostCreatedOnPreActiveCoordinator_AlignsInitialSystemState()
    {
        using var coordinator = new ScanCoordinator();
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("hold", onTick: _ => StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "hold")
            .Transition("hold", "stop")
            .BuildInstance();
        coordinator.AddStation(station);
        coordinator.StartAll();

        await using var host = new SupervisoryHost(coordinator);
        var snap = await host.GetSnapshotAsync();
        Assert.Equal(SystemState.Running, snap.State);

        coordinator.TriggerInterrupt(InterruptSignal.EStop);
        await using var eStopHost = new SupervisoryHost(coordinator);
        var eStopSnap = await eStopHost.GetSnapshotAsync();
        Assert.Equal(SystemState.EmergencyStopped, eStopSnap.State);
    }
}
