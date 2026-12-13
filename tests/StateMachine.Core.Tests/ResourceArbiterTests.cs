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
}
