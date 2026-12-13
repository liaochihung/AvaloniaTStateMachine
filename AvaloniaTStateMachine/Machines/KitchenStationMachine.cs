using AvaloniaTStateMachine.Simulation;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Machines;

/// <summary>
/// 獨立並跑的廚房站：純 C# StateMachineBuilder Fluent API 示範，
/// 以 KitchenInterlock 發布唯讀許可並透過 IHandshakeResponder 與 PizzaOrder 交接訂單。
/// </summary>
public sealed class KitchenStationMachine
{
    private readonly IShopControlStatus _shopStatus;
    private readonly KitchenInterlock _kitchenInterlock;
    private readonly IHandshakeResponder<BakeOrderCommand, BakeOrderResult> _kitchenHandshake;
    private long _activeRequestId;
    private BakeOrderCommand _activeCommand;

    public KitchenStationMachine(
        IShopControlStatus shopStatus,
        KitchenInterlock kitchenInterlock,
        IHandshakeResponder<BakeOrderCommand, BakeOrderResult> kitchenHandshake)
    {
        ArgumentNullException.ThrowIfNull(shopStatus);
        ArgumentNullException.ThrowIfNull(kitchenInterlock);
        ArgumentNullException.ThrowIfNull(kitchenHandshake);

        _shopStatus = shopStatus;
        _kitchenInterlock = kitchenInterlock;
        _kitchenHandshake = kitchenHandshake;
    }

    internal void ResetRuntimeState()
    {
        _activeRequestId = 0;
        _activeCommand = default;
    }

    public StateMachineDefinition BuildDefinition() => BuildBuilder().BuildDefinition();

    public StateMachineInstance BuildInstance(TimeProvider? timeProvider = null) =>
        BuildBuilder().BuildInstance(timeProvider);

    private StateMachineBuilder BuildBuilder()
    {
        var builder = new StateMachineBuilder("KitchenStation");
        builder
            .Start("Start", "Start")
            .Step(
                "WaitOrder",
                title: "Wait for Order",
                onEnter: _ => _kitchenInterlock.IsOvenReady = true,
                onTick: WaitOrder,
                onExit: _ => _kitchenInterlock.IsOvenReady = false)
            .Step("BakePizza", title: "Bake Pizza", onTick: BakePizza)
            .Step("OrderReady", title: "Order Ready", onTick: OrderReady)
            .Link("LoopWait", "WaitOrder", "Loop back")
            .Stop("StopDone", "Done")
            .Transition("Start", "WaitOrder")
            .Transition("WaitOrder", "BakePizza")
            .Transition("WaitOrder", "StopDone", "Shutdown")
            .Transition("BakePizza", "OrderReady")
            .Transition("OrderReady", "LoopWait");
        return builder;
    }

    private StepOutcome WaitOrder(StepContext context)
    {
        if (_shopStatus.IsShutdownRequested)
            return StepOutcome.To("Shutdown");

        if (_shopStatus.KitchenFaultRequested)
            return StepOutcome.Fault("OVEN_OVERHEAT", "Kitchen oven over-temperature fault detected.");

        if (_kitchenHandshake.TryAccept(out var requestId, out var command))
        {
            _activeRequestId = requestId;
            _activeCommand = command;
            return StepOutcome.Next;
        }

        return StepOutcome.Stay;
    }

    private StepOutcome BakePizza(StepContext context)
    {
        if (_shopStatus.KitchenFaultRequested)
            return StepOutcome.Fault("OVEN_OVERHEAT", "Kitchen oven over-temperature fault detected.");

        return _shopStatus.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;
    }

    private StepOutcome OrderReady(StepContext context)
    {
        if (!_shopStatus.DwellElapsed(context))
            return StepOutcome.Stay;

        var bakedCount = ++_kitchenInterlock.PizzasBaked;
        var receipt = $"Pizza #{bakedCount} baked";
        _kitchenInterlock.LastBakedReceipt = receipt;
        _kitchenHandshake.Complete(_activeRequestId, new BakeOrderResult(_activeCommand.OrderNumber, receipt));
        _activeRequestId = 0;
        return StepOutcome.Next;
    }
}
