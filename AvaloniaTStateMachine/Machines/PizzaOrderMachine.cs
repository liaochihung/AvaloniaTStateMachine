using AvaloniaTStateMachine.Simulation;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Machines;

public sealed class PizzaOrderMachine : PizzaOrderMachineBase
{
    private readonly PizzaShopContext _context;
    private readonly TimeProvider? _timeProvider;

    public PizzaOrderMachine(
        PizzaShopContext context,
        TimeProvider? timeProvider = null,
        ISubMachineResolver? resolver = null)
        : base(timeProvider: timeProvider, subMachineResolver: resolver)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    protected override StepOutcome OnInitializeTick(StepContext context) =>
        Dwell(context);

    protected override StepOutcome OnWaitForCallTick(StepContext context)
    {
        if (_context.ShutdownRequested)
            return StepOutcome.To(PizzaOrderMachineBase.WaitForCallPorts.Shutdown);

        return _context.TryConsumeCall() ? StepOutcome.Next : StepOutcome.Stay;
    }

    protected override StepOutcome OnGreetCallerTick(StepContext context) =>
        Dwell(context);

    protected override StepOutcome OnPromptPizzaTick(StepContext context) =>
        _context.SimulateTimeout ? StepOutcome.Stay : Dwell(context);

    protected override string EvaluateMorePizza(DecisionContext context) =>
        _context.MorePizza ? MorePizzaPorts.True : MorePizzaPorts.False;

    protected override StateMachineInstance CreateCollectAddressSubMachine(NodeDefinition node) =>
        new AddressVerificationMachine(_context, _timeProvider);

    protected override StepOutcome OnVerifyOrderTick(StepContext context) =>
        Dwell(context);

    protected override string EvaluateOrderConfirmed(DecisionContext context) =>
        _context.ConfirmOrder ? OrderConfirmedPorts.True : OrderConfirmedPorts.False;

    protected override StepOutcome OnSaveOrderTick(StepContext context)
    {
        if (!_context.DwellElapsed(context))
            return StepOutcome.Stay;

        _context.SaveOrder();
        return StepOutcome.Next;
    }

    protected override StepOutcome OnThanksGoodbyeTick(StepContext context)
    {
        if (!_context.DwellElapsed(context))
            return StepOutcome.Stay;

        _ = _context.TryRecordKitchenReceipt(out _);
        return StepOutcome.Next;
    }

    protected override StepOutcome OnCancelOrderTick(StepContext context) =>
        Dwell(context);

    protected override StepOutcome OnGoodbyeNoOrderTick(StepContext context) =>
        Dwell(context);

    private StepOutcome Dwell(StepContext context) =>
        _context.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;
}