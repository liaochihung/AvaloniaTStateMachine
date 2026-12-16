using Microsoft.Extensions.Time.Testing;
using StateMachine.Core;
using StateMachine.Supervisory;
using WaferDicing.Demo.Logging;
using WaferDicing.Demo.Simulation;
using Xunit;

namespace WaferDicing.Demo.Tests;

public sealed class WaferDicingSimulationTests
{
    private const int CycleStepMs = 50;
    private const int MaxCycles = 1000;

    private static readonly bool[] MixedOccupancy = [true, false, true, false, true];
    private static readonly bool[] SingleOccupancy = [true, false, false, false, false];
    private static readonly bool[] TwoOccupancy = [true, true, false, false, false];
    private static readonly bool[] EmptyOccupancy = [false, false, false, false, false];

    [Fact]
    public void 載入混合匣_Z軸逐槽掃描0到4建立WaferMap並偵測3片()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.Start();
        simulation.LoadCassette(MixedOccupancy);

        var observedZSlots = new HashSet<int>();
        for (var cycle = 0; cycle < MaxCycles && !simulation.CurrentTelemetry.IsCassetteMapped; cycle++)
        {
            RunCycles(time, simulation.Coordinator, 1);
            observedZSlots.Add(simulation.CurrentTelemetry.CassetteZSlot);
        }

        var telemetry = simulation.CurrentTelemetry;
        Assert.True(telemetry.IsCassetteMapped);
        Assert.Equal(3, telemetry.DetectedWaferCount);
        Assert.Equal(
            [
                WaferSlotStatus.Unprocessed,
                WaferSlotStatus.Empty,
                WaferSlotStatus.Unprocessed,
                WaferSlotStatus.Empty,
                WaferSlotStatus.Unprocessed,
            ],
            telemetry.CassetteSlots.ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, observedZSlots.Order().ToArray());
        Assert.Equal(4, telemetry.CassetteZSlot);
    }

    [Fact]
    public void 載入全空匣_掃描完成偵測0片且不發起任何搬運()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.Start();
        simulation.LoadCassette(EmptyOccupancy);

        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.IsCassetteMapped));

        var transferBusySeen = false;
        for (var cycle = 0; cycle < 30; cycle++)
        {
            RunCycles(time, simulation.Coordinator, 1);
            transferBusySeen |= simulation.CurrentTelemetry.TransferBusy;
        }

        var telemetry = simulation.CurrentTelemetry;
        Assert.False(transferBusySeen);
        Assert.Equal(0, telemetry.DetectedWaferCount);
        Assert.Equal(0, CountSlots(telemetry, WaferSlotStatus.Unprocessed));
        Assert.Equal(0, telemetry.WafersCompleted);
        Assert.Equal(0, telemetry.WafersRejected);
        Assert.Equal("WaitMappedCassette", simulation.DicingSaw.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, simulation.DicingSaw.State);
    }

    [Fact]
    public void 多片切割_吹氣初清與WashStation並跑_全數完成並回原Slot標記Completed()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.Start();
        simulation.LoadCassette(MixedOccupancy);

        var airBlowPreCleanSeen = false;
        var parallelProcessingSeen = false;
        for (var cycle = 0; cycle < MaxCycles && simulation.CurrentTelemetry.WafersCompleted < 3; cycle++)
        {
            RunCycles(time, simulation.Coordinator, 1);
            var snapshot = simulation.CurrentTelemetry;
            airBlowPreCleanSeen |= snapshot.IsAirBlowActive;
            parallelProcessingSeen |= snapshot.WashPhase is WashPhase.Washing or WashPhase.SpinDrying or WashPhase.WaitingReturn
                && simulation.DicingSaw.CurrentNodeId == "RequestLoadToChuck";
        }

        RunCycles(time, simulation.Coordinator, 5);

        var telemetry = simulation.CurrentTelemetry;
        Assert.True(airBlowPreCleanSeen);
        Assert.True(parallelProcessingSeen);
        Assert.Equal(3, telemetry.DetectedWaferCount);
        Assert.Equal(telemetry.DetectedWaferCount, telemetry.WafersCompleted);
        Assert.Equal(0, telemetry.WafersRejected);
        Assert.Equal(
            [
                WaferSlotStatus.Completed,
                WaferSlotStatus.Empty,
                WaferSlotStatus.Completed,
                WaferSlotStatus.Empty,
                WaferSlotStatus.Completed,
            ],
            telemetry.CassetteSlots.ToArray());
        Assert.Equal(WashPhase.Idle, telemetry.WashPhase);
        Assert.False(telemetry.TransferBusy);
        Assert.False(telemetry.IsVacuumChuckLocked);
        Assert.Equal("WaitMappedCassette", simulation.DicingSaw.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, simulation.DicingSaw.State);
    }

    [Fact]
    public void 視覺對位RetryThenPass_重試一次後進入切割並完成()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.SetVisionOutcome(SimulatedVisionMode.RetryThenPass);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.Start();
        simulation.LoadCassette(SingleOccupancy);

        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersCompleted == 1));

        var history = simulation.DicingSaw.CaptureSnapshot().History;
        Assert.Equal(1, history.Count(record => record.FromNodeId == "AlignWafer" && record.Port == "Failed"));
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "CheckAlignRetry", "Retry", "AlignWafer"));
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "AlignWafer", "Aligned", "RequestDice"));
        Assert.DoesNotContain(history, record => record.FromNodeId == "CheckAlignRetry" && record.Port == "Reject");
        Assert.Equal(WaferSlotStatus.Completed, simulation.CurrentTelemetry.CassetteSlots[0]);
        Assert.Equal(1, simulation.CurrentTelemetry.WafersCompleted);
    }

    [Fact]
    public void 視覺對位Fail_重試後仍失敗進入AlignmentFault退片回原Slot標記Rejected不卡死()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.SetVisionOutcome(SimulatedVisionMode.Fail);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.Start();
        simulation.LoadCassette(SingleOccupancy);

        Assert.True(RunUntil(
            time,
            simulation.Coordinator,
            () => simulation.CurrentTelemetry.WafersRejected == 1
                && simulation.DicingSaw.CurrentNodeId == "WaitMappedCassette"));

        var history = simulation.DicingSaw.CaptureSnapshot().History;
        Assert.Equal(2, history.Count(record => record.FromNodeId == "AlignWafer" && record.Port == "Failed"));
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "CheckAlignRetry", "Reject", "AlignmentFault"));
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "AlignmentFault", "Next", "RequestRejectToCassette"));
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "CheckNextWafer", "Idle", "WaitMappedCassette"));

        RunCycles(time, simulation.Coordinator, 5);
        var telemetry = simulation.CurrentTelemetry;
        Assert.Equal(WaferSlotStatus.Rejected, telemetry.CassetteSlots[0]);
        Assert.Equal(1, telemetry.WafersRejected);
        Assert.Equal(0, telemetry.WafersCompleted);
        Assert.Equal("WaitMappedCassette", simulation.DicingSaw.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, simulation.DicingSaw.State);
    }

    [Fact]
    public void 視覺對位Timeout_超過WaitResult時限走Timeout出口退片標記Rejected不重試()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.SetVisionOutcome(SimulatedVisionMode.Timeout);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.Start();
        simulation.LoadCassette(SingleOccupancy);

        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersRejected == 1));
        RunCycles(time, simulation.Coordinator, 5);

        var history = simulation.DicingSaw.CaptureSnapshot().History;
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "AlignWafer", "Timeout", "AlignmentFault"));
        Assert.DoesNotContain(history, record => record.FromNodeId == "CheckAlignRetry");
        Assert.Equal(1, TransitionCount(simulation.DicingSaw, "AlignmentFault", "Next", "RequestRejectToCassette"));

        RunCycles(time, simulation.Coordinator, 5);
        var telemetry = simulation.CurrentTelemetry;
        Assert.Equal(WaferSlotStatus.Rejected, telemetry.CassetteSlots[0]);
        Assert.Equal(1, telemetry.WafersRejected);
        Assert.Equal("WaitMappedCassette", simulation.DicingSaw.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, simulation.DicingSaw.State);
    }

    [Fact]
    public async Task 運轉中開啟安全門_SafetyGuard全站中止並重設復歸_未關門不能復機_關門Reset重新復歸後恢復()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.LoadCassette(MixedOccupancy);
        await using var host = new SupervisoryHost(
            simulation.Coordinator,
            new SupervisoryOptions { TimeProvider = time });

        Assert.True((await host.StartAsync()).IsAccepted);
        RunCycles(time, simulation.Coordinator, 10);
        Assert.True(simulation.CurrentTelemetry.IsHomed);
        Assert.True(simulation.CurrentTelemetry.IsCassetteMapped);

        simulation.SetSafetyDoorClosed(false);
        RunCycles(time, simulation.Coordinator, 2);

        Assert.Equal(InterruptSignal.SafetyGuard, simulation.Coordinator.ActiveInterrupt);
        Assert.All(simulation.Coordinator.Stations, station => Assert.Equal(MachineRunState.Aborted, station.State));
        Assert.False(simulation.CurrentTelemetry.IsHomed);
        Assert.Equal(0, simulation.CurrentTelemetry.SimulatedRpm);

        await host.FlushEventsAsync();
        var stoppedSnapshot = await host.GetSnapshotAsync();
        Assert.Equal(SystemState.EmergencyStopped, stoppedSnapshot.State);
        Assert.Contains(
            stoppedSnapshot.ActiveAlarms,
            alarm => alarm.Source == "Safety" && alarm.Code == "SAFETY_GUARD" && alarm.Severity == AlarmSeverity.Critical);

        Assert.True((await host.AcknowledgeAllAlarmsAsync()).IsAccepted);
        Assert.True((await host.ResetAsync()).IsAccepted);
        Assert.Equal(SystemState.Standby, (await host.GetSnapshotAsync()).State);

        Assert.True((await host.StartAsync()).IsAccepted);
        RunCycles(time, simulation.Coordinator, 1);
        Assert.Equal(InterruptSignal.SafetyGuard, simulation.Coordinator.ActiveInterrupt);
        Assert.All(simulation.Coordinator.Stations, station => Assert.Equal(MachineRunState.Aborted, station.State));
        Assert.Equal("InitCheck", simulation.DicingSaw.CurrentNodeId);

        simulation.SetSafetyDoorClosed(true);
        await host.FlushEventsAsync();
        Assert.True((await host.AcknowledgeAllAlarmsAsync()).IsAccepted);
        Assert.True((await host.ResetAsync()).IsAccepted);

        Assert.True((await host.StartAsync()).IsAccepted);
        RunCycles(time, simulation.Coordinator, 5);
        Assert.Equal("InitCheck", simulation.DicingSaw.CurrentNodeId);
        Assert.Equal(MachineRunState.Running, simulation.DicingSaw.State);

        simulation.CompleteHoming();
        Assert.True(RunUntil(
            time,
            simulation.Coordinator,
            () => simulation.DicingSaw.CurrentNodeId == "WaitMappedCassette"));
        Assert.Equal(SystemState.Running, (await host.GetSnapshotAsync()).State);
    }

    [Fact]
    public async Task 運轉中注入冷卻水異常_COOLANT_LOSS警報與同週期級聯中止其他站別_AcknowledgeClearReset後回Standby()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.LoadCassette(MixedOccupancy);
        await using var host = new SupervisoryHost(
            simulation.Coordinator,
            new SupervisoryOptions { TimeProvider = time });

        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.DicingSaw.CurrentNodeId == "RequestDice"));

        simulation.InjectCoolantFault();
        RunCycles(time, simulation.Coordinator, 1);

        var spindle = Station(simulation, "SpindleStation");
        Assert.Equal(MachineRunState.Faulted, spindle.State);
        Assert.Equal("COOLANT_LOSS", spindle.FaultCode);
        Assert.Equal(MachineRunState.Aborted, simulation.DicingSaw.State);
        Assert.Equal(MachineRunState.Aborted, Station(simulation, "CassetteStation").State);
        Assert.Equal(MachineRunState.Aborted, Station(simulation, "TransferHandler").State);
        Assert.Equal(MachineRunState.Aborted, Station(simulation, "WashStation").State);

        await host.FlushEventsAsync();
        var faultedSnapshot = await host.GetSnapshotAsync();
        Assert.Equal(SystemState.Faulted, faultedSnapshot.State);
        var alarm = Assert.Single(faultedSnapshot.ActiveAlarms, record => record.Code == "COOLANT_LOSS");
        Assert.Equal("SpindleStation", alarm.Source);
        Assert.Equal(AlarmSeverity.Error, alarm.Severity);

        Assert.True((await host.AcknowledgeAlarmAsync(alarm.AlarmId)).IsAccepted);
        Assert.True((await host.ClearAlarmAsync(alarm.AlarmId)).IsAccepted);
        Assert.True((await host.ResetAsync()).IsAccepted);

        var standbySnapshot = await host.GetSnapshotAsync();
        Assert.Equal(SystemState.Standby, standbySnapshot.State);
        Assert.Empty(standbySnapshot.ActiveAlarms);
        Assert.All(simulation.Coordinator.Stations, station => Assert.Equal(MachineRunState.Idle, station.State));
        Assert.True(simulation.CurrentTelemetry.IsCoolantFlowOk);
        Assert.Equal(0, simulation.CurrentTelemetry.SimulatedRpm);
    }

    [Fact]
    public void 未復歸或未載入菜單停在InitCheck不取片_完成後ReplaceRequired每片換刀一次並完成()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.Start();
        simulation.LoadCassette(TwoOccupancy);

        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.IsCassetteMapped));
        Assert.Equal(2, simulation.CurrentTelemetry.DetectedWaferCount);

        var transferBusySeen = false;
        for (var cycle = 0; cycle < 10; cycle++)
        {
            RunCycles(time, simulation.Coordinator, 1);
            transferBusySeen |= simulation.CurrentTelemetry.TransferBusy;
        }

        Assert.False(transferBusySeen);
        Assert.Equal("InitCheck", simulation.DicingSaw.CurrentNodeId);
        Assert.Equal(0, CountSlots(simulation.CurrentTelemetry, WaferSlotStatus.InProcess));

        simulation.CompleteHoming();
        RunCycles(time, simulation.Coordinator, 5);
        Assert.Equal("InitCheck", simulation.DicingSaw.CurrentNodeId);

        simulation.LoadRecipe();
        simulation.SetBladeCheckMode(SimulatedBladeCheckMode.ReplaceRequired);
        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersCompleted == 2));
        RunCycles(time, simulation.Coordinator, 3);

        var telemetry = simulation.CurrentTelemetry;
        Assert.Equal(2, telemetry.WafersCompleted);
        Assert.Equal(2, telemetry.BladeReplacementsCount);
        Assert.Equal(
            [
                WaferSlotStatus.Completed,
                WaferSlotStatus.Completed,
                WaferSlotStatus.Empty,
                WaferSlotStatus.Empty,
                WaferSlotStatus.Empty,
            ],
            telemetry.CassetteSlots.ToArray());

        var spindleHistory = Station(simulation, "SpindleStation").CaptureSnapshot().History;
        Assert.Equal(2, TransitionCount(spindleHistory, "EvaluateBlade", "Replace", "ReplaceBlade"));
        Assert.Equal(2, TransitionCount(spindleHistory, "ReplaceBlade", "Re-measure", "MeasureBladeHeight"));
        Assert.Equal(2, TransitionCount(spindleHistory, "EvaluateBlade", "Proceed", "DiceChannel1"));
        Assert.Equal(2, TransitionCount(spindleHistory, "DiceChannel1", "Next", "RotateWafer90"));
        Assert.Equal(2, TransitionCount(spindleHistory, "RotateWafer90", "Next", "DiceChannel2"));
    }

    [Fact]
    public async Task Stop後保留TransitionHistory_下次Start才清空()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.LoadCassette(SingleOccupancy);
        await using var host = new SupervisoryHost(
            simulation.Coordinator,
            new SupervisoryOptions { TimeProvider = time });

        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersCompleted == 1));
        RunCycles(time, simulation.Coordinator, 3);

        var historyBeforeStop = simulation.DicingSaw.CaptureSnapshot().History;
        var spindleHistoryBeforeStop = Station(simulation, "SpindleStation").CaptureSnapshot().History;
        Assert.NotEmpty(historyBeforeStop);
        Assert.NotEmpty(spindleHistoryBeforeStop);

        Assert.True((await host.StopAsync()).IsAccepted);
        Assert.Equal(SystemState.Standby, (await host.GetSnapshotAsync()).State);
        Assert.Equal(MachineRunState.Idle, simulation.DicingSaw.State);
        Assert.Equal(historyBeforeStop, simulation.DicingSaw.CaptureSnapshot().History);
        Assert.Equal(spindleHistoryBeforeStop, Station(simulation, "SpindleStation").CaptureSnapshot().History);

        Assert.True((await host.StartAsync()).IsAccepted);
        RunCycles(time, simulation.Coordinator, 1);

        var restartedHistory = simulation.DicingSaw.CaptureSnapshot().History;
        Assert.True(restartedHistory.Count < historyBeforeStop.Count);
        Assert.DoesNotContain(restartedHistory, record => record.FromNodeId == "RequestDice");
    }

    [Fact]
    public void 全數槽位完成後_UnloadCassette退匣清空並回到WaitCassette可再裝入下一匣()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.Start();
        simulation.LoadCassette(SingleOccupancy);

        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersCompleted == 1));
        RunCycles(time, simulation.Coordinator, 5);

        Assert.True(simulation.CurrentTelemetry.IsCassetteLoaded);
        Assert.True(simulation.CurrentTelemetry.IsCassetteMapped);

        simulation.UnloadCassette();
        Assert.True(RunUntil(
            time,
            simulation.Coordinator,
            () => !simulation.CurrentTelemetry.IsCassetteLoaded
                && Station(simulation, "CassetteStation").CurrentNodeId == "WaitCassette"));

        var unloaded = simulation.CurrentTelemetry;
        Assert.False(unloaded.IsCassetteLoaded);
        Assert.False(unloaded.IsCassetteMapped);
        Assert.Equal(0, unloaded.DetectedWaferCount);
        Assert.Equal(0, unloaded.CassetteZSlot);
        Assert.All(unloaded.CassetteSlots, slot => Assert.Equal(WaferSlotStatus.Empty, slot));

        simulation.LoadCassette(TwoOccupancy);
        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersCompleted == 2));
        Assert.Equal(2, simulation.CurrentTelemetry.DetectedWaferCount);
    }

    [Fact]
    public async Task Serilog稽核訂閱_注入冷卻水故障後非同步寫入狀態與警報紀錄至檔案()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wafer-dicing-log-test-{Guid.NewGuid():N}");
        try
        {
            var time = new FakeTimeProvider();
            using (var logger = WaferDicingLogging.CreateFileLogger(tempDir))
            {
                using var simulation = CreateSimulation(time);
                simulation.CompleteHoming();
                simulation.LoadRecipe();
                simulation.LoadCassette(MixedOccupancy);
                await using var host = new SupervisoryHost(
                    simulation.Coordinator,
                    new SupervisoryOptions { TimeProvider = time });
                using var audit = WaferDicingLogging.AttachSupervisoryAudit(host, logger);

                Assert.True((await host.StartAsync()).IsAccepted);
                Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.DicingSaw.CurrentNodeId == "RequestDice"));

                simulation.InjectCoolantFault();
                RunCycles(time, simulation.Coordinator, 1);
                await host.FlushEventsAsync();
            }

            var logFiles = Directory.GetFiles(tempDir, "wafer-dicing-*.log");
            Assert.NotEmpty(logFiles);
            var contents = string.Join(Environment.NewLine, logFiles.Select(File.ReadAllText));
            Assert.Contains("SystemStateChanged", contents, StringComparison.Ordinal);
            Assert.Contains("StationStateChanged", contents, StringComparison.Ordinal);
            Assert.Contains("COOLANT_LOSS", contents, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task 生產履歷與跨匣KPI_退匣與Stop後保留完成與退片紀錄()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        var recorded = new List<WaferProductionRecord>();
        simulation.ProductionRecorded += recorded.Add;

        simulation.CompleteHoming();
        simulation.LoadRecipe();
        simulation.SetBladeCheckMode(SimulatedBladeCheckMode.ReplaceRequired);
        simulation.LoadCassette(SingleOccupancy);

        await using var host = new SupervisoryHost(
            simulation.Coordinator,
            new SupervisoryOptions { TimeProvider = time });

        Assert.True((await host.StartAsync()).IsAccepted);
        Assert.True(RunUntil(time, simulation.Coordinator, () => simulation.CurrentTelemetry.WafersCompleted == 1));
        RunCycles(time, simulation.Coordinator, 5);

        simulation.UnloadCassette();
        Assert.True(RunUntil(time, simulation.Coordinator, () => !simulation.CurrentTelemetry.IsCassetteLoaded));

        simulation.SetBladeCheckMode(SimulatedBladeCheckMode.Ok);
        simulation.SetVisionOutcome(SimulatedVisionMode.Fail);
        simulation.LoadCassette(SingleOccupancy);
        Assert.True(RunUntil(
            time,
            simulation.Coordinator,
            () => simulation.CurrentTelemetry.WafersRejected == 1
                && simulation.DicingSaw.CurrentNodeId == "WaitMappedCassette"));
        RunCycles(time, simulation.Coordinator, 5);

        Assert.True((await host.StopAsync()).IsAccepted);

        var telemetry = simulation.CurrentTelemetry;
        Assert.Equal(DicingRecipe.Default, telemetry.LoadedRecipe);
        Assert.Equal(2, telemetry.CurrentCassetteNumber);
        Assert.Equal(1, telemetry.TotalWafersCompleted);
        Assert.Equal(1, telemetry.TotalWafersRejected);
        Assert.True(telemetry.LastCycleTime > TimeSpan.Zero);
        Assert.Equal(2, recorded.Count);
        Assert.Equal(2, telemetry.ProductionRecords.Count);

        var latest = telemetry.ProductionRecords[0];
        Assert.Equal(2, latest.CassetteNumber);
        Assert.Equal(0, latest.SlotIndex);
        Assert.Equal(WaferSlotStatus.Rejected, latest.Outcome);
        Assert.Equal("Alignment Failed", latest.Detail);
        Assert.False(latest.BladeReplaced);

        var first = telemetry.ProductionRecords[1];
        Assert.Equal(1, first.CassetteNumber);
        Assert.Equal(0, first.SlotIndex);
        Assert.Equal(WaferSlotStatus.Completed, first.Outcome);
        Assert.Equal("CH1+CH2 + Wash", first.Detail);
        Assert.True(first.BladeReplaced);
        Assert.True(first.CycleTime > TimeSpan.Zero);
    }

    private static WaferDicingSimulation CreateSimulation(FakeTimeProvider time)
    {
        var simulation = new WaferDicingSimulation(time);
        simulation.SetStepDwellMs(0);
        return simulation;
    }

    private static void RunCycles(FakeTimeProvider time, ScanCoordinator coordinator, int cycles)
    {
        for (var cycle = 0; cycle < cycles; cycle++)
        {
            time.Advance(TimeSpan.FromMilliseconds(CycleStepMs));
            coordinator.ExecuteSingleCycle();
        }
    }

    private static bool RunUntil(FakeTimeProvider time, ScanCoordinator coordinator, Func<bool> condition)
    {
        for (var cycle = 0; cycle < MaxCycles && !condition(); cycle++)
            RunCycles(time, coordinator, 1);

        return condition();
    }

    private static StateMachineInstance Station(WaferDicingSimulation simulation, string name) =>
        simulation.Coordinator.Stations.Single(station => station.Name == name);

    private static int CountSlots(WaferDicingTelemetrySnapshot telemetry, WaferSlotStatus status) =>
        telemetry.CassetteSlots.Count(slot => slot == status);

    private static int TransitionCount(StateMachineInstance machine, string fromNodeId, string port, string toNodeId) =>
        TransitionCount(machine.CaptureSnapshot().History, fromNodeId, port, toNodeId);

    private static int TransitionCount(
        IReadOnlyList<TransitionRecord> history,
        string fromNodeId,
        string port,
        string toNodeId) =>
        history.Count(record => record.FromNodeId == fromNodeId && record.Port == port && record.ToNodeId == toNodeId);
}
