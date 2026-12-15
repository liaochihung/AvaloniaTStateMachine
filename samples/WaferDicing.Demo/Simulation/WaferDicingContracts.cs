using StateMachine.Core;

namespace WaferDicing.Demo.Simulation;

public enum WaferSlotStatus : byte
{
    Empty,
    Unprocessed,
    InProcess,
    Completed,
    Rejected,
}

public enum SimulatedVisionMode : byte
{
    Pass,
    RetryThenPass,
    Fail,
    Timeout,
}

public enum SimulatedBladeCheckMode : byte
{
    Ok,
    ReplaceRequired,
}

public enum BladeStatus : byte
{
    Unknown,
    Normal,
    Worn,
}

public enum WashPhase : byte
{
    Idle,
    Washing,
    SpinDrying,
    WaitingReturn,
}

public enum TransferKind : byte
{
    CassetteToChuck,
    ChuckToWash,
    WashToCassette,
    ChuckToCassetteReject,
}

public sealed record WaferMap(IReadOnlyList<bool> Occupancy)
{
    public int SlotCount => Occupancy.Count;

    public int DetectedWaferCount => Occupancy.Count(o => o);

    public static WaferMap FromOccupancy(bool[] occupancy) => new([.. occupancy]);
}

public sealed record DicingRecipe(
    string Name,
    int SimulatedRpm,
    int FeedRateMmPerMin,
    int KerfWidthUm)
{
    public static DicingRecipe Default { get; } = new("DemoWaferStd", 30_000, 50, 40);
}

public readonly record struct TransferRequest(TransferKind Kind, int SlotIndex);

public readonly record struct TransferResult(string Receipt);

public readonly record struct DiceCommand(int SlotIndex);

public readonly record struct DiceResult(int SlotIndex, string Receipt);

public sealed record AlignmentResult(bool IsAligned, double OffsetXUm, double OffsetYUm);

public sealed record WaferProductionRecord(
    DateTimeOffset CompletedAt,
    int CassetteNumber,
    int SlotIndex,
    string RecipeName,
    WaferSlotStatus Outcome,
    string? Detail,
    TimeSpan CycleTime,
    bool BladeReplaced);

public interface IWaferDicingControlStatus
{
    bool IsHomed { get; }
    bool IsRecipeLoaded { get; }
    bool IsSafetyDoorClosed { get; }
    SimulatedVisionMode VisionMode { get; }
    SimulatedBladeCheckMode BladeCheckMode { get; }
    int StepDwellMs { get; }
    bool DwellElapsed(StepContext context);
}

public sealed class WaferDicingControlInterlock : IWaferDicingControlStatus
{
    public const int DefaultStepDwellMs = 350;

    public bool IsHomed { get; set; }
    public bool IsRecipeLoaded { get; set; }
    public bool IsSafetyDoorClosed { get; set; } = true;
    public SimulatedVisionMode VisionMode { get; set; } = SimulatedVisionMode.Pass;
    public SimulatedBladeCheckMode BladeCheckMode { get; set; } = SimulatedBladeCheckMode.Ok;
    public int StepDwellMs { get; set; } = DefaultStepDwellMs;

    public bool DwellElapsed(StepContext context) =>
        context.IsStepOnce || context.StepElapsed >= TimeSpan.FromMilliseconds(StepDwellMs);
}

public interface ISpindleStatus
{
    bool IsSpindleReady { get; }
    bool IsCoolantFlowOk { get; }
    int SimulatedRpm { get; }
    int ActiveChannel { get; }
    BladeStatus BladeStatus { get; }
    long BladeReplacementsCount { get; }
}

public sealed class SpindleInterlock : ISpindleStatus
{
    public bool IsSpindleReady { get; set; }
    public bool IsCoolantFlowOk { get; set; } = true;
    public int SimulatedRpm { get; set; }
    public int ActiveChannel { get; set; }
    public BladeStatus BladeStatus { get; set; }
    public long BladeReplacementsCount { get; set; }
}

public interface IWashStationStatus
{
    bool IsReadyForWafer { get; }
    int? CurrentSlotIndex { get; }
    WashPhase Phase { get; }
}

public sealed class WashStationInterlock : IWashStationStatus
{
    public bool IsReadyForWafer { get; set; } = true;
    public int? CurrentSlotIndex { get; set; }
    public WashPhase Phase { get; set; }
}

public interface IChuckStatus
{
    bool HasWafer { get; }
    int? SourceSlotIndex { get; }
    bool IsVacuumLocked { get; }
}

public sealed class ChuckInterlock : IChuckStatus
{
    public bool HasWafer { get; set; }
    public int? SourceSlotIndex { get; set; }
    public bool IsVacuumLocked { get; set; }
}

public interface ITransferHandlerStatus
{
    bool IsAirBlowActive { get; }
}

public sealed class TransferHandlerInterlock : ITransferHandlerStatus
{
    public bool IsAirBlowActive { get; set; }
}

public abstract record WaferDicingCommand
{
    public sealed record CompleteHoming : WaferDicingCommand;
    public sealed record LoadRecipe : WaferDicingCommand;
    public sealed record LoadCassette(bool[]? SlotOccupancy = null) : WaferDicingCommand;
    public sealed record UnloadCassette : WaferDicingCommand;
    public sealed record SetSafetyDoorClosed(bool Value) : WaferDicingCommand;
    public sealed record SetCoolantFlowOk(bool Value) : WaferDicingCommand;
    public sealed record SetVisionOutcome(SimulatedVisionMode Mode) : WaferDicingCommand;
    public sealed record SetBladeCheckMode(SimulatedBladeCheckMode Mode) : WaferDicingCommand;
    public sealed record SetStepDwellMs(int DwellMs) : WaferDicingCommand;
    public sealed record InjectCoolantFault : WaferDicingCommand;
}

public sealed record WaferDicingTelemetrySnapshot(
    bool IsHomed,
    bool IsRecipeLoaded,
    bool IsSafetyDoorClosed,
    bool IsCoolantFlowOk,
    SimulatedVisionMode VisionMode,
    SimulatedBladeCheckMode BladeCheckMode,
    long BladeReplacementsCount,
    bool IsAirBlowActive,
    IReadOnlyList<WaferSlotStatus> CassetteSlots,
    int CassetteZSlot,
    bool IsCassetteLoaded,
    bool IsCassetteMapped,
    int DetectedWaferCount,
    int WafersCompleted,
    int WafersRejected,
    WashPhase WashPhase,
    bool TransferBusy,
    int SimulatedRpm,
    bool IsVacuumChuckLocked,
    HandshakeState DiceHandshakeState,
    DicingRecipe? LoadedRecipe,
    int CurrentCassetteNumber,
    int TotalWafersCompleted,
    int TotalWafersRejected,
    TimeSpan? LastCycleTime,
    IReadOnlyList<WaferProductionRecord> ProductionRecords);
