using System.Collections.Concurrent;
using WaferDicing.Demo.Machines;
using StateMachine.Core;

namespace WaferDicing.Demo.Simulation;

public sealed class WaferDicingSimulation : IDisposable
{
    private const int MaxProductionRecords = 50;

    private readonly TimeProvider _timeProvider;
    private readonly WaferDicingControlInterlock _control = new();
    private readonly CassetteInterlock _cassetteInterlock = new();
    private readonly TransferHandlerInterlock _transferInterlock = new();
    private readonly ChuckInterlock _chuckInterlock = new();
    private readonly SpindleInterlock _spindleInterlock = new();
    private readonly WashStationInterlock _washInterlock = new();
    private readonly ResourceArbiter<TransferRequest, TransferResult> _transport = new();
    private readonly StationHandshake<DiceCommand, DiceResult> _diceHandshake = new();
    private readonly StationHandshake<SlotPositionCommand, SlotPositionResult> _slotPositionHandshake = new();
    private readonly AsyncResultSlot<AlignmentResult> _alignmentSlot = new();
    private readonly ConcurrentQueue<WaferDicingCommand> _commands = new();
    private readonly WaferSlotStatus[] _previousSlots = new WaferSlotStatus[CassetteStationMachine.DefaultSlotCount];
    private readonly DateTimeOffset[] _waferStartTimes = new DateTimeOffset[CassetteStationMachine.DefaultSlotCount];
    private readonly bool[] _waferBladeReplaced = new bool[CassetteStationMachine.DefaultSlotCount];
    private readonly List<WaferProductionRecord> _productionRecords = new();

    private CassetteStationMachine _cassetteHost = null!;
    private TransferHandlerMachine _transferHost = null!;
    private SpindleStationMachine _spindleHost = null!;
    private WashStationMachine _washHost = null!;
    private WaferDicingTelemetrySnapshot _telemetry;
    private int _cassetteNumber;
    private int _totalWafersCompleted;
    private int _totalWafersRejected;
    private TimeSpan? _lastCycleTime;
    private long _previousBladeReplacementsCount;

    public event Action<WaferProductionRecord>? ProductionRecorded;

    public ScanCoordinator Coordinator { get; } = new();
    public WaferDicingMachineResolver Resolver { get; } = new();
    public DicingSawMachine DicingSaw { get; }
    public CassetteStationMachine CassetteStation => _cassetteHost;
    public TransferHandlerMachine TransferHandler => _transferHost;
    public SpindleStationMachine SpindleStation => _spindleHost;
    public WashStationMachine WashStation => _washHost;
    public WaferDicingTelemetrySnapshot CurrentTelemetry => Volatile.Read(ref _telemetry);

    public WaferDicingSimulation(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        var dicingTransport = _transport.CreateRequester("DicingSaw");
        var washTransport = _transport.CreateRequester("WashStation");

        _cassetteHost = new CassetteStationMachine(_control, _cassetteInterlock, _slotPositionHandshake);
        _washHost = new WashStationMachine(_control, _washInterlock, washTransport);
        _transferHost = new TransferHandlerMachine(
            _control,
            _transferInterlock,
            _chuckInterlock,
            _transport,
            _slotPositionHandshake,
            _cassetteHost,
            _washHost);
        _spindleHost = new SpindleStationMachine(_control, _spindleInterlock, _diceHandshake);
        DicingSaw = new DicingSawMachine(
            _control,
            _cassetteHost,
            _spindleInterlock,
            _washInterlock,
            dicingTransport,
            _diceHandshake,
            _alignmentSlot,
            timeProvider,
            Resolver);

        Coordinator.AddStation(DicingSaw);
        Coordinator.AddStation(_cassetteHost.BuildInstance(timeProvider));
        Coordinator.AddStation(_transferHost.BuildInstance(timeProvider));
        Coordinator.AddStation(_spindleHost.BuildInstance(timeProvider));
        Coordinator.AddStation(_washHost.BuildInstance(timeProvider));

        Coordinator.OnBeforeScan = DrainCommands;
        Coordinator.OnAfterScan = OnAfterScan;
        Coordinator.PreTickSafetyGuard = () => _control.IsSafetyDoorClosed ? null : InterruptSignal.SafetyGuard;
        Coordinator.OnSafetyAbort = HandleSafetyAbort;
        Coordinator.OnReset = HandleReset;

        _telemetry = CaptureTelemetry();
    }

    public void Start()
    {
        Coordinator.StartAll();
        PublishTelemetry();
    }

    public void Stop()
    {
        DicingSaw.RequestStop();
        _cassetteHost.RequestStop();
        _transferHost.RequestStop();
        _spindleHost.RequestStop();
        _washHost.RequestStop();
        PublishTelemetry();
    }

    public void CompleteHoming() => _commands.Enqueue(new WaferDicingCommand.CompleteHoming());

    public void LoadRecipe() => _commands.Enqueue(new WaferDicingCommand.LoadRecipe());

    public void LoadCassette(bool[]? slotOccupancy = null) =>
        _commands.Enqueue(new WaferDicingCommand.LoadCassette(slotOccupancy));

    public void UnloadCassette() => _commands.Enqueue(new WaferDicingCommand.UnloadCassette());

    public void SetSafetyDoorClosed(bool closed) => _commands.Enqueue(new WaferDicingCommand.SetSafetyDoorClosed(closed));

    public void SetCoolantFlowOk(bool ok) => _commands.Enqueue(new WaferDicingCommand.SetCoolantFlowOk(ok));

    public void SetVisionOutcome(SimulatedVisionMode mode) =>
        _commands.Enqueue(new WaferDicingCommand.SetVisionOutcome(mode));

    public void SetBladeCheckMode(SimulatedBladeCheckMode mode) =>
        _commands.Enqueue(new WaferDicingCommand.SetBladeCheckMode(mode));

    public void SetStepDwellMs(int dwellMs) => _commands.Enqueue(new WaferDicingCommand.SetStepDwellMs(dwellMs));

    public void InjectCoolantFault() => _commands.Enqueue(new WaferDicingCommand.InjectCoolantFault());

    public void EStop() => Coordinator.TriggerInterrupt(InterruptSignal.EStop);

    public void Reset() => Coordinator.ResetAll();

    public void Dispose() => Coordinator.Dispose();

    private void DrainCommands()
    {
        while (_commands.TryDequeue(out var command))
            ApplyCommand(command);
    }

    private void ApplyCommand(WaferDicingCommand command)
    {
        switch (command)
        {
            case WaferDicingCommand.CompleteHoming:
                _control.IsHomed = true;
                break;
            case WaferDicingCommand.LoadRecipe:
                _control.IsRecipeLoaded = true;
                break;
            case WaferDicingCommand.LoadCassette c:
                _cassetteNumber++;
                _cassetteHost.RequestLoadCassette(c.SlotOccupancy);
                break;
            case WaferDicingCommand.UnloadCassette:
                _cassetteHost.RequestUnloadCassette();
                break;
            case WaferDicingCommand.SetSafetyDoorClosed c:
                _control.IsSafetyDoorClosed = c.Value;
                break;
            case WaferDicingCommand.SetCoolantFlowOk c:
                _spindleInterlock.IsCoolantFlowOk = c.Value;
                break;
            case WaferDicingCommand.SetVisionOutcome c:
                _control.VisionMode = c.Mode;
                break;
            case WaferDicingCommand.SetBladeCheckMode c:
                _control.BladeCheckMode = c.Mode;
                break;
            case WaferDicingCommand.SetStepDwellMs c:
                _control.StepDwellMs = Math.Max(0, c.DwellMs);
                break;
            case WaferDicingCommand.InjectCoolantFault:
                _spindleHost.InjectCoolantFault();
                break;
        }
    }

    private void HandleSafetyAbort(InterruptSignal signal)
    {
        _spindleInterlock.IsSpindleReady = false;
        _spindleInterlock.SimulatedRpm = 0;
        _control.IsHomed = false;
        PublishTelemetry();
    }

    private void HandleReset()
    {
        _transport.Reset();
        _diceHandshake.Reset();
        _slotPositionHandshake.Reset();
        _alignmentSlot.Arm(long.MinValue);

        while (_commands.TryDequeue(out var command))
        {
            if (command is not (WaferDicingCommand.LoadCassette
                or WaferDicingCommand.UnloadCassette
                or WaferDicingCommand.InjectCoolantFault))
                ApplyCommand(command);
        }

        _cassetteHost.ResetRuntimeState();
        _transferHost.ResetRuntimeState();
        _spindleHost.ResetRuntimeState();
        _washHost.ResetRuntimeState();
        DicingSaw.ResetRuntimeState();
        Array.Clear(_previousSlots);
        Array.Clear(_waferBladeReplaced);
        _previousBladeReplacementsCount = 0;
        PublishTelemetry();
    }

    private void OnAfterScan()
    {
        TrackProductionProgress();
        PublishTelemetry();
    }

    private void TrackProductionProgress()
    {
        if (_spindleInterlock.BladeReplacementsCount > _previousBladeReplacementsCount)
        {
            if (_chuckInterlock.SourceSlotIndex is int chuckedSlot
                && chuckedSlot >= 0
                && chuckedSlot < _waferBladeReplaced.Length)
            {
                _waferBladeReplaced[chuckedSlot] = true;
            }

            _previousBladeReplacementsCount = _spindleInterlock.BladeReplacementsCount;
        }

        var slots = _cassetteInterlock.Slots;
        var count = Math.Min(slots.Count, _previousSlots.Length);
        for (var i = 0; i < count; i++)
        {
            var previous = _previousSlots[i];
            var current = slots[i];
            if (previous != WaferSlotStatus.InProcess && current == WaferSlotStatus.InProcess)
            {
                _waferStartTimes[i] = _timeProvider.GetUtcNow();
                _waferBladeReplaced[i] = false;
            }
            else if (previous == WaferSlotStatus.InProcess
                && current is WaferSlotStatus.Completed or WaferSlotStatus.Rejected)
            {
                var now = _timeProvider.GetUtcNow();
                var elapsed = now - _waferStartTimes[i];
                if (elapsed < TimeSpan.Zero)
                    elapsed = TimeSpan.Zero;

                string detail;
                if (current == WaferSlotStatus.Completed)
                {
                    _totalWafersCompleted++;
                    detail = "CH1+CH2 + Wash";
                }
                else
                {
                    _totalWafersRejected++;
                    detail = _control.VisionMode == SimulatedVisionMode.Timeout
                        ? "Vision Timeout"
                        : "Alignment Failed";
                }

                _lastCycleTime = elapsed;
                var record = new WaferProductionRecord(
                    now,
                    Math.Max(1, _cassetteNumber),
                    i,
                    DicingRecipe.Default.Name,
                    current,
                    detail,
                    elapsed,
                    _waferBladeReplaced[i]);
                _productionRecords.Insert(0, record);
                if (_productionRecords.Count > MaxProductionRecords)
                    _productionRecords.RemoveAt(_productionRecords.Count - 1);

                ProductionRecorded?.Invoke(record);
            }

            _previousSlots[i] = current;
        }
    }

    private void PublishTelemetry() => Volatile.Write(ref _telemetry, CaptureTelemetry());

    private WaferDicingTelemetrySnapshot CaptureTelemetry() =>
        new(
            _control.IsHomed,
            _control.IsRecipeLoaded,
            _control.IsSafetyDoorClosed,
            _spindleInterlock.IsCoolantFlowOk,
            _control.VisionMode,
            _control.BladeCheckMode,
            _spindleInterlock.BladeReplacementsCount,
            _transferInterlock.IsAirBlowActive,
            [.. _cassetteInterlock.Slots],
            _cassetteInterlock.ZSlot,
            _cassetteInterlock.IsCassetteLoaded,
            _cassetteInterlock.IsCassetteMapped,
            _cassetteInterlock.DetectedWaferCount,
            CountSlots(WaferSlotStatus.Completed),
            CountSlots(WaferSlotStatus.Rejected),
            _washInterlock.Phase,
            _transport.IsBusy,
            _spindleInterlock.SimulatedRpm,
            _chuckInterlock.IsVacuumLocked,
            _diceHandshake.State,
            _control.IsRecipeLoaded ? DicingRecipe.Default : null,
            _cassetteNumber,
            _totalWafersCompleted,
            _totalWafersRejected,
            _lastCycleTime,
            [.. _productionRecords]);

    private int CountSlots(WaferSlotStatus status)
    {
        var count = 0;
        foreach (var slot in _cassetteInterlock.Slots)
        {
            if (slot == status)
                count++;
        }

        return count;
    }
}

public sealed class WaferDicingMachineResolver : ISubMachineResolver
{
    public StateMachineDefinition? Resolve(string name) => name switch
    {
        "VisionAlignment" => VisionAlignmentMachineBase.Definition,
        _ => null,
    };
}
