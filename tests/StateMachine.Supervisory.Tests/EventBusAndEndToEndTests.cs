using System.Collections.Concurrent;
using Proto;
using StateMachine.Core;
using StateMachine.Supervisory.Internal.Actors;
using Xunit;

namespace StateMachine.Supervisory.Tests;

public sealed class EventBusAndEndToEndTests
{
    [Fact]
    public async Task Subscribe_DeliversAllEventTypes_IsolatesFaultySubscribers_AndUnsubscribesIdempotently()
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

        await using var host = new SupervisoryHost(coordinator);
        var received = new ConcurrentQueue<SupervisoryEvent>();

        using var faultySub = host.Subscribe(_ => throw new InvalidOperationException("Subscriber failure"));
        using var healthySub = host.Subscribe(evt => received.Enqueue(evt));

        Assert.True((await host.SetModeAsync(SystemMode.Manual)).IsAccepted);
        Assert.True((await host.StartAsync()).IsAccepted);
        coordinator.ExecuteSingleCycle();
        await host.FlushEventsAsync();

        var alarm = await host.RaiseAlarmAsync("Vision", "V01", "Warning message", AlarmSeverity.Warning);
        Assert.True((await host.AcknowledgeAlarmAsync(alarm.AlarmId)).IsAccepted);
        Assert.True((await host.ClearAlarmAsync(alarm.AlarmId)).IsAccepted);
        Assert.True(host.TryPublishEvent(new SupervisoryEvent.CustomTelemetryEvent("Vision", "Score", 99.5, DateTimeOffset.UtcNow)));
        await host.FlushEventsAsync();

        var events = received.ToArray();
        Assert.Contains(events, e => e is SupervisoryEvent.SystemModeChanged { PreviousMode: SystemMode.Auto, CurrentMode: SystemMode.Manual });
        Assert.Contains(events, e => e is SupervisoryEvent.SystemStateChanged { PreviousState: SystemState.Standby, CurrentState: SystemState.Running });
        Assert.Contains(events, e => e is SupervisoryEvent.StationStateChanged { StationName: "StationA", CurrentState: MachineRunState.Completed });
        Assert.Contains(events, e => e is SupervisoryEvent.SystemStateChanged { PreviousState: SystemState.Running, CurrentState: SystemState.Completed });
        Assert.Contains(events, e => e is SupervisoryEvent.AlarmChanged { Alarm.State: AlarmState.ActiveUnacknowledged });
        Assert.Contains(events, e => e is SupervisoryEvent.AlarmChanged { Alarm.State: AlarmState.Cleared });
        Assert.Contains(events, e => e is SupervisoryEvent.CustomTelemetryEvent { EventName: "Score" });

        healthySub.Dispose();
        healthySub.Dispose();
        var countAfterUnsubscribe = received.Count;

        Assert.True((await host.ResetAsync()).IsAccepted);
        await host.FlushEventsAsync();
        Assert.Equal(countAfterUnsubscribe, received.Count);
    }

    [Fact]
    public async Task SupervisorRootStrategy_RestartsFailingChildActor()
    {
        var system = new ActorSystem();
        var restartedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startCount = 0;

        var supervisorProps = Props.FromFunc(ctx =>
            {
                if (ctx.Message is Started)
                {
                    var childProps = Props.FromFunc(childCtx =>
                    {
                        switch (childCtx.Message)
                        {
                            case Started:
                                if (Interlocked.Increment(ref startCount) == 2)
                                    restartedSignal.TrySetResult();
                                break;
                            case string msg when msg == "boom":
                                throw new InvalidOperationException("Simulated child failure");
                            case string msg when msg == "ping":
                                childCtx.Respond("pong");
                                break;
                        }

                        return Task.CompletedTask;
                    });
                    var childPid = ctx.Spawn(childProps);
                    ctx.Send(childPid, "boom");
                    return Task.CompletedTask;
                }

                if (ctx.Message is string query && query == "get-child")
                {
                    ctx.Respond(ctx.Children.Single());
                }

                return Task.CompletedTask;
            })
            .WithChildSupervisorStrategy(SupervisorRootActor.DefaultStrategy);

        var supervisorPid = system.Root.Spawn(supervisorProps);
        await restartedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var child = await system.Root.RequestAsync<PID>(supervisorPid, "get-child", TimeSpan.FromSeconds(5));
        var pong = await system.Root.RequestAsync<string>(child, "ping", TimeSpan.FromSeconds(5));
        Assert.Equal("pong", pong);

        await system.ShutdownAsync();
    }

    [Fact]
    public async Task EndToEnd_MultiStationWithStartLoop_SupportsPauseResumeCompletedEStopAndRecovery()
    {
        using var coordinator = new ScanCoordinator();
        var handshake = new StationHandshake<string, string>();
        long activeRequestId = 0;
        var allowStationBFinish = false;

        var stationA = new StateMachineBuilder("Loader")
            .Start("start")
            .Step("request", onTick: _ =>
            {
                if (activeRequestId == 0 && handshake.TryRequest("LOAD_PART", out var reqId))
                    activeRequestId = reqId;

                if (activeRequestId != 0 && handshake.TryTakeResult(activeRequestId, out var outcome) && outcome.IsSuccess)
                    return StepOutcome.Next;

                return StepOutcome.Stay;
            })
            .Stop("stop")
            .Transition("start", "request")
            .Transition("request", "stop")
            .BuildInstance();

        var stationB = new StateMachineBuilder("Processor")
            .Start("start")
            .Step("process", onTick: _ =>
            {
                if (handshake.TryAccept(out var reqId, out string? _))
                    handshake.Complete(reqId, "OK");

                return allowStationBFinish ? StepOutcome.Next : StepOutcome.Stay;
            })
            .Stop("stop")
            .Transition("start", "process")
            .Transition("process", "stop")
            .BuildInstance();

        coordinator.AddStation(stationA);
        coordinator.AddStation(stationB);
        coordinator.OnReset = () =>
        {
            handshake.Reset();
            activeRequestId = 0;
            allowStationBFinish = false;
        };

        await using var host = new SupervisoryHost(coordinator);

        var loaderCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var systemCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var systemEmergencyStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var sub = host.Subscribe(evt =>
        {
            switch (evt)
            {
                case SupervisoryEvent.StationStateChanged { StationName: "Loader", CurrentState: MachineRunState.Completed }:
                    loaderCompleted.TrySetResult();
                    break;
                case SupervisoryEvent.SystemStateChanged { CurrentState: SystemState.Completed }:
                    systemCompleted.TrySetResult();
                    break;
                case SupervisoryEvent.SystemStateChanged { CurrentState: SystemState.EmergencyStopped }:
                    systemEmergencyStopped.TrySetResult();
                    break;
            }
        });

        coordinator.StartLoop(10);
        try
        {
            Assert.True((await host.StartAsync()).IsAccepted);
            await loaderCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True((await host.PauseAsync()).IsAccepted);
            Assert.Equal(SystemState.Paused, host.CurrentSnapshot.State);

            host.EnqueueControlAction(() => allowStationBFinish = true);
            Assert.True((await host.ResumeAsync()).IsAccepted);
            await systemCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(SystemState.Completed, host.CurrentSnapshot.State);

            Assert.True((await host.ResetAsync()).IsAccepted);
            Assert.Equal(SystemState.Standby, host.CurrentSnapshot.State);

            Assert.True((await host.StartAsync()).IsAccepted);
            Assert.True((await host.TriggerEmergencyStopAsync("Guard opened")).IsAccepted);
            await systemEmergencyStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("UNACKNOWLEDGED_ALARMS", (await host.ResetAsync()).RejectionCode);
            Assert.True((await host.AcknowledgeAllAlarmsAsync()).IsAccepted);
            Assert.True((await host.ResetAsync()).IsAccepted);
            Assert.Equal(SystemState.Standby, host.CurrentSnapshot.State);
            Assert.Equal(InterruptSignal.None, coordinator.ActiveInterrupt);
        }
        finally
        {
            coordinator.StopLoop();
        }
    }
}
