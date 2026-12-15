using StateMachine.Core;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.Machines;

public sealed class SpindleStationMachine
{
    private readonly IWaferDicingControlStatus _control;
    private readonly SpindleInterlock _interlock;
    private readonly IHandshakeResponder<DiceCommand, DiceResult> _diceHandshake;

    private long _activeRequestId;
    private int _activeSlotIndex = -1;
    private bool _bladeReplacedForPiece;
    private bool _coolantFaultInjected;
    private bool _stopRequested;

    public SpindleStationMachine(
        IWaferDicingControlStatus control,
        SpindleInterlock interlock,
        IHandshakeResponder<DiceCommand, DiceResult> diceHandshake)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(interlock);
        ArgumentNullException.ThrowIfNull(diceHandshake);

        _control = control;
        _interlock = interlock;
        _diceHandshake = diceHandshake;
    }

    public void InjectCoolantFault()
    {
        _interlock.IsCoolantFlowOk = false;
        _coolantFaultInjected = true;
    }

    public void RequestStop() => _stopRequested = true;

    internal void ResetRuntimeState()
    {
        _activeRequestId = 0;
        _activeSlotIndex = -1;
        _bladeReplacedForPiece = false;
        _coolantFaultInjected = false;
        _stopRequested = false;
        _interlock.IsSpindleReady = false;
        _interlock.IsCoolantFlowOk = true;
        _interlock.SimulatedRpm = 0;
        _interlock.ActiveChannel = 0;
        _interlock.BladeStatus = BladeStatus.Unknown;
        _interlock.BladeReplacementsCount = 0;
    }

    public StateMachineDefinition BuildDefinition() => BuildBuilder().BuildDefinition();

    public StateMachineInstance BuildInstance(TimeProvider? timeProvider = null) =>
        BuildBuilder().BuildInstance(timeProvider);

    private StateMachineBuilder BuildBuilder()
    {
        var builder = new StateMachineBuilder("SpindleStation");
        builder
            .Start("Start", "Start")
            .Step("WaitDiceRequest", title: "Wait Dice Request", onEnter: EnterStandby, onTick: WaitDiceRequest)
            .Step("SpindleSpinUp", title: "Spindle Spin Up / Coolant Interlock", onTick: SpinUp)
            .Step("MeasureBladeHeight", title: "Measure Blade Height", onEnter: BeginMeasure, onTick: CoolantGuardedDwell)
            .Decision("EvaluateBlade", EvaluateBlade, title: "Evaluate Blade Condition")
            .Step("ReplaceBlade", title: "Replace Blade", onTick: ReplaceBlade)
            .Step("DiceChannel1", title: "Dice Channel 1", onEnter: BeginDiceCh1, onTick: CoolantGuardedDwell)
            .Step("RotateWafer90", title: "Rotate Wafer 90", onTick: CoolantGuardedDwell)
            .Step("DiceChannel2", title: "Dice Channel 2", onEnter: BeginDiceCh2, onTick: CoolantGuardedDwell)
            .Step("CompleteDice", title: "Complete Dice Handshake", onTick: CompleteDice)
            .Link("LoopWait", "WaitDiceRequest", "Serve next dice command")
            .Stop("StopDone", "Done")
            .Transition("Start", "WaitDiceRequest")
            .Transition("WaitDiceRequest", "SpindleSpinUp")
            .Transition("WaitDiceRequest", "StopDone", "Stop")
            .Transition("SpindleSpinUp", "MeasureBladeHeight")
            .Transition("MeasureBladeHeight", "EvaluateBlade")
            .Transition("EvaluateBlade", "ReplaceBlade", "Replace")
            .Transition("EvaluateBlade", "DiceChannel1", "Proceed")
            .Transition("ReplaceBlade", "MeasureBladeHeight", "Re-measure")
            .Transition("DiceChannel1", "RotateWafer90")
            .Transition("RotateWafer90", "DiceChannel2")
            .Transition("DiceChannel2", "CompleteDice")
            .Transition("CompleteDice", "LoopWait");
        return builder;
    }

    private void EnterStandby(StepContext context)
    {
        _interlock.IsSpindleReady = false;
        _interlock.SimulatedRpm = 0;
        _interlock.ActiveChannel = 0;
    }

    private StepOutcome WaitDiceRequest(StepContext context)
    {
        if (_coolantFaultInjected)
            return CoolantFault();

        if (_stopRequested)
            return StepOutcome.To("Stop");

        if (_diceHandshake.TryAccept(out var requestId, out var command))
        {
            if (command.SlotIndex < 0)
            {
                _diceHandshake.Fail(requestId, $"SlotIndex {command.SlotIndex} 不合法。");
                return StepOutcome.Stay;
            }

            _activeRequestId = requestId;
            _activeSlotIndex = command.SlotIndex;
            _bladeReplacedForPiece = false;
            return StepOutcome.Next;
        }

        return StepOutcome.Stay;
    }

    private StepOutcome SpinUp(StepContext context)
    {
        if (!_interlock.IsCoolantFlowOk)
            return CoolantFault();

        if (!_control.DwellElapsed(context))
            return StepOutcome.Stay;

        _interlock.SimulatedRpm = DicingRecipe.Default.SimulatedRpm;
        _interlock.IsSpindleReady = true;
        return StepOutcome.Next;
    }

    private void BeginMeasure(StepContext context) =>
        _interlock.BladeStatus = NeedsBladeReplacement() ? BladeStatus.Worn : BladeStatus.Normal;

    private string EvaluateBlade(DecisionContext context) =>
        NeedsBladeReplacement() ? "Replace" : "Proceed";

    private StepOutcome ReplaceBlade(StepContext context)
    {
        if (!_interlock.IsCoolantFlowOk)
            return CoolantFault();

        if (!_control.DwellElapsed(context))
            return StepOutcome.Stay;

        _bladeReplacedForPiece = true;
        _interlock.BladeReplacementsCount++;
        _interlock.BladeStatus = BladeStatus.Normal;
        return StepOutcome.To("Re-measure");
    }

    private void BeginDiceCh1(StepContext context) => _interlock.ActiveChannel = 1;

    private void BeginDiceCh2(StepContext context) => _interlock.ActiveChannel = 2;

    private StepOutcome CoolantGuardedDwell(StepContext context)
    {
        if (!_interlock.IsCoolantFlowOk)
            return CoolantFault();

        return _control.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;
    }

    private StepOutcome CompleteDice(StepContext context)
    {
        var receipt = $"Diced slot {_activeSlotIndex} CH1+CH2 at {DicingRecipe.Default.SimulatedRpm} rpm";
        _diceHandshake.Complete(_activeRequestId, new DiceResult(_activeSlotIndex, receipt));
        _interlock.ActiveChannel = 0;
        _activeRequestId = 0;
        _activeSlotIndex = -1;
        return StepOutcome.Next;
    }

    private bool NeedsBladeReplacement() =>
        _control.BladeCheckMode == SimulatedBladeCheckMode.ReplaceRequired && !_bladeReplacedForPiece;

    private StepOutcome CoolantFault()
    {
        if (_activeRequestId != 0 && _diceHandshake.State == HandshakeState.Busy)
            _diceHandshake.Fail(_activeRequestId, "COOLANT_LOSS 中止切割。");

        _activeRequestId = 0;
        _activeSlotIndex = -1;
        _interlock.IsSpindleReady = false;
        _interlock.SimulatedRpm = 0;
        _interlock.ActiveChannel = 0;
        return StepOutcome.Fault("COOLANT_LOSS", "冷卻水流量異常，主軸切割中止。");
    }
}
