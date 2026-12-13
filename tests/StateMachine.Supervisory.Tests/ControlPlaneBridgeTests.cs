using StateMachine.Core;
using Xunit;

namespace StateMachine.Supervisory.Tests;

public sealed class ControlPlaneBridgeTests
{
    [Fact]
    public async Task BoundedChannel_DropsOldestAndTracksDroppedCount_WithoutBlocking()
    {
        using var coordinator = new ScanCoordinator();
        await using var host = new SupervisoryHost(
            coordinator,
            new SupervisoryOptions { EventChannelCapacity = 4 });

        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 5000; i++)
        {
            var accepted = host.TryPublishEvent(
                new SupervisoryEvent.CustomTelemetryEvent("Sensor", "Sample", i, now));
            Assert.True(accepted);
        }

        await host.FlushEventsAsync();
        var snapshot = await host.GetSnapshotAsync();
        Assert.True(snapshot.DroppedEventCount > 0);
    }

    [Fact]
    public async Task CoordinatorHooks_AreChainedDuringHostLifetime_AndRestoredOnDispose()
    {
        using var coordinator = new ScanCoordinator();
        var beforeCalls = 0;
        var afterCalls = 0;
        var resetCalls = 0;
        var safetyCalls = 0;

        Action originalBefore = () => beforeCalls++;
        Action originalAfter = () => afterCalls++;
        Action originalReset = () => resetCalls++;
        Action<InterruptSignal> originalSafety = _ => safetyCalls++;

        coordinator.OnBeforeScan = originalBefore;
        coordinator.OnAfterScan = originalAfter;
        coordinator.OnReset = originalReset;
        coordinator.OnSafetyAbort = originalSafety;

        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Next)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        var host = new SupervisoryHost(coordinator);

        await host.StartAsync();
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();
        await host.StopAsync();

        Assert.Equal(1, beforeCalls);
        Assert.Equal(1, afterCalls);
        Assert.Equal(1, resetCalls);
        Assert.Equal(0, safetyCalls);

        await host.DisposeAsync();

        Assert.Same(originalBefore, coordinator.OnBeforeScan);
        Assert.Same(originalAfter, coordinator.OnAfterScan);
        Assert.Same(originalReset, coordinator.OnReset);
        Assert.Same(originalSafety, coordinator.OnSafetyAbort);
    }

    [Fact]
    public async Task EnqueueControlAction_AndSingleCycleCompletion_SynchronizesViaFlush()
    {
        using var coordinator = new ScanCoordinator();
        var armed = false;
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("wait", onTick: _ => armed ? StepOutcome.Next : StepOutcome.Stay)
            .Stop("stop")
            .Transition("start", "wait")
            .Transition("wait", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(coordinator);
        Assert.True((await host.StartAsync()).IsAccepted);

        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();
        Assert.Equal(SystemState.Running, host.CurrentSnapshot.State);

        host.EnqueueControlAction(() => armed = true);
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();

        Assert.True(armed);
        Assert.Equal(SystemState.Completed, host.CurrentSnapshot.State);
        Assert.NotNull(host.CurrentSnapshot.ControlSnapshot);
        Assert.Equal(2, host.CurrentSnapshot.ControlSnapshot!.TickCount);
    }

    [Fact]
    public async Task TelemetryFlood_DoesNotDropSafetyOrStationFaultControlEvents()
    {
        using var coordinator = new ScanCoordinator();
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Fault("FAULT_1", "boom"))
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(
            coordinator,
            new SupervisoryOptions { EventChannelCapacity = 4 });

        Assert.True((await host.StartAsync()).IsAccepted);
        coordinator.ExecuteSingleCycle();

        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 5000; i++)
            host.TryPublishEvent(new SupervisoryEvent.CustomTelemetryEvent("Sensor", "Flood", i, now));

        await host.FlushEventsAsync();

        Assert.True(host.CurrentSnapshot.DroppedEventCount > 0);
        Assert.Equal(SystemState.Faulted, host.CurrentSnapshot.State);
        Assert.Single(host.CurrentSnapshot.ActiveAlarms);
    }

    [Fact]
    public async Task AllCompleted_IsEdgeTriggered_WithoutFloodingIdleCycles()
    {
        using var coordinator = new ScanCoordinator();
        var station = new StateMachineBuilder("StationA")
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Next)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();
        coordinator.AddStation(station);

        await using var host = new SupervisoryHost(
            coordinator,
            new SupervisoryOptions { EventChannelCapacity = 2 });

        var stateChanges = 0;
        using var sub = host.Subscribe(evt =>
        {
            if (evt is SupervisoryEvent.SystemStateChanged)
                Interlocked.Increment(ref stateChanges);
        });

        Assert.True((await host.StartAsync()).IsAccepted);
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();
        Assert.Equal(SystemState.Completed, host.CurrentSnapshot.State);
        var countAtCompletion = Volatile.Read(ref stateChanges);

        for (var i = 0; i < 20; i++)
            coordinator.ExecuteSingleCycle();

        await host.FlushEventsAsync();
        Assert.Equal(countAtCompletion, Volatile.Read(ref stateChanges));
        Assert.Equal(0, host.CurrentSnapshot.DroppedEventCount);
    }

    [Fact]
    public async Task FlushEventsAsync_SupportsCancellationWithoutLeakingCompletedBarrier()
    {
        using var coordinator = new ScanCoordinator();
        await using var host = new SupervisoryHost(coordinator);
        using var longLivedCts = new CancellationTokenSource();

        for (var i = 0; i < 50; i++)
            await host.FlushEventsAsync(longLivedCts.Token);

        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.FlushEventsAsync(canceledCts.Token));
    }
}
