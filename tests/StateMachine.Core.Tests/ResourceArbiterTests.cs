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
}
