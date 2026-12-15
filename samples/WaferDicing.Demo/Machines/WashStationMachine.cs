using StateMachine.Core;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.Machines;

public interface IWashStationReceiver
{
    bool AcceptWafer(int slotIndex);
}

public sealed class WashStationMachine : IWashStationReceiver
{
    private readonly IWaferDicingControlStatus _control;
    private readonly WashStationInterlock _interlock;
    private readonly IResourceRequester<TransferRequest, TransferResult> _transferRequester;

    private int? _incomingSlotIndex;
    private int _activeSlotIndex;
    private long _returnRequestId;
    private bool _stopRequested;

    public WashStationMachine(
        IWaferDicingControlStatus control,
        WashStationInterlock interlock,
        IResourceRequester<TransferRequest, TransferResult> transferRequester)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(interlock);
        ArgumentNullException.ThrowIfNull(transferRequester);

        _control = control;
        _interlock = interlock;
        _transferRequester = transferRequester;
    }

    public bool AcceptWafer(int slotIndex)
    {
        if (slotIndex < 0 || _incomingSlotIndex.HasValue || _interlock.Phase != WashPhase.Idle)
            return false;

        _incomingSlotIndex = slotIndex;
        return true;
    }

    public void RequestStop() => _stopRequested = true;

    internal void ResetRuntimeState()
    {
        _incomingSlotIndex = null;
        _activeSlotIndex = 0;
        _returnRequestId = 0;
        _stopRequested = false;
        _interlock.IsReadyForWafer = true;
        _interlock.CurrentSlotIndex = null;
        _interlock.Phase = WashPhase.Idle;
    }

    public StateMachineDefinition BuildDefinition() => BuildBuilder().BuildDefinition();

    public StateMachineInstance BuildInstance(TimeProvider? timeProvider = null) =>
        BuildBuilder().BuildInstance(timeProvider);

    private StateMachineBuilder BuildBuilder()
    {
        var builder = new StateMachineBuilder("WashStation");
        builder
            .Start("Start", "Start")
            .Step("WaitWafer", title: "Wait Wafer Arrival", onEnter: ReleaseStation, onTick: WaitWafer)
            .Step("WashWafer", title: "Wash Wafer", onEnter: BeginWash, onTick: DwellStep)
            .Step("SpinDry", title: "Spin Dry", onEnter: BeginSpinDry, onTick: DwellStep)
            .Step("RequestReturn", title: "Request Return To Cassette", onEnter: BeginReturn, onTick: RequestReturn)
            .Step("WaferReturned", title: "Wafer Returned", onEnter: ReleaseStation, onTick: _ => StepOutcome.Next)
            .Link("LoopWait", "WaitWafer", "Ready for next wafer")
            .Stop("StopDone", "Done")
            .Transition("Start", "WaitWafer")
            .Transition("WaitWafer", "WashWafer")
            .Transition("WaitWafer", "StopDone", "Stop")
            .Transition("WashWafer", "SpinDry")
            .Transition("SpinDry", "RequestReturn")
            .Transition("RequestReturn", "WaferReturned")
            .Transition("WaferReturned", "LoopWait");
        return builder;
    }

    private void ReleaseStation(StepContext context)
    {
        _interlock.IsReadyForWafer = true;
        _interlock.CurrentSlotIndex = null;
        _interlock.Phase = WashPhase.Idle;
    }

    private StepOutcome WaitWafer(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To("Stop");

        if (_incomingSlotIndex is int slotIndex)
        {
            _activeSlotIndex = slotIndex;
            _incomingSlotIndex = null;
            return StepOutcome.Next;
        }

        return StepOutcome.Stay;
    }

    private void BeginWash(StepContext context)
    {
        _interlock.IsReadyForWafer = false;
        _interlock.CurrentSlotIndex = _activeSlotIndex;
        _interlock.Phase = WashPhase.Washing;
    }

    private StepOutcome DwellStep(StepContext context) =>
        _control.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;

    private void BeginSpinDry(StepContext context) => _interlock.Phase = WashPhase.SpinDrying;

    private void BeginReturn(StepContext context)
    {
        _interlock.Phase = WashPhase.WaitingReturn;
        _returnRequestId = 0;
    }

    private StepOutcome RequestReturn(StepContext context)
    {
        if (_returnRequestId == 0)
        {
            if (!_transferRequester.TryRequest(new TransferRequest(TransferKind.WashToCassette, _activeSlotIndex), out var requestId))
                return StepOutcome.Stay;

            _returnRequestId = requestId;
            return StepOutcome.Stay;
        }

        if (!_transferRequester.TryTakeResult(_returnRequestId, out var outcome))
            return StepOutcome.Stay;

        _returnRequestId = 0;
        return outcome.IsSuccess
            ? StepOutcome.Next
            : StepOutcome.Fault("WASH_RETURN_FAILED", outcome.Error ?? "WashToCassette 搬運請求失敗。");
    }
}
