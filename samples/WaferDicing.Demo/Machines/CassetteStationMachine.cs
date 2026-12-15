using StateMachine.Core;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.Machines;

public interface ICassetteStatus
{
    bool IsCassetteLoaded { get; }
    bool IsCassetteMapped { get; }
    int DetectedWaferCount { get; }
    int ZSlot { get; }
    WaferMap? WaferMap { get; }
    IReadOnlyList<WaferSlotStatus> Slots { get; }
}

public sealed class CassetteInterlock : ICassetteStatus
{
    public bool IsCassetteLoaded { get; set; }
    public bool IsCassetteMapped { get; set; }
    public int DetectedWaferCount { get; set; }
    public int ZSlot { get; set; }
    public WaferMap? WaferMap { get; set; }
    public IReadOnlyList<WaferSlotStatus> Slots { get; set; } = [];
}

public readonly record struct SlotPositionCommand(int SlotIndex);

public readonly record struct SlotPositionResult(int SlotIndex);

public sealed class CassetteStationMachine
{
    public const int DefaultSlotCount = 5;

    private readonly IWaferDicingControlStatus _control;
    private readonly CassetteInterlock _interlock;
    private readonly IHandshakeResponder<SlotPositionCommand, SlotPositionResult> _positionHandshake;
    private readonly WaferSlotStatus[] _slots;

    private bool[]? _pendingOccupancy;
    private bool[]? _mapOccupancy;
    private int _scanCursor;
    private long _activePositionRequestId;
    private int _activePositionSlotIndex = -1;
    private bool _unloadRequested;
    private bool _stopRequested;

    public CassetteStationMachine(
        IWaferDicingControlStatus control,
        CassetteInterlock interlock,
        IHandshakeResponder<SlotPositionCommand, SlotPositionResult> positionHandshake,
        int slotCount = DefaultSlotCount)
    {
        ArgumentNullException.ThrowIfNull(control);
        ArgumentNullException.ThrowIfNull(interlock);
        ArgumentNullException.ThrowIfNull(positionHandshake);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slotCount);

        _control = control;
        _interlock = interlock;
        _positionHandshake = positionHandshake;
        _slots = new WaferSlotStatus[slotCount];
        interlock.Slots = _slots;
    }

    public int SlotCount => _slots.Length;

    public void RequestLoadCassette(bool[]? slotOccupancy = null)
    {
        if (slotOccupancy is not null && slotOccupancy.Length != _slots.Length)
            throw new ArgumentException(
                $"槽位 occupancy 長度 {slotOccupancy.Length} 與 SlotCount {_slots.Length} 不符。",
                nameof(slotOccupancy));

        var occupancy = new bool[_slots.Length];
        if (slotOccupancy is null)
            Array.Fill(occupancy, true);
        else
            Array.Copy(slotOccupancy, occupancy, occupancy.Length);

        _pendingOccupancy = occupancy;
        _unloadRequested = false;
        _stopRequested = false;
    }

    public bool RequestUnloadCassette()
    {
        if (!_interlock.IsCassetteLoaded || HasInProcessSlot())
            return false;

        _pendingOccupancy = null;
        _unloadRequested = true;
        return true;
    }

    public void RequestStop() => _stopRequested = true;

    public bool TryGetNextUnprocessedSlot(out int slotIndex)
    {
        if (_interlock.IsCassetteMapped)
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                if (_slots[i] == WaferSlotStatus.Unprocessed)
                {
                    slotIndex = i;
                    return true;
                }
            }
        }

        slotIndex = -1;
        return false;
    }

    public bool MarkSlotInProcess(int slotIndex) =>
        TryMarkSlot(slotIndex, WaferSlotStatus.Unprocessed, WaferSlotStatus.InProcess);

    public bool MarkSlotCompleted(int slotIndex) =>
        TryMarkSlot(slotIndex, WaferSlotStatus.InProcess, WaferSlotStatus.Completed);

    public bool MarkSlotRejected(int slotIndex) =>
        TryMarkSlot(slotIndex, WaferSlotStatus.InProcess, WaferSlotStatus.Rejected);

    internal void ResetRuntimeState()
    {
        _pendingOccupancy = null;
        _mapOccupancy = null;
        _scanCursor = 0;
        _activePositionRequestId = 0;
        _activePositionSlotIndex = -1;
        _unloadRequested = false;
        _stopRequested = false;
        ClearCassetteState();
    }

    public StateMachineDefinition BuildDefinition() => BuildBuilder().BuildDefinition();

    public StateMachineInstance BuildInstance(TimeProvider? timeProvider = null) =>
        BuildBuilder().BuildInstance(timeProvider);

    private StateMachineBuilder BuildBuilder()
    {
        var builder = new StateMachineBuilder("CassetteStation");
        builder
            .Start("Start", "Start")
            .Step("WaitCassette", title: "Wait Cassette Load", onTick: WaitCassette)
            .Step("ScanSlots", title: "Z-Axis Wafer Mapping Scan", onEnter: BeginMapping, onTick: ScanSlots)
            .Step("WaitSlotRequest", title: "Wait Slot Position Request", onTick: WaitSlotRequest)
            .Step("MoveZ", title: "Position Z-Axis", onTick: MoveZ)
            .Step("ConfirmPosition", title: "Confirm Slot Position", onTick: ConfirmPosition)
            .Link("LoopServe", "WaitSlotRequest", "Serve next request")
            .Stop("StopDone", "Done")
            .Transition("Start", "WaitCassette")
            .Transition("WaitCassette", "ScanSlots", "Loaded")
            .Transition("WaitCassette", "StopDone", "Stop")
            .Transition("ScanSlots", "WaitSlotRequest")
            .Transition("WaitSlotRequest", "MoveZ")
            .Transition("WaitSlotRequest", "ScanSlots", "Loaded")
            .Transition("WaitSlotRequest", "WaitCassette", "Unloaded")
            .Transition("WaitSlotRequest", "StopDone", "Stop")
            .Transition("MoveZ", "ConfirmPosition")
            .Transition("ConfirmPosition", "LoopServe");
        return builder;
    }

    private StepOutcome WaitCassette(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To("Stop");

        return TryBeginLoad() ? StepOutcome.To("Loaded") : StepOutcome.Stay;
    }

    private void BeginMapping(StepContext context)
    {
        Array.Clear(_slots);
        _scanCursor = 0;
        _interlock.IsCassetteLoaded = true;
        _interlock.IsCassetteMapped = false;
        _interlock.DetectedWaferCount = 0;
        _interlock.ZSlot = 0;
        _interlock.WaferMap = null;
    }

    private StepOutcome ScanSlots(StepContext context)
    {
        var occupancy = _mapOccupancy;
        if (occupancy is null)
            return StepOutcome.Fault("MAPPING_STATE_LOST", "Wafer Mapping 掃描缺少槽位 occupancy。");

        if (!SlotScanElapsed(context, _scanCursor))
            return StepOutcome.Stay;

        if (occupancy[_scanCursor])
            _interlock.DetectedWaferCount++;
        _slots[_scanCursor] = occupancy[_scanCursor] ? WaferSlotStatus.Unprocessed : WaferSlotStatus.Empty;

        if (_scanCursor + 1 < _slots.Length)
        {
            _scanCursor++;
            _interlock.ZSlot = _scanCursor;
            return StepOutcome.Stay;
        }

        _interlock.WaferMap = WaferMap.FromOccupancy(occupancy);
        _interlock.IsCassetteMapped = true;
        _mapOccupancy = null;
        return StepOutcome.Next;
    }

    private StepOutcome WaitSlotRequest(StepContext context)
    {
        if (_stopRequested)
            return StepOutcome.To("Stop");

        if (_unloadRequested && !HasInProcessSlot())
        {
            _unloadRequested = false;
            ClearCassetteState();
            return StepOutcome.To("Unloaded");
        }

        if (TryBeginLoad())
            return StepOutcome.To("Loaded");

        if (_positionHandshake.TryAccept(out var requestId, out var command))
        {
            if (command.SlotIndex < 0 || command.SlotIndex >= _slots.Length)
            {
                _positionHandshake.Fail(requestId, $"SlotIndex {command.SlotIndex} 超出 Slot 範圍。");
                return StepOutcome.Stay;
            }

            _activePositionRequestId = requestId;
            _activePositionSlotIndex = command.SlotIndex;
            return StepOutcome.Next;
        }

        return StepOutcome.Stay;
    }

    private StepOutcome MoveZ(StepContext context)
    {
        if (!_control.DwellElapsed(context))
            return StepOutcome.Stay;

        _interlock.ZSlot = _activePositionSlotIndex;
        return StepOutcome.Next;
    }

    private StepOutcome ConfirmPosition(StepContext context)
    {
        _positionHandshake.Complete(_activePositionRequestId, new SlotPositionResult(_activePositionSlotIndex));
        _activePositionRequestId = 0;
        return StepOutcome.Next;
    }

    private bool TryBeginLoad()
    {
        if (_pendingOccupancy is null)
            return false;

        _mapOccupancy = _pendingOccupancy;
        _pendingOccupancy = null;
        return true;
    }

    private bool SlotScanElapsed(StepContext context, int slotIndex) =>
        context.IsStepOnce
        || context.StepElapsed >= TimeSpan.FromMilliseconds((long)(slotIndex + 1) * Math.Max(1, _control.StepDwellMs));

    private bool TryMarkSlot(int slotIndex, WaferSlotStatus requiredStatus, WaferSlotStatus nextStatus)
    {
        if (slotIndex < 0 || slotIndex >= _slots.Length || _slots[slotIndex] != requiredStatus)
            return false;

        _slots[slotIndex] = nextStatus;
        return true;
    }

    private bool HasInProcessSlot()
    {
        foreach (var slot in _slots)
        {
            if (slot == WaferSlotStatus.InProcess)
                return true;
        }

        return false;
    }

    private void ClearCassetteState()
    {
        Array.Clear(_slots);
        _interlock.IsCassetteLoaded = false;
        _interlock.IsCassetteMapped = false;
        _interlock.DetectedWaferCount = 0;
        _interlock.ZSlot = 0;
        _interlock.WaferMap = null;
    }
}
