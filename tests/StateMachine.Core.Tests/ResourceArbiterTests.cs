using Xunit;

namespace StateMachine.Core.Tests;

public class ResourceArbiterTests
{
    [Fact]
    public void Constructor_AndCreateRequester_ValidateBoundsAndIdentity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceArbiter<string, int>(capacity: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceArbiter<string, int>(capacity: 4, maxPendingPerRequester: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceArbiter<string, int>(capacity: 4, maxPendingPerRequester: 5));

        var arbiter = new ResourceArbiter<string, int>(capacity: 4, maxPendingPerRequester: 1);
        Assert.ThrowsAny<ArgumentException>(() => arbiter.CreateRequester(" "));
        var reqA = arbiter.CreateRequester("StationA");
        Assert.Equal("StationA", reqA.RequesterId);
        Assert.Throws<ArgumentException>(() => arbiter.CreateRequester("StationA"));
    }

    [Fact]
    public void PriorityFifo_SelectsHigherPriorityFirst_AndBreaksTiesFifo()
    {
        var arbiter = new ResourceArbiter<string, string>(capacity: 8, maxPendingPerRequester: 2, ArbitrationPolicy.PriorityFifo);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        var reqC = arbiter.CreateRequester("C");
        IResourceResponder<string, string> responder = arbiter;

        Assert.True(reqA.TryRequest("Low-1", out var idA1, priority: 0));
        Assert.True(reqB.TryRequest("Low-2", out var idB1, priority: 0));
        Assert.True(reqC.TryRequest("High-1", out var idC1, priority: 10));
        Assert.True(reqA.TryRequest("High-2", out var idA2, priority: 10));

        Assert.Equal(4, responder.PendingCount);
        Assert.False(responder.IsBusy);

        // 1st: C (High-1)
        Assert.True(responder.TryAccept(out var accepted1, out var who1, out var cmd1));
        Assert.Equal((idC1, "C", "High-1"), (accepted1, who1, cmd1));
        Assert.True(responder.IsBusy);
        Assert.False(responder.TryAccept(out _, out _, out _));
        Assert.True(responder.Complete(accepted1, "OK-C"));

        // 2nd (pipelined before C takes result): A (High-2)
        Assert.False(responder.IsBusy);
        Assert.True(responder.TryAccept(out var accepted2, out var who2, out var cmd2));
        Assert.Equal((idA2, "A", "High-2"), (accepted2, who2, cmd2));
        Assert.True(responder.Complete(accepted2, "OK-A2"));

        // 3rd: A (Low-1)
        Assert.True(responder.TryAccept(out var accepted3, out var who3, out var cmd3));
        Assert.Equal((idA1, "A", "Low-1"), (accepted3, who3, cmd3));
        Assert.True(responder.Fail(accepted3, "ERR-A1"));

        // 4th: B (Low-2)
        Assert.True(responder.TryAccept(out var accepted4, out var who4, out var cmd4));
        Assert.Equal((idB1, "B", "Low-2"), (accepted4, who4, cmd4));
        Assert.True(responder.Complete(accepted4, "OK-B1"));

        Assert.True(reqC.TryTakeResult(idC1, out var outC));
        Assert.True(outC.IsSuccess);
        Assert.Equal("OK-C", outC.Result);

        Assert.True(reqA.TryTakeResult(idA1, out var outA1));
        Assert.False(outA1.IsSuccess);
        Assert.Equal("ERR-A1", outA1.Error);

        Assert.True(reqA.TryTakeResult(idA2, out var outA2));
        Assert.True(outA2.IsSuccess);
        Assert.Equal("OK-A2", outA2.Result);

        Assert.True(reqB.TryTakeResult(idB1, out var outB1));
        Assert.True(outB1.IsSuccess);
        Assert.Equal("OK-B1", outB1.Result);
    }

    [Fact]
    public void Quotas_EnforceTotalCapacityAndPerRequesterPendingIncludingUnconsumedResults()
    {
        var arbiter = new ResourceArbiter<string, int>(capacity: 2, maxPendingPerRequester: 1);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        var reqC = arbiter.CreateRequester("C");
        IResourceResponder<string, int> responder = arbiter;

        Assert.True(reqA.TryRequest("A1", out var idA));
        Assert.False(reqA.TryRequest("A2", out _)); // MaxPendingPerRequester == 1
        Assert.Equal(1, reqA.PendingCount);

        Assert.True(reqB.TryRequest("B1", out var idB));
        Assert.False(reqC.TryRequest("C1", out _)); // Total capacity == 2

        // Complete A1 -> result unconsumed still counts toward A's quota & total capacity!
        Assert.True(responder.TryAccept(out var acceptedA, out _, out _));
        Assert.True(responder.Complete(acceptedA, 100));
        Assert.False(reqA.TryRequest("A-before-take", out _));
        Assert.False(reqC.TryRequest("C-before-take", out _));

        // Taking A's result frees both quotas
        Assert.True(reqA.TryTakeResult(idA, out var outcome));
        Assert.Equal(100, outcome.Result);
        Assert.Equal(0, reqA.PendingCount);
        Assert.True(reqC.TryRequest("C1", out var idC));
        Assert.Equal(ArbiterRequestState.Queued, reqC.GetRequestState(idC));
        Assert.Equal(ArbiterRequestState.Queued, reqB.GetRequestState(idB));
    }

    [Fact]
    public void CrossRequesterIsolation_BlocksInspectingTakingOrCancelingOthersRequests()
    {
        var arbiter = new ResourceArbiter<string, int>(capacity: 4, maxPendingPerRequester: 2);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        IResourceResponder<string, int> responder = arbiter;

        Assert.True(reqA.TryRequest("CmdA", out var idA));
        Assert.Equal(ArbiterRequestState.Queued, reqA.GetRequestState(idA));
        Assert.Equal(ArbiterRequestState.Unknown, reqB.GetRequestState(idA));
        Assert.False(reqB.Cancel(idA));

        Assert.True(responder.TryAccept(out _, out _, out _));
        Assert.True(responder.Complete(idA, 77));

        Assert.Equal(ArbiterRequestState.Unknown, reqB.GetRequestState(idA));
        Assert.False(reqB.TryTakeResult(idA, out _));
        Assert.False(reqB.Cancel(idA));

        Assert.True(reqA.TryTakeResult(idA, out var outcome));
        Assert.Equal(77, outcome.Result);
    }

    [Fact]
    public void FairRoundRobin_PreventsStarvation_AndRespectsHigherPriority()
    {
        var arbiter = new ResourceArbiter<string, string>(
            capacity: 9,
            maxPendingPerRequester: 3,
            ArbitrationPolicy.FairRoundRobin);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        var reqC = arbiter.CreateRequester("C");
        IResourceResponder<string, string> responder = arbiter;

        Assert.True(reqA.TryRequest("A1", out _, priority: 0));
        Assert.True(reqA.TryRequest("A2", out _, priority: 0));
        Assert.True(reqA.TryRequest("A3", out _, priority: 0));
        Assert.True(reqB.TryRequest("B1", out _, priority: 0));
        Assert.True(reqC.TryRequest("C1", out _, priority: 0));

        // 1st: A1
        Assert.True(responder.TryAccept(out var id1, out var who1, out var cmd1));
        Assert.Equal(("A", "A1"), (who1, cmd1));
        Assert.True(responder.Complete(id1, "ok"));

        // 2nd: B1 (輪到 B，不會連續服務 A2)
        Assert.True(responder.TryAccept(out var id2, out var who2, out var cmd2));
        Assert.Equal(("B", "B1"), (who2, cmd2));
        Assert.True(responder.Complete(id2, "ok"));

        // 3rd: C1
        Assert.True(responder.TryAccept(out var id3, out var who3, out var cmd3));
        Assert.Equal(("C", "C1"), (who3, cmd3));
        Assert.True(responder.Complete(id3, "ok"));

        // 插入高優先權插隊
        Assert.True(reqB.TryRequest("B-Urgent", out _, priority: 5));
        Assert.True(responder.TryAccept(out var id4, out var who4, out var cmd4));
        Assert.Equal(("B", "B-Urgent"), (who4, cmd4));
        Assert.True(responder.Complete(id4, "ok"));

        // 回到同優先權：僅剩 A2, A3
        Assert.True(responder.TryAccept(out var id5, out var who5, out var cmd5));
        Assert.Equal(("A", "A2"), (who5, cmd5));
        Assert.True(responder.Complete(id5, "ok"));

        Assert.True(responder.TryAccept(out var id6, out var who6, out var cmd6));
        Assert.Equal(("A", "A3"), (who6, cmd6));
        Assert.True(responder.Complete(id6, "ok"));
    }

    [Fact]
    public void Cancel_AcrossAllStates_FreesQuotaAndIgnoresStaleCompletion()
    {
        var arbiter = new ResourceArbiter<string, string>(capacity: 4, maxPendingPerRequester: 2);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        IResourceResponder<string, string> responder = arbiter;

        // 1) Queued cancel
        Assert.True(reqA.TryRequest("QueuedCmd", out var queuedId));
        Assert.True(reqA.Cancel(queuedId));
        Assert.False(reqA.Cancel(queuedId));
        Assert.Equal(ArbiterRequestState.Unknown, reqA.GetRequestState(queuedId));
        Assert.Equal(0, reqA.PendingCount);
        Assert.False(responder.TryAccept(out _, out _, out _));

        // 2) Busy cancel -> responder immediately ready & stale Complete/Fail rejected
        Assert.True(reqA.TryRequest("BusyCmd", out var busyId));
        Assert.True(reqB.TryRequest("NextCmd", out var nextId));
        Assert.True(responder.TryAccept(out var acceptedOld, out _, out _));
        Assert.Equal(busyId, acceptedOld);
        Assert.True(responder.IsRequestActive(busyId));

        Assert.True(reqA.Cancel(busyId));
        Assert.False(responder.IsRequestActive(busyId));
        Assert.False(responder.IsBusy);
        Assert.False(responder.Complete(busyId, "Stale"));
        Assert.False(responder.Fail(busyId, "StaleErr"));
        Assert.Equal(0, reqA.PendingCount);

        Assert.True(responder.TryAccept(out var acceptedNext, out var nextWho, out _));
        Assert.Equal((nextId, "B"), (acceptedNext, nextWho));
        Assert.True(responder.Complete(acceptedNext, "Fresh"));

        // 3) Completed cancel
        Assert.Equal(ArbiterRequestState.Completed, reqB.GetRequestState(nextId));
        Assert.True(reqB.Cancel(nextId));
        Assert.False(reqB.TryTakeResult(nextId, out _));
        Assert.Equal(0, reqB.PendingCount);

        // 4) Faulted cancel
        Assert.True(reqB.TryRequest("FaultCmd", out var faultId));
        Assert.True(responder.TryAccept(out _, out _, out _));
        Assert.True(responder.Fail(faultId, "BOOM"));
        Assert.Equal(ArbiterRequestState.Faulted, reqB.GetRequestState(faultId));
        Assert.True(reqB.Cancel(faultId));
        Assert.False(reqB.TryTakeResult(faultId, out _));
        Assert.Equal(0, reqB.PendingCount);
    }

    [Fact]
    public void Reset_ClearsAllState_KeepsRequestIdsMonotonic_AndKeepsRequestersReusable()
    {
        var arbiter = new ResourceArbiter<string, int>(capacity: 4, maxPendingPerRequester: 2);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        IResourceResponder<string, int> responder = arbiter;

        Assert.True(reqA.TryRequest("A1", out var id1));
        Assert.True(reqB.TryRequest("B1", out var id2));
        Assert.True(responder.TryAccept(out var activeId, out _, out _));

        arbiter.Reset();
        arbiter.Reset();

        Assert.False(responder.IsBusy);
        Assert.Equal(0, responder.PendingCount);
        Assert.False(responder.IsRequestActive(activeId));
        Assert.False(responder.Complete(activeId, 999));
        Assert.Equal(0, reqA.PendingCount);
        Assert.Equal(0, reqB.PendingCount);
        Assert.Equal(ArbiterRequestState.Unknown, reqA.GetRequestState(id1));
        Assert.Equal(ArbiterRequestState.Unknown, reqB.GetRequestState(id2));

        Assert.True(reqA.TryRequest("A2", out var id3));
        Assert.True(id3 > id2);
        Assert.True(responder.TryAccept(out var accepted3, out var who3, out var cmd3));
        Assert.Equal((id3, "A", "A2"), (accepted3, who3, cmd3));
    }

    [Fact]
    public void CurrentSnapshot_TracksBusyActiveQueuedAndUnconsumedAcrossTransitions()
    {
        var arbiter = new ResourceArbiter<string, int>(capacity: 6, maxPendingPerRequester: 2);
        var reqA = arbiter.CreateRequester("A");
        var reqB = arbiter.CreateRequester("B");
        IResourceResponder<string, int> responder = arbiter;

        Assert.Equal(new ResourceArbiterSnapshot(false, null, null, 0, 0, 6), arbiter.CurrentSnapshot);

        Assert.True(reqA.TryRequest("Cmd1", out var idA));
        Assert.True(reqB.TryRequest("Cmd2", out var idB));
        Assert.Equal(new ResourceArbiterSnapshot(false, null, null, 2, 0, 6), arbiter.CurrentSnapshot);

        Assert.True(responder.TryAccept(out _, out _, out _));
        Assert.Equal(new ResourceArbiterSnapshot(true, idA, "A", 1, 0, 6), arbiter.CurrentSnapshot);

        Assert.True(responder.Complete(idA, 1));
        Assert.Equal(new ResourceArbiterSnapshot(false, null, null, 1, 1, 6), arbiter.CurrentSnapshot);

        Assert.True(reqA.TryTakeResult(idA, out _));
        Assert.Equal(new ResourceArbiterSnapshot(false, null, null, 1, 0, 6), arbiter.CurrentSnapshot);

        Assert.True(responder.TryAccept(out _, out _, out _));
        Assert.Equal(new ResourceArbiterSnapshot(true, idB, "B", 0, 0, 6), arbiter.CurrentSnapshot);

        arbiter.Reset();
        Assert.Equal(new ResourceArbiterSnapshot(false, null, null, 0, 0, 6), arbiter.CurrentSnapshot);
    }

    [Fact]
    public void ScanCoordinator_ThreeRequestersSharingOneWorker_SupportsPriorityFaultAndEStopRecovery()
    {
        var arbiter = new ResourceArbiter<string, string>(
            capacity: 6,
            maxPendingPerRequester: 1,
            ArbitrationPolicy.PriorityFifo);

        var completionOrder = new List<string>();
        var bayResults = new Dictionary<string, ResourceOutcome<string>>();
        var bayReqIds = new Dictionary<string, long>();

        StateMachineInstance BuildBay(string name, int priority)
        {
            var requester = arbiter.CreateRequester(name);
            return new StateMachineBuilder(name)
                .Start("start")
                .Step("request", onTick: _ =>
                {
                    if (!bayReqIds.ContainsKey(name))
                    {
                        if (requester.TryRequest($"Pick:{name}", out var id, priority))
                            bayReqIds[name] = id;
                        return StepOutcome.Stay;
                    }

                    if (requester.TryTakeResult(bayReqIds[name], out var outcome))
                    {
                        bayResults[name] = outcome;
                        if (outcome.IsSuccess)
                        {
                            completionOrder.Add(name);
                            return StepOutcome.Next;
                        }
                        return StepOutcome.Fault("ROBOT_FAIL", outcome.Error ?? "fail");
                    }

                    return StepOutcome.Stay;
                })
                .Stop("done")
                .Transition("start", "request")
                .Transition("request", "done")
                .BuildInstance();
        }

        IResourceResponder<string, string> responder = arbiter;
        long activeRobotReq = 0;
        string? activeRobotWho = null;
        var robotTicksRemaining = 0;
        var shutdownRobot = false;

        var robotStation = new StateMachineBuilder("RobotArm")
            .Start("start")
            .Step("idle", onTick: _ =>
            {
                if (shutdownRobot)
                    return StepOutcome.To("Shutdown");

                if (responder.TryAccept(out var reqId, out var who, out string? _))
                {
                    activeRobotReq = reqId;
                    activeRobotWho = who;
                    robotTicksRemaining = 1;
                    return StepOutcome.Next;
                }

                return StepOutcome.Stay;
            })
            .Step("working", onTick: _ =>
            {
                if (robotTicksRemaining-- > 0)
                    return StepOutcome.Stay;

                if (activeRobotWho == "BayB")
                    responder.Fail(activeRobotReq, "PICK_FAIL");
                else
                    responder.Complete(activeRobotReq, $"DONE:{activeRobotWho}");

                activeRobotReq = 0;
                activeRobotWho = null;
                return StepOutcome.Next;
            })
            .Link("loop", "idle")
            .Stop("stop")
            .Transition("start", "idle")
            .Transition("idle", "working")
            .Transition("idle", "stop", "Shutdown")
            .Transition("working", "loop")
            .BuildInstance();

        var bayA = BuildBay("BayA", priority: 0);
        var bayB = BuildBay("BayB", priority: 0);
        var bayC = BuildBay("BayC", priority: 10);

        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(bayA);
        coordinator.AddStation(bayB);
        coordinator.AddStation(bayC);
        coordinator.AddStation(robotStation);
        coordinator.OnReset = () =>
        {
            arbiter.Reset();
            bayReqIds.Clear();
            bayResults.Clear();
            completionOrder.Clear();
            activeRobotReq = 0;
            activeRobotWho = null;
            shutdownRobot = false;
        };

        coordinator.StartAll();
        for (var i = 0; i < 20 && (bayA.State == MachineRunState.Running || bayB.State == MachineRunState.Running || bayC.State == MachineRunState.Running); i++)
            coordinator.ExecuteSingleCycle();

        Assert.Equal(MachineRunState.Completed, bayC.State);
        Assert.Equal(MachineRunState.Faulted, bayB.State);
        Assert.Equal("PICK_FAIL", bayB.FaultMessage);
        Assert.Equal(MachineRunState.Completed, bayA.State);
        // BayC (priority 10) 必須比同優先權的 BayA 先完成（BayA 在第一個週期同時送出並與 BayC 並列於第 2 週期被接收前排序）
        Assert.Equal("BayC", completionOrder[0]);
        Assert.Equal("DONE:BayC", bayResults["BayC"].Result);
        Assert.Equal("DONE:BayA", bayResults["BayA"].Result);

        // 驗證急停中斷 + ResetAll 復歸後可重新運轉
        coordinator.ResetAll();
        coordinator.StartAll();
        coordinator.ExecuteSingleCycle();
        Assert.True(arbiter.CurrentSnapshot.IsBusy || arbiter.CurrentSnapshot.QueuedCount > 0);

        coordinator.TriggerInterrupt(InterruptSignal.EStop);
        coordinator.ExecuteSingleCycle();
        Assert.Equal(MachineRunState.Aborted, robotStation.State);

        coordinator.ResetAll();
        Assert.Equal(new ResourceArbiterSnapshot(false, null, null, 0, 0, 6), arbiter.CurrentSnapshot);

        coordinator.StartAll();
        for (var i = 0; i < 20 && bayC.State == MachineRunState.Running; i++)
            coordinator.ExecuteSingleCycle();
        Assert.Equal(MachineRunState.Completed, bayC.State);
    }
}
