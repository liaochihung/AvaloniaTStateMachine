using StateMachine.Core;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.Machines;

public sealed class DicingSawMachine : DicingSawMachineBase
{
    private readonly IWaferDicingControlStatus _control;
    private readonly CassetteStationMachine _cassette;
    private readonly ISpindleStatus _spindleStatus;
    private readonly IWashStationStatus _washStatus;
    private readonly IResourceRequester<TransferRequest, TransferResult> _transport;
    private readonly IHandshakeRequester<DiceCommand, DiceResult> _diceHandshake;
    private readonly AsyncResultSlot<AlignmentResult> _alignmentSlot;
    private readonly TimeProvider? _timeProvider;

    private long _activeTransferRequestId;
    private long _activeDiceRequestId;
    private int _activeSlotIndex = -1;
    private int _alignAttemptIndex;
    private bool _stopRequested;

    public DicingSawMachine(
        IWaferDicingControlStatus control,
        CassetteStationMachine cassette,
        ISpindleStatus spindleStatus,
        IWashStationStatus washStatus,
        IResourceRequester<TransferRequest, TransferResult> transport,
        IHandshakeRequester<DiceCommand, DiceResult> diceHandshake,
        AsyncResultSlot<AlignmentResult> alignmentSlot,
        TimeProvider? timeProvider = null,
        ISubMachineResolver? resolver = null)
        : base(timeProvider: timeProvider, subMachineResolver: resolver)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(cassette);
        ArgumentNullException.ThrowIfNull(spindleStatus);
        ArgumentNullException.ThrowIfNull(washStatus);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(diceHandshake);
        ArgumentNullException.ThrowIfNull(alignmentSlot);

        _control = control;
        _cassette = cassette;
        _spindleStatus = spindleStatus;
        _washStatus = washStatus;
        _transport = transport;
        _diceHandshake = diceHandshake;
        _alignmentSlot = alignmentSlot;
        _timeProvider = timeProvider;
    }

    public void RequestStop() => _stopRequested = true;

    internal void ResetRuntimeState()
    {
        _activeTransferRequestId = 0;
        _activeDiceRequestId = 0;
        _activeSlotIndex = -1;
        _alignAttemptIndex = 0;
        _stopRequested = false;
    }

    protected override StepOutcome OnInitCheckTick(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To(InitCheckPorts.Stop);

        return _control.IsHomed
            && _control.IsRecipeLoaded
            && _control.IsSafetyDoorClosed
            && _spindleStatus.IsCoolantFlowOk
            ? StepOutcome.Next
            : StepOutcome.Stay;
    }

    protected override StepOutcome OnWaitMappedCassetteTick(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To(WaitMappedCassettePorts.Stop);

        return _cassette.TryGetNextUnprocessedSlot(out _) ? StepOutcome.Next : StepOutcome.Stay;
    }

    protected override StepOutcome OnRequestLoadToChuckTick(StepContext context)
    {
        if (_stopRequested && _activeTransferRequestId == 0)
            return StepOutcome.To(RequestLoadToChuckPorts.Stop);

        if (_activeTransferRequestId == 0)
        {
            if (!_cassette.TryGetNextUnprocessedSlot(out var slotIndex))
                return StepOutcome.Stay;

            if (!_transport.TryRequest(new TransferRequest(TransferKind.CassetteToChuck, slotIndex), out var requestId))
                return StepOutcome.Stay;

            _activeTransferRequestId = requestId;
            _activeSlotIndex = slotIndex;
            _alignAttemptIndex = 0;
            return StepOutcome.Stay;
        }

        return TakeTransferResult();
    }

    protected override StateMachineInstance CreateAlignWaferSubMachine(NodeDefinition node) =>
        new VisionAlignmentMachine(_control, _alignmentSlot, _alignAttemptIndex, _timeProvider);

    protected override string EvaluateCheckAlignRetry(DecisionContext context)
    {
        if (_alignAttemptIndex >= 1)
            return CheckAlignRetryPorts.Reject;

        _alignAttemptIndex++;
        return CheckAlignRetryPorts.Retry;
    }

    protected override StepOutcome OnAlignmentFaultTick(StepContext context) => StepOutcome.Next;

    protected override StepOutcome OnRequestRejectToCassetteTick(StepContext context)
    {
        if (_activeTransferRequestId == 0)
        {
            if (!_transport.TryRequest(new TransferRequest(TransferKind.ChuckToCassetteReject, _activeSlotIndex), out var requestId))
                return StepOutcome.Stay;

            _activeTransferRequestId = requestId;
            return StepOutcome.Stay;
        }

        return TakeTransferResult();
    }

    protected override StepOutcome OnRequestDiceTick(StepContext context)
    {
        if (_activeDiceRequestId == 0)
        {
            if (!_diceHandshake.TryRequest(new DiceCommand(_activeSlotIndex), out var requestId))
                return StepOutcome.Stay;

            _activeDiceRequestId = requestId;
            return StepOutcome.Stay;
        }

        if (!_diceHandshake.TryTakeResult(_activeDiceRequestId, out var outcome))
            return StepOutcome.Stay;

        _activeDiceRequestId = 0;
        return outcome.IsSuccess
            ? StepOutcome.Next
            : StepOutcome.Fault("DICE_FAILED", outcome.Error ?? "切割請求失敗。");
    }

    protected override StepOutcome OnWaitWashReadyTick(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To(WaitWashReadyPorts.Stop);

        return _washStatus.IsReadyForWafer ? StepOutcome.Next : StepOutcome.Stay;
    }

    protected override StepOutcome OnRequestTransferToWashTick(StepContext context)
    {
        if (_activeTransferRequestId == 0)
        {
            if (!_transport.TryRequest(new TransferRequest(TransferKind.ChuckToWash, _activeSlotIndex), out var requestId))
                return StepOutcome.Stay;

            _activeTransferRequestId = requestId;
            return StepOutcome.Stay;
        }

        return TakeTransferResult();
    }

    protected override string EvaluateCheckNextWafer(DecisionContext context) =>
        _cassette.TryGetNextUnprocessedSlot(out _) ? CheckNextWaferPorts.NextWafer : CheckNextWaferPorts.Idle;

    private StepOutcome TakeTransferResult()
    {
        if (!_transport.TryTakeResult(_activeTransferRequestId, out var outcome))
            return StepOutcome.Stay;

        _activeTransferRequestId = 0;
        return outcome.IsSuccess
            ? StepOutcome.Next
            : StepOutcome.Fault("TRANSFER_FAILED", outcome.Error ?? "搬運請求失敗。");
    }
}
