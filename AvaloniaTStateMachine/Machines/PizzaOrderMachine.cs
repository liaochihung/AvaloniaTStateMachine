using AvaloniaTStateMachine.Simulation;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Machines;

public sealed class PizzaOrderMachine : PizzaOrderMachineBase
{
    private readonly IShopControlStatus _shopStatus;
    private readonly OrderStationInterlock _orderInterlock;
    private readonly IKitchenStatus _kitchenStatus;
    private readonly IHandshakeRequester<BakeOrderCommand, BakeOrderResult> _kitchenHandshake;
    private readonly TimeProvider? _timeProvider;
    private long _handledCallSequence;
    private long _activeBakeRequestId;

    public PizzaOrderMachine(
        IShopControlStatus shopStatus,
        OrderStationInterlock orderInterlock,
        IKitchenStatus kitchenStatus,
        IHandshakeRequester<BakeOrderCommand, BakeOrderResult> kitchenHandshake,
        TimeProvider? timeProvider = null,
        ISubMachineResolver? resolver = null)
        : base(timeProvider: timeProvider, subMachineResolver: resolver)
    {
        ArgumentNullException.ThrowIfNull(shopStatus);
        ArgumentNullException.ThrowIfNull(orderInterlock);
        ArgumentNullException.ThrowIfNull(kitchenStatus);
        ArgumentNullException.ThrowIfNull(kitchenHandshake);

        _shopStatus = shopStatus;
        _orderInterlock = orderInterlock;
        _kitchenStatus = kitchenStatus;
        _kitchenHandshake = kitchenHandshake;
        _timeProvider = timeProvider;
    }

    internal void ResetRuntimeState(long currentCallSequence)
    {
        _handledCallSequence = currentCallSequence;
        _activeBakeRequestId = 0;
    }

    protected override StepOutcome OnInitializeTick(StepContext context) =>
        Dwell(context);

    protected override StepOutcome OnWaitForCallTick(StepContext context)
    {
        if (_shopStatus.IsShutdownRequested)
            return StepOutcome.To(PizzaOrderMachineBase.WaitForCallPorts.Shutdown);

        if (_shopStatus.IncomingCallSequence > _handledCallSequence)
        {
            _handledCallSequence = _shopStatus.IncomingCallSequence;
            return StepOutcome.Next;
        }

        return StepOutcome.Stay;
    }

    protected override StepOutcome OnGreetCallerTick(StepContext context) =>
        Dwell(context);

    protected override StepOutcome OnPromptPizzaTick(StepContext context) =>
        _shopStatus.SimulateTimeout ? StepOutcome.Stay : Dwell(context);

    protected override string EvaluateMorePizza(DecisionContext context) =>
        _shopStatus.MorePizza ? MorePizzaPorts.True : MorePizzaPorts.False;

    protected override StateMachineInstance CreateCollectAddressSubMachine(NodeDefinition node) =>
        new AddressVerificationMachine(_shopStatus, _timeProvider);

    protected override StepOutcome OnVerifyOrderTick(StepContext context) =>
        Dwell(context);

    protected override string EvaluateOrderConfirmed(DecisionContext context) =>
        _shopStatus.ConfirmOrder ? OrderConfirmedPorts.True : OrderConfirmedPorts.False;

    protected override StepOutcome OnSaveOrderTick(StepContext context)
    {
        if (!_shopStatus.DwellElapsed(context))
            return StepOutcome.Stay;

        if (!_kitchenStatus.IsOvenReady)
            return StepOutcome.Stay;

        var nextOrder = _orderInterlock.OrdersSaved + 1;
        if (!_kitchenHandshake.TryRequest(new BakeOrderCommand(nextOrder), out var requestId))
            return StepOutcome.Stay;

        _activeBakeRequestId = requestId;
        _orderInterlock.OrdersSaved = nextOrder;
        return StepOutcome.Next;
    }

    protected override StepOutcome OnThanksGoodbyeTick(StepContext context)
    {
        if (!_shopStatus.DwellElapsed(context))
            return StepOutcome.Stay;

        if (_activeBakeRequestId != 0)
        {
            if (!_kitchenHandshake.TryTakeResult(_activeBakeRequestId, out _))
                return StepOutcome.Stay;

            _activeBakeRequestId = 0;
        }

        return StepOutcome.Next;
    }

    protected override StepOutcome OnCancelOrderTick(StepContext context) =>
        Dwell(context);

    protected override StepOutcome OnGoodbyeNoOrderTick(StepContext context) =>
        Dwell(context);

    private StepOutcome Dwell(StepContext context) =>
        _shopStatus.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;
}
