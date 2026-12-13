using Xunit;

namespace StateMachine.Core.Tests;

public class StationHandshakeTests
{
    [Fact]
    public void HappyPath_TransitionsIdleRequestedBusyCompletedIdle_ViaRoleInterfaces()
    {
        var handshake = new StationHandshake<string, int>();
        IHandshakeRequester<string, int> requester = handshake;
        IHandshakeResponder<string, int> responder = handshake;

        Assert.Equal(HandshakeState.Idle, handshake.State);
        Assert.Equal(0, handshake.ActiveRequestId);

        Assert.True(requester.TryRequest("BakePizza", out var requestId));
        Assert.True(requestId > 0);
        Assert.Equal(HandshakeState.Requested, requester.State);
        Assert.Equal(requestId, handshake.ActiveRequestId);

        Assert.True(responder.TryAccept(out var acceptedId, out var command));
        Assert.Equal(requestId, acceptedId);
        Assert.Equal("BakePizza", command);
        Assert.Equal(HandshakeState.Busy, responder.State);

        Assert.True(responder.Complete(acceptedId, 42));
        Assert.Equal(HandshakeState.Completed, requester.State);

        Assert.True(requester.TryTakeResult(requestId, out var outcome));
        Assert.True(outcome.IsSuccess);
        Assert.Equal(42, outcome.Result);
        Assert.Null(outcome.Error);

        Assert.Equal(HandshakeState.Idle, handshake.State);
        Assert.Equal(0, handshake.ActiveRequestId);
    }

    [Fact]
    public void FaultPath_TransitionsBusyFaultedIdle_PreservesError()
    {
        var handshake = new StationHandshake<string, int>();
        IHandshakeRequester<string, int> requester = handshake;
        IHandshakeResponder<string, int> responder = handshake;

        Assert.True(requester.TryRequest("Measure", out var requestId));
        Assert.True(responder.TryAccept(out var acceptedId, out _));
        Assert.True(responder.Fail(acceptedId, "OVEN_OVERHEAT"));
        Assert.Equal(HandshakeState.Faulted, requester.State);

        Assert.True(requester.TryTakeResult(requestId, out var outcome));
        Assert.False(outcome.IsSuccess);
        Assert.Equal(0, outcome.Result);
        Assert.Equal("OVEN_OVERHEAT", outcome.Error);
        Assert.Equal(HandshakeState.Idle, handshake.State);
    }

    [Fact]
    public void InvalidStateOperations_ReturnFalseWithoutCorruptingActiveRequest()
    {
        var handshake = new StationHandshake<string, int>();
        IHandshakeRequester<string, int> requester = handshake;
        IHandshakeResponder<string, int> responder = handshake;

        Assert.False(responder.TryAccept(out var unusedId, out var unusedCmd));
        Assert.Equal(0, unusedId);
        Assert.Null(unusedCmd);

        Assert.True(requester.TryRequest("First", out var firstId));
        Assert.False(requester.TryRequest("Second", out var secondId));
        Assert.Equal(0, secondId);
        Assert.Equal(HandshakeState.Requested, handshake.State);

        Assert.True(responder.TryAccept(out var acceptedId, out var cmd));
        Assert.Equal(firstId, acceptedId);
        Assert.Equal("First", cmd);

        Assert.False(responder.TryAccept(out _, out _));
        Assert.False(requester.TryRequest("Third", out _));
        Assert.False(requester.TryTakeResult(firstId, out _));

        Assert.True(responder.Complete(firstId, 7));
        Assert.False(responder.Complete(firstId, 8));
        Assert.False(responder.Fail(firstId, "late"));

        Assert.True(requester.TryTakeResult(firstId, out var firstOutcome));
        Assert.Equal(7, firstOutcome.Result);
        Assert.False(requester.TryTakeResult(firstId, out _));
    }

    [Theory]
    [InlineData(HandshakeState.Requested)]
    [InlineData(HandshakeState.Busy)]
    [InlineData(HandshakeState.Completed)]
    [InlineData(HandshakeState.Faulted)]
    public void Cancel_WithMatchingIdFromAnyActiveState_ReturnsToIdle(HandshakeState targetState)
    {
        var handshake = new StationHandshake<string, int>();
        IHandshakeRequester<string, int> requester = handshake;
        IHandshakeResponder<string, int> responder = handshake;

        Assert.True(requester.TryRequest("Cmd", out var reqId));
        if (targetState is HandshakeState.Busy or HandshakeState.Completed or HandshakeState.Faulted)
            Assert.True(responder.TryAccept(out _, out _));
        if (targetState == HandshakeState.Completed)
            Assert.True(responder.Complete(reqId, 1));
        if (targetState == HandshakeState.Faulted)
            Assert.True(responder.Fail(reqId, "err"));

        Assert.False(requester.Cancel(reqId + 99));
        Assert.Equal(targetState, handshake.State);

        Assert.True(requester.Cancel(reqId));
        Assert.Equal(HandshakeState.Idle, handshake.State);
        Assert.Equal(0, handshake.ActiveRequestId);
        Assert.False(requester.Cancel(reqId));
    }

    [Fact]
    public void StaleResponderCompletionAfterCancelAndNewRequest_IsIgnored()
    {
        var handshake = new StationHandshake<string, string>();
        IHandshakeRequester<string, string> requester = handshake;
        IHandshakeResponder<string, string> responder = handshake;

        Assert.True(requester.TryRequest("Order1", out var oldId));
        Assert.True(responder.TryAccept(out var acceptedOldId, out _));
        Assert.Equal(oldId, acceptedOldId);

        Assert.True(requester.Cancel(oldId));

        Assert.True(requester.TryRequest("Order2", out var newId));
        Assert.True(newId > oldId);
        Assert.True(responder.TryAccept(out var acceptedNewId, out var newCmd));
        Assert.Equal(newId, acceptedNewId);
        Assert.Equal("Order2", newCmd);

        Assert.False(responder.Complete(oldId, "StaleResult"));
        Assert.False(responder.Fail(oldId, "StaleError"));
        Assert.Equal(HandshakeState.Busy, handshake.State);

        Assert.True(responder.Complete(newId, "FreshResult"));
        Assert.False(requester.TryTakeResult(oldId, out _));
        Assert.True(requester.TryTakeResult(newId, out var outcome));
        Assert.True(outcome.IsSuccess);
        Assert.Equal("FreshResult", outcome.Result);
    }

    [Fact]
    public void Reset_ClearsStateToIdle_WhileKeepingRequestIdsMonotonic()
    {
        var handshake = new StationHandshake<int, int>();

        Assert.True(handshake.TryRequest(10, out var firstId));
        Assert.True(handshake.TryAccept(out _, out _));

        handshake.Reset();
        Assert.Equal(HandshakeState.Idle, handshake.State);
        Assert.Equal(0, handshake.ActiveRequestId);
        Assert.False(handshake.Complete(firstId, 99));
        Assert.False(handshake.TryTakeResult(firstId, out _));

        Assert.True(handshake.TryRequest(20, out var secondId));
        Assert.True(secondId > firstId);
        Assert.False(handshake.Complete(firstId, 99));
        Assert.True(handshake.TryAccept(out var acceptedId, out var cmd));
        Assert.Equal(secondId, acceptedId);
        Assert.Equal(20, cmd);
    }
}
