using AvaloniaTStateMachine.Simulation;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Machines;

/// <summary>
/// 獨立並跑的廚房站：純 C# StateMachineBuilder Fluent API 示範，
/// 與 PizzaOrder 透過共享 PizzaShopContext 的無鎖佇列互鎖。
/// </summary>
public sealed class KitchenStationMachine
{
    private readonly PizzaShopContext _context;

    public KitchenStationMachine(PizzaShopContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public StateMachineDefinition BuildDefinition() => BuildBuilder().BuildDefinition();

    public StateMachineInstance BuildInstance(TimeProvider? timeProvider = null) =>
        BuildBuilder().BuildInstance(timeProvider);

    private StateMachineBuilder BuildBuilder()
    {
        var builder = new StateMachineBuilder("KitchenStation");
        builder
            .Start("Start", "Start")
            .Step("WaitOrder", title: "Wait for Order", onTick: WaitOrder)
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
        if (_context.ShutdownRequested)
            return StepOutcome.To("Shutdown");

        return _context.TryDequeueBakeOrder() ? StepOutcome.Next : StepOutcome.Stay;
    }

    private StepOutcome BakePizza(StepContext context) =>
        _context.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;

    private StepOutcome OrderReady(StepContext context)
    {
        if (!_context.DwellElapsed(context))
            return StepOutcome.Stay;

        _context.MarkBaked();
        return StepOutcome.Next;
    }
}