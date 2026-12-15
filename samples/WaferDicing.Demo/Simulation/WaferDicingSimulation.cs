using System.Collections.Concurrent;
using WaferDicing.Demo.Machines;
using StateMachine.Core;

namespace WaferDicing.Demo.Simulation;

public sealed class WaferDicingSimulation : IDisposable
{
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

    private CassetteStationMachine _cassetteHost = null!;
    private TransferHandlerMachine _transferHost = null!;
    private SpindleStationMachine _spindleHost = null!;
    private WashStationMachine _washHost = null!;
    private WaferDicingTelemetrySnapshot _telemetry;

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
        Coordinator.OnAfterScan = PublishTelemetry;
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
        PublishTelemetry();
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
            _diceHandshake.State);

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
