using StateMachine.Core;
using Xunit;

namespace StateMachine.Supervisory.Tests;

public sealed class FaultAndEmergencyStopTests
{
    private static StateMachineInstance CreateFaultingStation(string name) =>
        new StateMachineBuilder(name)
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Fault("SENSOR_FAIL", "Sensor failure"))
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();

    private static StateMachineInstance CreateHoldingStation(string name, Func<bool> canProceed) =>
        new StateMachineBuilder(name)
            .Start("start")
            .Step("work", onTick: _ => canProceed() ? StepOutcome.Next : StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();

    [Theory]
    [InlineData(FaultPolicy.AbortOtherStations, MachineRunState.Aborted)]
    [InlineData(FaultPolicy.PauseOtherStations, MachineRunState.Paused)]
    [InlineData(FaultPolicy.ContinueOtherStations, MachineRunState.Running)]
    public async Task FaultPolicy_AppliesConfiguredInterlockToPeerStations(
        FaultPolicy policy,
        MachineRunState expectedPeerState)
    {
        using var coordinator = new ScanCoordinator();
        var faulting = CreateFaultingStation("StationA");
        var peer = CreateHoldingStation("StationB", () => false);
        coordinator.AddStation(faulting);
        coordinator.AddStation(peer);

        await using var host = new SupervisoryHost(
            coordinator,
            new SupervisoryOptions { FaultPolicy = policy });

        Assert.True((await host.StartAsync()).IsAccepted);
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();

        Assert.Equal(MachineRunState.Faulted, faulting.State);
        Assert.Equal(expectedPeerState, peer.State);
        Assert.Equal(SystemState.Faulted, host.CurrentSnapshot.State);

        var alarm = Assert.Single(host.CurrentSnapshot.ActiveAlarms);
        Assert.Equal("StationA", alarm.Source);
        Assert.Equal("SENSOR_FAIL", alarm.Code);
        Assert.Equal(AlarmSeverity.Error, alarm.Severity);
    }

    [Fact]
    public async Task TriggerEmergencyStopAsync_LatchesInterruptImmediately_AndAvoidsDoubleCountingOnScan()
    {
        using var coordinator = new ScanCoordinator();
        var station = CreateHoldingStation("StationA", () => false);
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(coordinator);
        Assert.True((await host.StartAsync()).IsAccepted);

        var estopResult = await host.TriggerEmergencyStopAsync("Operator E-Stop");
        Assert.True(estopResult.IsAccepted);
        Assert.Equal(InterruptSignal.EStop, coordinator.ActiveInterrupt);
        Assert.Equal(SystemState.EmergencyStopped, host.CurrentSnapshot.State);

        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();

        Assert.Equal(MachineRunState.Aborted, station.State);
        var alarm = Assert.Single(host.CurrentSnapshot.ActiveAlarms);
        Assert.Equal("Safety", alarm.Source);
        Assert.Equal("ESTOP", alarm.Code);
        Assert.Equal(AlarmSeverity.Critical, alarm.Severity);
        Assert.Equal(1, alarm.OccurrenceCount);

        Assert.True((await host.TriggerEmergencyStopAsync("Repeated E-Stop")).IsAccepted);
        Assert.Equal(SystemState.EmergencyStopped, host.CurrentSnapshot.State);
        Assert.Equal(2, Assert.Single(host.CurrentSnapshot.ActiveAlarms).OccurrenceCount);
    }

    [Fact]
    public async Task HardwareSafetyGuardInterrupt_ReportsViaOnSafetyAbort_AndRequiresTwoStepRecovery()
    {
        using var coordinator = new ScanCoordinator();
        var guardTripped = false;
        coordinator.PreTickSafetyGuard = () => guardTripped ? InterruptSignal.SafetyGuard : null;

        var station = CreateHoldingStation("StationA", () => false);
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(coordinator);
        Assert.True((await host.StartAsync()).IsAccepted);

        guardTripped = true;
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();

        Assert.Equal(InterruptSignal.SafetyGuard, coordinator.ActiveInterrupt);
        Assert.Equal(MachineRunState.Aborted, station.State);
        Assert.Equal(SystemState.EmergencyStopped, host.CurrentSnapshot.State);

        var alarm = Assert.Single(host.CurrentSnapshot.ActiveAlarms);
        Assert.Equal("Safety", alarm.Source);
        Assert.Equal("SAFETY_GUARD", alarm.Code);
        Assert.Equal(AlarmSeverity.Critical, alarm.Severity);

        Assert.Equal("INVALID_STATE", (await host.StartAsync()).RejectionCode);
        Assert.Equal("INVALID_STATE", (await host.ResumeAsync()).RejectionCode);

        var resetBeforeAck = await host.ResetAsync();
        Assert.False(resetBeforeAck.IsAccepted);
        Assert.Equal("UNACKNOWLEDGED_ALARMS", resetBeforeAck.RejectionCode);

        guardTripped = false;
        Assert.True((await host.AcknowledgeAllAlarmsAsync()).IsAccepted);

        var resetAfterAck = await host.ResetAsync();
        Assert.True(resetAfterAck.IsAccepted);
        Assert.Equal(SystemState.Standby, host.CurrentSnapshot.State);
        Assert.Equal(InterruptSignal.None, coordinator.ActiveInterrupt);
        Assert.Equal(MachineRunState.Idle, station.State);
        Assert.Empty(host.CurrentSnapshot.ActiveAlarms);
        Assert.Single(host.CurrentSnapshot.AlarmHistory);
        Assert.Equal(AlarmState.Cleared, host.CurrentSnapshot.AlarmHistory[0].State);

        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.Equal(SystemState.Running, host.CurrentSnapshot.State);
    }

    [Fact]
    public async Task StepOnce_MultiStationFault_RaisesAlarmsAndEventsForAllFaultedStations()
    {
        using var coordinator = new ScanCoordinator();
        var stationA = CreateFaultingStation("StationA");
        var stationB = CreateFaultingStation("StationB");
        coordinator.AddStation(stationA);
        coordinator.AddStation(stationB);

        await using var host = new SupervisoryHost(
            coordinator,
            new SupervisoryOptions { FaultPolicy = FaultPolicy.ContinueOtherStations });

        var stationEvents = new List<SupervisoryEvent.StationStateChanged>();
        using var sub = host.Subscribe(evt =>
        {
            if (evt is SupervisoryEvent.StationStateChanged changed)
                lock (stationEvents)
                    stationEvents.Add(changed);
        });

        Assert.True((await host.SetModeAsync(SystemMode.Manual)).IsAccepted);
        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.True((await host.PauseAsync()).IsAccepted);
        Assert.True((await host.StepOnceAsync()).IsAccepted);
        await host.FlushEventsAsync();

        Assert.Equal(SystemState.Faulted, host.CurrentSnapshot.State);
        Assert.Equal(2, host.CurrentSnapshot.ActiveAlarms.Count);
        Assert.Contains(host.CurrentSnapshot.ActiveAlarms, a => a.Source == "StationA" && a.Code == "SENSOR_FAIL");
        Assert.Contains(host.CurrentSnapshot.ActiveAlarms, a => a.Source == "StationB" && a.Code == "SENSOR_FAIL");

        lock (stationEvents)
        {
            Assert.Contains(stationEvents, e => e.StationName == "StationA" && e.CurrentState == MachineRunState.Faulted);
            Assert.Contains(stationEvents, e => e.StationName == "StationB" && e.CurrentState == MachineRunState.Faulted);
        }

        // 後續掃描週期不應重複上報或累加 OccurrenceCount
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();
        Assert.All(host.CurrentSnapshot.ActiveAlarms, a => Assert.Equal(1, a.OccurrenceCount));
    }
}
