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
        Assert.Equal("INVALID_MODE", (await host.StepOnceAsync()).RejectionCode);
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

    [Fact]
    public async Task StepOnceAsync_FromStandbyInManual_StartsPausedAndAdvancesStepByStep()
    {
        using var coordinator = new ScanCoordinator();
        var stepTicks = 0;
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => { stepTicks++; return StepOutcome.Next; })
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(coordinator);
        Assert.True((await host.SetModeAsync(SystemMode.Manual)).IsAccepted);

        var snapManual = await host.GetSnapshotAsync();
        Assert.True(snapManual.Capabilities.StepOnce.IsAllowed);

        var stepStart = await host.StepOnceAsync();
        Assert.True(stepStart.IsAccepted);
        var afterStart = await host.GetSnapshotAsync();
        Assert.Equal(SystemState.Paused, afterStart.State);
        Assert.Equal(MachineRunState.Paused, station.State);
        Assert.Equal("work", station.CurrentNodeId);
        Assert.Equal(0, stepTicks);
        Assert.True(afterStart.Capabilities.StepOnce.IsAllowed);
        Assert.False(afterStart.Capabilities.Start.IsAllowed);

        Assert.True((await host.StepOnceAsync()).IsAccepted);
        var afterSecond = await host.GetSnapshotAsync();
        Assert.Equal(1, stepTicks);
        Assert.Equal(SystemState.Completed, afterSecond.State);
        Assert.Equal(MachineRunState.Completed, station.State);
    }

    [Fact]
    public async Task StepOnceAsync_FromStandbyInManual_IsRejectedWhenBlockingAlarmActive()
    {
        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(CreateTwoStepStation("StationA"));
        await using var host = new SupervisoryHost(coordinator);

        Assert.True((await host.SetModeAsync(SystemMode.Manual)).IsAccepted);
        await host.RaiseAlarmAsync("Safety", "BLOCK", "Blocking alarm", AlarmSeverity.Error);

        var snap = await host.GetSnapshotAsync();
        Assert.False(snap.Capabilities.Start.IsAllowed);
        Assert.False(snap.Capabilities.StepOnce.IsAllowed);
        Assert.Contains("blocking", snap.Capabilities.StepOnce.Reason!, StringComparison.OrdinalIgnoreCase);

        var result = await host.StepOnceAsync();
        Assert.False(result.IsAccepted);
        Assert.Equal("ACTIVE_BLOCKING_ALARMS", result.RejectionCode);
        Assert.Equal(SystemState.Standby, (await host.GetSnapshotAsync()).State);
    }

    [Fact]
    public async Task Capabilities_MatchLifecycleStateModeAndAlarmInterlocks()
    {
        using var emptyCoordinator = new ScanCoordinator();
        await using var emptyHost = new SupervisoryHost(emptyCoordinator);
        var emptySnap = await emptyHost.GetSnapshotAsync();
        Assert.False(emptySnap.Capabilities.Start.IsAllowed);
        Assert.False(emptySnap.Capabilities.StepOnce.IsAllowed);
        Assert.True(emptySnap.Capabilities.SetMode.IsAllowed);
        Assert.True(emptySnap.Capabilities.EmergencyStop.IsAllowed);

        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(CreateTwoStepStation("StationA"));
        await using var host = new SupervisoryHost(coordinator);

        var standbyAuto = await host.GetSnapshotAsync();
        Assert.True(standbyAuto.Capabilities.Start.IsAllowed);
        Assert.False(standbyAuto.Capabilities.Pause.IsAllowed);
        Assert.False(standbyAuto.Capabilities.Resume.IsAllowed);
        Assert.False(standbyAuto.Capabilities.StepOnce.IsAllowed);
        Assert.False(standbyAuto.Capabilities.Stop.IsAllowed);
        Assert.False(standbyAuto.Capabilities.Reset.IsAllowed);
        Assert.True(standbyAuto.Capabilities.SetMode.IsAllowed);
        Assert.True(standbyAuto.Capabilities.EmergencyStop.IsAllowed);

        Assert.True((await host.StartAsync()).IsAccepted);
        var running = await host.GetSnapshotAsync();
        Assert.False(running.Capabilities.Start.IsAllowed);
        Assert.True(running.Capabilities.Pause.IsAllowed);
        Assert.False(running.Capabilities.Resume.IsAllowed);
        Assert.False(running.Capabilities.StepOnce.IsAllowed);
        Assert.True(running.Capabilities.Stop.IsAllowed);
        Assert.False(running.Capabilities.Reset.IsAllowed);
        Assert.False(running.Capabilities.SetMode.IsAllowed);
        Assert.True(running.Capabilities.EmergencyStop.IsAllowed);

        Assert.True((await host.PauseAsync()).IsAccepted);
        var pausedAuto = await host.GetSnapshotAsync();
        Assert.False(pausedAuto.Capabilities.Pause.IsAllowed);
        Assert.True(pausedAuto.Capabilities.Resume.IsAllowed);
        Assert.False(pausedAuto.Capabilities.StepOnce.IsAllowed);
        Assert.True(pausedAuto.Capabilities.Stop.IsAllowed);

        Assert.True((await host.TriggerEmergencyStopAsync("Operator E-STOP")).IsAccepted);
        var eStopped = await host.GetSnapshotAsync();
        Assert.False(eStopped.Capabilities.EmergencyStop.IsAllowed);
        Assert.False(eStopped.Capabilities.Reset.IsAllowed);
        // Host API 端重複急停仍維持冪等接受
        Assert.True((await host.TriggerEmergencyStopAsync("Repeated E-STOP")).IsAccepted);

        Assert.True((await host.AcknowledgeAllAlarmsAsync()).IsAccepted);
        var acked = await host.GetSnapshotAsync();
        Assert.True(acked.Capabilities.Reset.IsAllowed);

        Assert.True((await host.ResetAsync()).IsAccepted);
        var backToStandby = await host.GetSnapshotAsync();
        Assert.True(backToStandby.Capabilities.Start.IsAllowed);
        Assert.True(backToStandby.Capabilities.EmergencyStop.IsAllowed);
    }
}
