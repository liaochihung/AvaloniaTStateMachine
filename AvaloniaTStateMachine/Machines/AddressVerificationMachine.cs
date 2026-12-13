using AvaloniaTStateMachine.Simulation;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Machines;

public sealed class AddressVerificationMachine : AddressVerificationMachineBase
{
    private const int MaxRetries = 2;

    private readonly IShopControlStatus _shopStatus;
    private int _retries;

    public AddressVerificationMachine(IShopControlStatus shopStatus, TimeProvider? timeProvider = null)
        : base(timeProvider: timeProvider)
    {
        ArgumentNullException.ThrowIfNull(shopStatus);
        _shopStatus = shopStatus;
    }

    protected override StepOutcome OnGetStreetTick(StepContext context) => Dwell(context);

    protected override string EvaluateStreetValid(DecisionContext context) =>
        _shopStatus.AddressValid ? StreetValidPorts.True : StreetValidPorts.False;

    protected override StepOutcome OnGetNumberTick(StepContext context) => Dwell(context);

    protected override string EvaluateNumberValid(DecisionContext context) =>
        _shopStatus.AddressValid ? NumberValidPorts.True : NumberValidPorts.False;

    protected override StepOutcome OnRejectStreetTick(StepContext context)
    {
        _retries++;
        return StepOutcome.Next;
    }

    protected override StepOutcome OnRejectNumberTick(StepContext context)
    {
        _retries++;
        return StepOutcome.Next;
    }

    protected override string EvaluateRetryCheck(DecisionContext context) =>
        _retries < MaxRetries ? RetryCheckPorts.Retry : RetryCheckPorts.Fail;

    private StepOutcome Dwell(StepContext context) =>
        _shopStatus.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;
}
