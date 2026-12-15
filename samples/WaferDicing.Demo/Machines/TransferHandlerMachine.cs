using StateMachine.Core;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.Machines;

public sealed class TransferHandlerMachine
{
    private const int MaxHandOffWaitMs = 5_000;

    private readonly IWaferDicingControlStatus _control;
    private readonly TransferHandlerInterlock _airBlow;
    private readonly ChuckInterlock _chuck;
    private readonly IResourceResponder<TransferRequest, TransferResult> _transport;
    private readonly IHandshakeRequester<SlotPositionCommand, SlotPositionResult> _positionRequester;
    private readonly CassetteStationMachine _cassette;
    private readonly IWashStationReceiver _washReceiver;

    private long _activeRequestId;
    private TransferKind _activeKind;
    private int _activeSlotIndex = -1;
    private long _positionRequestId;
    private string? _failureReason;
    private bool _stopRequested;

    public TransferHandlerMachine(
        IWaferDicingControlStatus control,
        TransferHandlerInterlock airBlow,
        ChuckInterlock chuck,
        IResourceResponder<TransferRequest, TransferResult> transport,
        IHandshakeRequester<SlotPositionCommand, SlotPositionResult> positionRequester,
        CassetteStationMachine cassette,
        IWashStationReceiver washReceiver)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(airBlow);
        ArgumentNullException.ThrowIfNull(chuck);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(positionRequester);
        ArgumentNullException.ThrowIfNull(cassette);
        ArgumentNullException.ThrowIfNull(washReceiver);

        _control = control;
        _airBlow = airBlow;
        _chuck = chuck;
        _transport = transport;
        _positionRequester = positionRequester;
        _cassette = cassette;
        _washReceiver = washReceiver;
    }

    public bool IsBusy => _activeRequestId != 0;

    public void RequestStop() => _stopRequested = true;

    internal void ResetRuntimeState()
    {
        _activeRequestId = 0;
        _activeKind = default;
        _activeSlotIndex = -1;
        _positionRequestId = 0;
        _failureReason = null;
        _stopRequested = false;
        _airBlow.IsAirBlowActive = false;
        _chuck.HasWafer = false;
        _chuck.SourceSlotIndex = null;
        _chuck.IsVacuumLocked = false;
    }

    public StateMachineDefinition BuildDefinition() => BuildBuilder().BuildDefinition();

    public StateMachineInstance BuildInstance(TimeProvider? timeProvider = null) =>
        BuildBuilder().BuildInstance(timeProvider);

    private StateMachineBuilder BuildBuilder()
    {
        var builder = new StateMachineBuilder("TransferHandler");
        builder
            .Start("Start", "Start")
            .Step("WaitTransferRequest", title: "Wait Transfer Request", onTick: WaitTransferRequest)
            .Decision("DispatchTransfer", DispatchTransfer, title: "Dispatch Transfer Kind")
            .Step("PositionCassetteZ", title: "Position Cassette Z-Axis", onEnter: BeginPosition, onTick: PositionCassetteZ)
            .Decision("RouteAfterPosition", RouteAfterPosition, title: "Route After Z Positioning")
            .Step("MarkSlotInProcess", title: "Mark Slot In-Process", onTick: MarkSlotInProcess)
            .Step("PlaceOnChuck", title: "Place Wafer On Chuck / Lock Vacuum", onTick: PlaceOnChuck)
            .Step("ReleaseChuckVacuum", title: "Release Chuck Vacuum", onTick: ReleaseChuckVacuum)
            .Decision("RouteAfterRelease", RouteAfterRelease, title: "Route After Vacuum Release")
            .Step("AirBlowPreClean", title: "Air Blow Pre-Clean", onEnter: BeginAirBlow, onExit: EndAirBlow, onTick: DwellStep)
            .Step("HandOffToWash", title: "Hand Off To Wash Station", onTick: HandOffToWash)
            .Step("MarkSlotCompleted", title: "Mark Slot Completed", onTick: MarkSlotCompleted)
            .Step("MarkSlotRejected", title: "Mark Slot Rejected", onTick: MarkSlotRejected)
            .Step("FinishTransfer", title: "Finish Transfer", onTick: FinishTransfer)
            .Step("AbortTransfer", title: "Abort Transfer", onTick: AbortTransfer)
            .Link("LoopRequest", "WaitTransferRequest", "Serve next transfer request")
            .Stop("StopDone", "Done")
            .Transition("Start", "WaitTransferRequest")
            .Transition("WaitTransferRequest", "DispatchTransfer")
            .Transition("WaitTransferRequest", "StopDone", "Stop")
            .Transition("DispatchTransfer", "PositionCassetteZ", "CassetteToChuck")
            .Transition("DispatchTransfer", "ReleaseChuckVacuum", "ChuckToWash")
            .Transition("DispatchTransfer", "PositionCassetteZ", "WashToCassette")
            .Transition("DispatchTransfer", "ReleaseChuckVacuum", "ChuckToCassetteReject")
            .Transition("PositionCassetteZ", "RouteAfterPosition")
            .Transition("PositionCassetteZ", "AbortTransfer", "Failed")
            .Transition("RouteAfterPosition", "MarkSlotInProcess", "ToChuck")
            .Transition("RouteAfterPosition", "MarkSlotCompleted", "ToCassette")
            .Transition("RouteAfterPosition", "MarkSlotRejected", "ToReject")
            .Transition("MarkSlotInProcess", "PlaceOnChuck")
            .Transition("MarkSlotInProcess", "AbortTransfer", "Failed")
            .Transition("PlaceOnChuck", "FinishTransfer")
            .Transition("ReleaseChuckVacuum", "RouteAfterRelease")
            .Transition("RouteAfterRelease", "AirBlowPreClean", "ToWash")
            .Transition("RouteAfterRelease", "PositionCassetteZ", "ToReject")
            .Transition("AirBlowPreClean", "HandOffToWash")
            .Transition("HandOffToWash", "FinishTransfer")
            .Transition("HandOffToWash", "AbortTransfer", "Failed")
            .Transition("MarkSlotCompleted", "FinishTransfer")
            .Transition("MarkSlotCompleted", "AbortTransfer", "Failed")
            .Transition("MarkSlotRejected", "FinishTransfer")
            .Transition("MarkSlotRejected", "AbortTransfer", "Failed")
            .Transition("FinishTransfer", "LoopRequest")
            .Transition("AbortTransfer", "LoopRequest");
        return builder;
    }

    private StepOutcome WaitTransferRequest(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To("Stop");

        if (!_transport.TryAccept(out var requestId, out _, out var request))
            return StepOutcome.Stay;

        if (request.SlotIndex < 0 || request.SlotIndex >= _cassette.SlotCount)
        {
            _transport.Fail(requestId, $"SlotIndex {request.SlotIndex} 超出 Slot 範圍。");
            return StepOutcome.Stay;
        }

        if (request.Kind is TransferKind.ChuckToWash or TransferKind.ChuckToCassetteReject && !_chuck.HasWafer)
        {
            _transport.Fail(requestId, "Chuck 上沒有晶圓，無法執行搬運。");
            return StepOutcome.Stay;
        }

        if (request.Kind == TransferKind.CassetteToChuck && _chuck.HasWafer)
        {
            _transport.Fail(requestId, "Chuck 已持有晶圓，無法執行 CassetteToChuck。");
            return StepOutcome.Stay;
        }

        _activeRequestId = requestId;
        _activeKind = request.Kind;
        _activeSlotIndex = request.SlotIndex;
        return StepOutcome.Next;
    }

    private string DispatchTransfer(DecisionContext context) => _activeKind switch
    {
        TransferKind.CassetteToChuck => "CassetteToChuck",
        TransferKind.ChuckToWash => "ChuckToWash",
        TransferKind.WashToCassette => "WashToCassette",
        _ => "ChuckToCassetteReject",
    };

    private void BeginPosition(StepContext context) => _positionRequestId = 0;

    private StepOutcome PositionCassetteZ(StepContext context)
    {
        if (_positionRequestId == 0)
        {
            if (!_positionRequester.TryRequest(new SlotPositionCommand(_activeSlotIndex), out var requestId))
                return StepOutcome.Stay;

            _positionRequestId = requestId;
            return StepOutcome.Stay;
        }

        if (!_positionRequester.TryTakeResult(_positionRequestId, out var outcome))
            return StepOutcome.Stay;

        _positionRequestId = 0;
        if (!outcome.IsSuccess)
        {
            _failureReason = outcome.Error ?? "Cassette Z 軸定位失敗。";
            return StepOutcome.To("Failed");
        }

        return StepOutcome.Next;
    }

    private string RouteAfterPosition(DecisionContext context) => _activeKind switch
    {
        TransferKind.CassetteToChuck => "ToChuck",
        TransferKind.WashToCassette => "ToCassette",
        _ => "ToReject",
    };

    private StepOutcome MarkSlotInProcess(StepContext context)
    {
        if (!_cassette.MarkSlotInProcess(_activeSlotIndex))
        {
            _failureReason = $"Slot {_activeSlotIndex} 不是 Unprocessed，無法標記 InProcess。";
            return StepOutcome.To("Failed");
        }

        return StepOutcome.Next;
    }

    private StepOutcome PlaceOnChuck(StepContext context)
    {
        if (!_control.DwellElapsed(context))
            return StepOutcome.Stay;

        _chuck.HasWafer = true;
        _chuck.SourceSlotIndex = _activeSlotIndex;
        _chuck.IsVacuumLocked = true;
        return StepOutcome.Next;
    }

    private StepOutcome ReleaseChuckVacuum(StepContext context)
    {
        _chuck.IsVacuumLocked = false;
        return StepOutcome.Next;
    }

    private string RouteAfterRelease(DecisionContext context) =>
        _activeKind == TransferKind.ChuckToWash ? "ToWash" : "ToReject";

    private void BeginAirBlow(StepContext context) => _airBlow.IsAirBlowActive = true;

    private void EndAirBlow(StepContext context) => _airBlow.IsAirBlowActive = false;

    private StepOutcome DwellStep(StepContext context) =>
        _control.DwellElapsed(context) ? StepOutcome.Next : StepOutcome.Stay;

    private StepOutcome HandOffToWash(StepContext context)
    {
        if (_washReceiver.AcceptWafer(_activeSlotIndex))
        {
            _chuck.HasWafer = false;
            _chuck.SourceSlotIndex = null;
            return StepOutcome.Next;
        }

        if (context.StepElapsed >= TimeSpan.FromMilliseconds(MaxHandOffWaitMs))
        {
            _failureReason = "Wash Station 無法接收晶圓。";
            return StepOutcome.To("Failed");
        }

        return StepOutcome.Stay;
    }

    private StepOutcome MarkSlotCompleted(StepContext context)
    {
        if (!_cassette.MarkSlotCompleted(_activeSlotIndex))
        {
            _failureReason = $"Slot {_activeSlotIndex} 不是 InProcess，無法標記 Completed。";
            return StepOutcome.To("Failed");
        }

        return StepOutcome.Next;
    }

    private StepOutcome MarkSlotRejected(StepContext context)
    {
        if (!_cassette.MarkSlotRejected(_activeSlotIndex))
        {
            _failureReason = $"Slot {_activeSlotIndex} 不是 InProcess，無法標記 Rejected。";
            return StepOutcome.To("Failed");
        }

        _chuck.HasWafer = false;
        _chuck.SourceSlotIndex = null;
        return StepOutcome.Next;
    }

    private StepOutcome FinishTransfer(StepContext context)
    {
        var receipt = $"Transfer {_activeKind} slot {_activeSlotIndex} completed";
        _transport.Complete(_activeRequestId, new TransferResult(receipt));
        ClearActive();
        return StepOutcome.Next;
    }

    private StepOutcome AbortTransfer(StepContext context)
    {
        _transport.Fail(_activeRequestId, _failureReason ?? "搬運請求失敗。");
        _failureReason = null;
        ClearActive();
        return StepOutcome.Next;
    }

    private void ClearActive()
    {
        _activeRequestId = 0;
        _activeKind = default;
        _activeSlotIndex = -1;
    }
}
