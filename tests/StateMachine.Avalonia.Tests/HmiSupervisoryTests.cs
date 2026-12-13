using System.Diagnostics;
using System.Text.Json;
using AvaloniaTStateMachine.Simulation;
using AvaloniaTStateMachine.ViewModels;
using Microsoft.Extensions.Time.Testing;
using StateMachine.Core;
using StateMachine.Supervisory;
using Xunit;

namespace StateMachine.Avalonia.Tests;

/// <summary>
/// HMI Supervisory 整合行為測試：以 FakeTimeProvider + MainViewModel 驗證
/// 模式切換互鎖、整機生命週期（含 StepOnce 模式限制與 E-Stop 復歸）、
/// MakeCall 啟動／拒絕互鎖、警報中心投影與阻擋啟動互鎖（Raise/Ack/AckAll/Clear），
/// 以及 ShutdownAsync 冪等釋放。
/// </summary>
public sealed class HmiSupervisoryTests
{
    private static MainViewModel CreateViewModel(FakeTimeProvider time) => new(time);

    /// <summary>
    /// VM 指令為 IAsyncRelayCommand（Execute 不等待完成），
    /// 以輪詢觀測屬性變化確保指令鏈完整收斂後再進行下一步斷言。
    /// </summary>
    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(5);

        Assert.True(condition(), $"條件未於 {timeoutMs}ms 內滿足。");
    }

    private static void RunUntil(Func<bool> condition, ScanCoordinator coordinator, int maxCycles = 200)
    {
        for (var i = 0; i < maxCycles && !condition(); i++)
            coordinator.ExecuteSingleCycle();
    }

    [Fact]
    public async Task SetMode_OnlyAllowedInStandby_AndRejectionWritesFeedback()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            Assert.Equal(SystemState.Standby, vm.SystemState);
            Assert.Equal(SystemMode.Auto, vm.SystemMode);
            Assert.Null(vm.LastCommandFeedback);
            Assert.False(vm.HasCommandFeedback);

            // Standby：允許切換至 Manual
            vm.SetModeCommand.Execute(SystemMode.Manual);
            await WaitForAsync(() => vm.SystemMode == SystemMode.Manual);
            Assert.Null(vm.LastCommandFeedback);

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            // Running：切換被拒絕，模式維持 Manual 且寫入回饋
            vm.SetModeCommand.Execute(SystemMode.Maintenance);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Equal(SystemMode.Manual, vm.SystemMode);
            Assert.Contains("Standby", vm.LastCommandFeedback, StringComparison.Ordinal);
            Assert.True(vm.HasCommandFeedback);

            // ClearFeedbackCommand 清除回饋
            vm.ClearFeedbackCommand.Execute(null);
            Assert.Null(vm.LastCommandFeedback);
            Assert.False(vm.HasCommandFeedback);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Lifecycle_StartPauseStepRejectedInAutoResumeStop()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            vm.PauseCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Paused);

            // Auto 模式禁止 StepOnce：拒絕並寫入回饋，狀態維持 Paused
            vm.StepOnceCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Equal(SystemState.Paused, vm.SystemState);
            Assert.Contains("Manual", vm.LastCommandFeedback, StringComparison.Ordinal);

            vm.ClearFeedbackCommand.Execute(null);
            vm.ResumeCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            vm.StopCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Standby);
            Assert.Null(vm.LastCommandFeedback);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.PizzaOrder.State);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task StepOnce_AllowedInManualMode_AfterStandbyModeSwitch()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // dwell=0 需經掃描週期 DrainCommands 套用；此後 FakeTime 凍結下 StepElapsed 恆為 0，
            // StepOnce 時 Initialize（Dwell：0 >= 0）必推進到 WaitForCall，可確定性觀測。
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            // 模式切換僅限 Standby：先切 Manual 再啟動
            vm.SetModeCommand.Execute(SystemMode.Manual);
            await WaitForAsync(() => vm.SystemMode == SystemMode.Manual);

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            vm.PauseCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Paused);

            var historyBefore = vm.Simulation.PizzaOrder.CaptureSnapshot().History.Count;

            // Manual 模式：StepOnce 被接受，機台實際推進一個節點
            vm.StepOnceCommand.Execute(null);
            await WaitForAsync(() => vm.Simulation.PizzaOrder.CaptureSnapshot().History.Count > historyBefore);
            Assert.Null(vm.LastCommandFeedback);
            Assert.Equal(SystemState.Paused, vm.SystemState);
            Assert.Equal(MachineRunState.Paused, vm.Simulation.PizzaOrder.State);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task EmergencyStop_RequiresAcknowledgeBeforeReset_ReturnsToStandby()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            vm.TriggerEmergencyStopCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.EmergencyStopped);
            Assert.Null(vm.LastCommandFeedback);
            Assert.Equal(InterruptSignal.EStop, vm.Simulation.Coordinator.ActiveInterrupt);

            // E-Stop 升起 Critical 警報：未 Ack 前 Reset 被拒絕
            vm.ResetCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Equal(SystemState.EmergencyStopped, vm.SystemState);
            Assert.Contains("alarm", vm.LastCommandFeedback, StringComparison.OrdinalIgnoreCase);

            // Ack 全部警報後 Reset 成功，回到 Standby 且清除中斷鎖存
            var ack = await vm.SupervisoryHost.AcknowledgeAllAlarmsAsync();
            Assert.True(ack.IsAccepted);

            vm.ResetCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Standby);
            Assert.Null(vm.LastCommandFeedback);
            Assert.Equal(InterruptSignal.None, vm.Simulation.Coordinator.ActiveInterrupt);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task MakeCall_FromStandby_UsesSupervisoryStart_ThenEnqueuesCall()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);

            vm.MakeCallCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            Assert.Null(vm.LastCommandFeedback);

            // 來電已入隊：掃描週期驅動後完成存單與烘烤
            RunUntil(() => vm.Simulation.OrderStatus.OrdersSaved == 1, vm.Simulation.Coordinator);
            Assert.Equal(1, vm.Simulation.OrderStatus.OrdersSaved);
            Assert.True(vm.Simulation.ShopStatus.IncomingCallSequence >= 1);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task MakeCall_RejectedByBlockingAlarm_DoesNotStartOrEnqueue()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            var raised = await vm.SupervisoryHost.RaiseAlarmAsync(
                "Test", "BLOCKING", "Blocking alarm for interlock test.", AlarmSeverity.Error);
            Assert.NotNull(raised);

            vm.MakeCallCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);

            // 啟動被拒：狀態維持 Standby、機台未啟動、來電未入隊
            Assert.Equal(SystemState.Standby, vm.SystemState);
            Assert.Contains("blocking", vm.LastCommandFeedback, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.PizzaOrder.State);
            Assert.Equal(0, vm.Simulation.ShopStatus.IncomingCallSequence);

            RunUntil(() => false, vm.Simulation.Coordinator, maxCycles: 5);
            Assert.Equal(0, vm.Simulation.OrderStatus.OrdersSaved);
            Assert.Equal(0, vm.Simulation.ShopStatus.IncomingCallSequence);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task RaiseWarningAndBlockingCommands_ProjectToActiveAlarmsAndCount()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            Assert.Empty(vm.ActiveAlarms);
            Assert.Empty(vm.AlarmHistory);
            Assert.Equal(0, vm.ActiveAlarmCount);
            Assert.False(vm.HasActiveAlarms);

            // 示範 Warning 警報：投影至 ActiveAlarms，不進歷史
            vm.RaiseWarningAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1);

            var warning = Assert.Single(vm.ActiveAlarms);
            Assert.Equal("HMI", warning.Source);
            Assert.Equal("DEMO_WARN", warning.Code);
            Assert.Equal(AlarmSeverity.Warning, warning.Severity);
            Assert.Equal(AlarmState.ActiveUnacknowledged, warning.State);
            Assert.Empty(vm.AlarmHistory);
            Assert.True(vm.HasActiveAlarms);

            // 示範 Blocking 警報：疊加為第二筆活動警報
            vm.RaiseBlockingAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 2);

            Assert.Contains(vm.ActiveAlarms, a => a.Code == "DEMO_WARN" && a.Severity == AlarmSeverity.Warning);
            Assert.Contains(vm.ActiveAlarms,
                a => a.Code == "DEMO_BLOCK" && a.Severity == AlarmSeverity.Error);
            Assert.Empty(vm.AlarmHistory);
            Assert.Null(vm.LastCommandFeedback);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task RaiseBlockingAlarm_RejectsStartAndMakeCall_KeepsCoordinatorIdle()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.RaiseBlockingAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1);
            Assert.True(vm.HasActiveAlarms);

            // StartCommand 被拒絕：狀態維持 Standby
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Equal(SystemState.Standby, vm.SystemState);
            Assert.Contains("blocking", vm.LastCommandFeedback, StringComparison.OrdinalIgnoreCase);

            // MakeCallCommand 亦被拒絕：未偷啟動、來電未入隊
            vm.ClearFeedbackCommand.Execute(null);
            Assert.Null(vm.LastCommandFeedback);
            vm.MakeCallCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Equal(SystemState.Standby, vm.SystemState);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.PizzaOrder.State);
            Assert.Equal(0, vm.Simulation.ShopStatus.IncomingCallSequence);

            // 即便掃描週期運轉，機台仍維持 Idle 且無訂單產出
            RunUntil(() => false, vm.Simulation.Coordinator, maxCycles: 5);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.PizzaOrder.State);
            Assert.Equal(0, vm.Simulation.OrderStatus.OrdersSaved);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AcknowledgeThenClearBlockingAlarm_RestoresStartAndCompletesOrderAndBake()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // dwell=0 需經掃描週期 DrainCommands 套用，使 FakeTime 凍結下機台可確定性推進
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            vm.RaiseBlockingAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1);
            var alarmId = Assert.Single(vm.ActiveAlarms).AlarmId;

            // 阻擋警報存在：Start 被拒絕
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Equal(SystemState.Standby, vm.SystemState);

            // Ack：ActiveUnacknowledged -> ActiveAcknowledged（仍為活動，計數不變）
            vm.ClearFeedbackCommand.Execute(null);
            vm.AcknowledgeAlarmCommand.Execute(alarmId);
            await WaitForAsync(() => vm.ActiveAlarms.Any(
                a => a.AlarmId == alarmId && a.State == AlarmState.ActiveAcknowledged));
            Assert.Equal(1, vm.ActiveAlarmCount);
            Assert.Null(vm.LastCommandFeedback);

            // Clear：ActiveAcknowledged -> Cleared（移出 ActiveAlarms、轉入 AlarmHistory），計數歸零
            vm.ClearAlarmCommand.Execute(alarmId);
            await WaitForAsync(() => vm.ActiveAlarmCount == 0);
            Assert.Empty(vm.ActiveAlarms);
            Assert.False(vm.HasActiveAlarms);
            var cleared = Assert.Single(vm.AlarmHistory);
            Assert.Equal(alarmId, cleared.AlarmId);
            Assert.Equal("DEMO_BLOCK", cleared.Code);
            Assert.Equal(AlarmState.Cleared, cleared.State);
            Assert.NotNull(cleared.AcknowledgedAt);
            Assert.NotNull(cleared.ClearedAt);
            Assert.Null(vm.LastCommandFeedback);

            // 阻擋解除後 StartCommand 可正常啟動
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            Assert.Null(vm.LastCommandFeedback);

            // MakeCallCommand 入隊來電，掃描週期驅動後完成存單與烘烤
            vm.MakeCallCommand.Execute(null);
            RunUntil(() => vm.Simulation.CurrentTelemetry.PizzasBaked >= 1, vm.Simulation.Coordinator);
            Assert.Equal(SystemState.Running, vm.SystemState);
            Assert.Equal(1, vm.Simulation.ShopStatus.IncomingCallSequence);
            Assert.Equal(1, vm.Simulation.OrderStatus.OrdersSaved);
            Assert.Equal(1, vm.Simulation.CurrentTelemetry.PizzasBaked);
            Assert.NotNull(vm.Simulation.CurrentTelemetry.LastBakedReceipt);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AcknowledgeAllAlarmsCommand_AcknowledgesAllActiveAlarms()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.RaiseWarningAlarmCommand.Execute(null);
            vm.RaiseBlockingAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 2);
            Assert.All(vm.ActiveAlarms, a => Assert.Equal(AlarmState.ActiveUnacknowledged, a.State));

            // 批次確認：全部轉為 ActiveAcknowledged（仍為活動警報，等待清除）
            vm.AcknowledgeAllAlarmsCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarms.Count == 2 && vm.ActiveAlarms.All(
                a => a.State == AlarmState.ActiveAcknowledged));

            Assert.Equal(2, vm.ActiveAlarmCount);
            Assert.All(vm.ActiveAlarms, a => Assert.NotNull(a.AcknowledgedAt));
            Assert.Empty(vm.AlarmHistory);
            Assert.Null(vm.LastCommandFeedback);

            // 迴圈性：全部清除後（ActiveAcknowledged -> Cleared 直轉歷史），重新升起阻擋警報再 AckAll 仍正確
            vm.ClearAlarmCommand.Execute(vm.ActiveAlarms[0].AlarmId);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1);
            vm.ClearAlarmCommand.Execute(vm.ActiveAlarms[0].AlarmId);
            await WaitForAsync(() => vm.ActiveAlarmCount == 0);
            Assert.Equal(2, vm.AlarmHistory.Count);
            Assert.All(vm.AlarmHistory, a => Assert.Equal(AlarmState.Cleared, a.State));

            vm.RaiseBlockingAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1);
            vm.AcknowledgeAllAlarmsCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarms.Single().State == AlarmState.ActiveAcknowledged);
            Assert.Null(vm.LastCommandFeedback);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task AcknowledgeUnknownAlarm_WritesRejectionFeedback()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.AcknowledgeAlarmCommand.Execute(Guid.NewGuid());
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Contains("not found", vm.LastCommandFeedback, StringComparison.OrdinalIgnoreCase);

            // 拒絕回饋不影響警報投影：仍無活動警報
            Assert.Equal(0, vm.ActiveAlarmCount);
            Assert.Empty(vm.ActiveAlarms);
            Assert.Empty(vm.AlarmHistory);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task ShutdownAsync_IsIdempotentAndReleasesResourcesWithoutException()
    {
        var vm = CreateViewModel(new FakeTimeProvider());

        vm.StartScanLoop();
        await Task.Delay(50);

        await vm.ShutdownAsync();
        await vm.ShutdownAsync(); // 冪等：第二次呼叫為 no-op，不拋例外

        Assert.Equal(SystemState.Standby, vm.SystemState);
    }

    [Fact]
    public async Task BuildDiagnosticJson_ContainsSystemStateTelemetryStationsHistoryAndAlarmRecords()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // dwell=0 需經掃描週期 DrainCommands 套用，使 FakeTime 凍結下機台可確定性推進
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            vm.MakeCallCommand.Execute(null);

            // 驅動掃描週期至 CollectAddress 子機台活動中，驗證遞迴 activeSubMachine 匯出
            RunUntil(
                () => vm.Simulation.Coordinator.CurrentSnapshot?.Stations.Any(
                    s => s.ActiveSubMachine is not null) == true,
                vm.Simulation.Coordinator);

            using var document = JsonDocument.Parse(vm.BuildDiagnosticJson());
            var root = document.RootElement;

            // 整機狀態與模式（列舉轉字串）
            Assert.Equal(SystemState.Running.ToString(), root.GetProperty("systemState").GetString());
            Assert.Equal(SystemMode.Auto.ToString(), root.GetProperty("systemMode").GetString());
            Assert.Equal(JsonValueKind.String, root.GetProperty("exportedAtUtc").ValueKind);
            Assert.Equal(JsonValueKind.Number, root.GetProperty("droppedEventCount").ValueKind);

            // Pizza Shop 遙測
            var telemetry = root.GetProperty("telemetry");
            Assert.Equal(JsonValueKind.Number, telemetry.GetProperty("ordersSaved").ValueKind);
            Assert.Equal(JsonValueKind.Number, telemetry.GetProperty("pizzasBaked").ValueKind);
            Assert.True(telemetry.GetProperty("isOvenReady").ValueKind
                is JsonValueKind.True or JsonValueKind.False);
            Assert.Equal(JsonValueKind.String, telemetry.GetProperty("kitchenHandshakeState").ValueKind);
            Assert.True(telemetry.TryGetProperty("lastBakedReceipt", out _));

            // 各站快照：完整欄位 + 轉換歷程 + 遞迴子機台
            var stations = root.GetProperty("stations");
            Assert.Equal(JsonValueKind.Array, stations.ValueKind);
            Assert.Equal(2, stations.GetArrayLength());

            var pizzaOrder = stations.EnumerateArray().Single(s =>
                s.GetProperty("machineName").GetString() == "PizzaOrder");
            Assert.Equal(JsonValueKind.String, pizzaOrder.GetProperty("state").ValueKind);
            Assert.True(pizzaOrder.TryGetProperty("currentNodeId", out _));
            Assert.True(pizzaOrder.TryGetProperty("stepElapsedMs", out _));
            Assert.True(pizzaOrder.TryGetProperty("finalOutcome", out _));
            Assert.True(pizzaOrder.TryGetProperty("faultCode", out _));
            Assert.True(pizzaOrder.TryGetProperty("faultMessage", out _));
            Assert.True(pizzaOrder.TryGetProperty("abortReason", out _));

            var history = pizzaOrder.GetProperty("history");
            Assert.Equal(JsonValueKind.Array, history.ValueKind);
            Assert.True(history.GetArrayLength() > 0, "PizzaOrder 已流轉多節點，history 應非空。");
            var firstTransition = history.EnumerateArray().First();
            Assert.Equal(JsonValueKind.String, firstTransition.GetProperty("fromNodeId").ValueKind);
            Assert.True(firstTransition.TryGetProperty("port", out _));
            Assert.Equal(JsonValueKind.String, firstTransition.GetProperty("toNodeId").ValueKind);
            Assert.Equal(JsonValueKind.String, firstTransition.GetProperty("timestamp").ValueKind);

            var subMachine = pizzaOrder.GetProperty("activeSubMachine");
            Assert.Equal(JsonValueKind.Object, subMachine.ValueKind);
            Assert.Equal("AddressVerification", subMachine.GetProperty("machineName").GetString());
            Assert.Equal(JsonValueKind.String, subMachine.GetProperty("state").ValueKind);
            Assert.Equal(JsonValueKind.Array, subMachine.GetProperty("history").ValueKind);
            Assert.Equal(JsonValueKind.Null, subMachine.GetProperty("activeSubMachine").ValueKind);

            // 警報中心：尚未升起警報時活動與歷史皆為空陣列
            Assert.Equal(JsonValueKind.Array, root.GetProperty("activeAlarms").ValueKind);
            Assert.Equal(0, root.GetProperty("activeAlarms").GetArrayLength());
            Assert.Equal(JsonValueKind.Array, root.GetProperty("alarmHistory").ValueKind);
            Assert.Equal(0, root.GetProperty("alarmHistory").GetArrayLength());

            // 完成存單與烘烤，再升起／確認／清除 Warning 警報，第二次匯出驗證遙測與警報歷史
            RunUntil(() => vm.Simulation.CurrentTelemetry.PizzasBaked >= 1, vm.Simulation.Coordinator);

            vm.RaiseWarningAlarmCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1);
            var alarmId = Assert.Single(vm.ActiveAlarms).AlarmId;

            vm.AcknowledgeAlarmCommand.Execute(alarmId);
            await WaitForAsync(() => vm.ActiveAlarms.Any(
                a => a.AlarmId == alarmId && a.State == AlarmState.ActiveAcknowledged));

            vm.ClearAlarmCommand.Execute(alarmId);
            await WaitForAsync(() => vm.AlarmHistory.Count == 1 && vm.ActiveAlarmCount == 0);

            using var secondDocument = JsonDocument.Parse(vm.BuildDiagnosticJson());
            var secondRoot = secondDocument.RootElement;

            var secondTelemetry = secondRoot.GetProperty("telemetry");
            Assert.Equal(1, secondTelemetry.GetProperty("ordersSaved").GetInt64());
            Assert.Equal(1, secondTelemetry.GetProperty("pizzasBaked").GetInt64());
            Assert.Equal(JsonValueKind.String, secondTelemetry.GetProperty("lastBakedReceipt").ValueKind);

            Assert.Equal(0, secondRoot.GetProperty("activeAlarms").GetArrayLength());
            var alarmHistory = secondRoot.GetProperty("alarmHistory");
            Assert.Equal(1, alarmHistory.GetArrayLength());
            var alarm = alarmHistory.EnumerateArray().Single();
            Assert.Equal(alarmId, alarm.GetProperty("alarmId").GetGuid());
            Assert.Equal("HMI", alarm.GetProperty("source").GetString());
            Assert.Equal("DEMO_WARN", alarm.GetProperty("code").GetString());
            Assert.Equal("Warning", alarm.GetProperty("severity").GetString());
            Assert.Equal("Cleared", alarm.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Number, alarm.GetProperty("occurrenceCount").ValueKind);
            Assert.Equal(JsonValueKind.String, alarm.GetProperty("firstOccurredAt").ValueKind);
            Assert.Equal(JsonValueKind.String, alarm.GetProperty("acknowledgedAt").ValueKind);
            Assert.Equal(JsonValueKind.String, alarm.GetProperty("clearedAt").ValueKind);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task SelectedPage_ProducesAndAlarmsPausePolling_FlowMonitorResumesAndAppliesLatestSnapshot()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 預設 Production 頁：輪詢暫停
            Assert.Equal(HmiPage.Production, vm.SelectedPage);
            Assert.True(vm.IsProductionPage);
            Assert.False(vm.IsFlowMonitorPage);
            Assert.False(vm.IsAlarmsPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);

            // 將機台 Drive 至 Running 並發布一次快照，供切頁瞬間套用高亮
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            var currentNodeId = vm.Simulation.Coordinator.CurrentSnapshot?.Stations
                .Single(s => s.MachineName == "PizzaOrder").CurrentNodeId;
            Assert.NotNull(currentNodeId);

            // 切至 FlowMonitor：輪詢恢復、計時器運行，且立即套用最新快照高亮當前節點
            vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
            Assert.Equal(HmiPage.FlowMonitor, vm.SelectedPage);
            Assert.True(vm.IsFlowMonitorPage);
            Assert.False(vm.IsProductionPage);
            Assert.False(vm.Workspace.IsPollingPaused);
            Assert.True(vm.Workspace.IsPollingActive);

            var pizzaDoc = vm.Workspace.Documents.Single(d => d.Name == "PizzaOrder");
            Assert.True(pizzaDoc.Nodes.Single(n => n.Id == currentNodeId).IsActive);

            // 切至 Alarms：恢復暫停
            vm.SelectPageCommand.Execute(HmiPage.Alarms);
            Assert.Equal(HmiPage.Alarms, vm.SelectedPage);
            Assert.True(vm.IsAlarmsPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);

            // 切回 Production：維持暫停；冪等：重複選取相同分頁不抛例外
            vm.SelectPageCommand.Execute(HmiPage.Production);
            Assert.True(vm.IsProductionPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);

            vm.SelectPageCommand.Execute(HmiPage.Production);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }
}
