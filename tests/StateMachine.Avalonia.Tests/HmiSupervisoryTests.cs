using System.Diagnostics;
using System.Text.Json;
using AvaloniaTStateMachine.Simulation;
using AvaloniaTStateMachine.ViewModels;
using Microsoft.Extensions.Time.Testing;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using StateMachine.Supervisory;
using Xunit;

namespace StateMachine.Avalonia.Tests;

/// <summary>
/// HMI Supervisory 整合行為測試：以 FakeTimeProvider + MainViewModel 驗證
/// 模式切換互鎖、整機生命週期（含 StepOnce 模式限制與 E-Stop 復歸）、
/// MakeCall 啟動／拒絕互鎖、警報中心投影與阻擋啟動互鎖（Raise/Ack/AckAll/Clear）、
/// 模式／語意狀態旗標同步、站別摘要投影、廚房故障注入互鎖與 OVEN_OVERHEAT 跨站聯動復歸，
/// 雙工作區隔離（Workspace 恆唯讀監控、DesignerWorkspace 離線設計）與分頁輪詢暫停，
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
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                if (condition())
                    return;
            }
            catch (InvalidOperationException)
            {
                // 警報集合由指令完成 continuation 於背景執行緒原地重建；枚舉撞上版本變更時於下一輪重試。
            }

            await Task.Delay(5);
        }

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

        // 兩個工作區皆已釋放：輪詢不再運行
        Assert.False(vm.Workspace.IsPollingActive);
        Assert.False(vm.DesignerWorkspace.IsPollingActive);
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
    public async Task SelectedPage_StartsOnControlPanelWithPollingPaused_FlowMonitorResumesAndAppliesSnapshot()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 預設 ControlPanel 主頁：流程圖畫布輪詢暫停
            Assert.Equal(HmiPage.ControlPanel, vm.SelectedPage);
            Assert.True(vm.IsControlPanelPage);
            Assert.False(vm.IsFlowMonitorPage);
            Assert.False(vm.IsAlarmsPage);
            Assert.False(vm.IsDesignerPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);

            // 切換 ToggleAlarmsPage：Alarms ⇄ ControlPanel，輪詢維持暫停
            vm.ToggleAlarmsPageCommand.Execute(null);
            Assert.Equal(HmiPage.Alarms, vm.SelectedPage);
            Assert.True(vm.IsAlarmsPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            vm.ToggleAlarmsPageCommand.Execute(null);
            Assert.Equal(HmiPage.ControlPanel, vm.SelectedPage);
            Assert.True(vm.Workspace.IsPollingPaused);

            // 切至 Designer（ToggleDesignerPage）：同樣暫停輪詢
            vm.ToggleDesignerPageCommand.Execute(null);
            Assert.Equal(HmiPage.Designer, vm.SelectedPage);
            Assert.True(vm.IsDesignerPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);

            // 於暫停期間將機台 Drive 至 Running 並發布新快照，供切入 FlowMonitor 瞬間套用高亮
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            var currentNodeId = vm.Simulation.Coordinator.CurrentSnapshot?.Stations
                .Single(s => s.MachineName == "PizzaOrder").CurrentNodeId;
            Assert.NotNull(currentNodeId);

            // ToggleFlowMonitorPage：切入 FlowMonitor 後輪詢恢復、計時器運行，且立即套用最新快照高亮當前節點
            vm.ToggleFlowMonitorPageCommand.Execute(null);
            Assert.Equal(HmiPage.FlowMonitor, vm.SelectedPage);
            Assert.True(vm.IsFlowMonitorPage);
            Assert.False(vm.IsControlPanelPage);
            Assert.False(vm.Workspace.IsPollingPaused);
            Assert.True(vm.Workspace.IsPollingActive);

            var pizzaDoc = vm.Workspace.Documents.Single(d => d.Name == "PizzaOrder");
            Assert.True(pizzaDoc.Nodes.Single(n => n.Id == currentNodeId).IsActive);

            // ReturnToControlPanelCommand 回到主控台並暫停輪詢
            vm.ReturnToControlPanelCommand.Execute(null);
            Assert.Equal(HmiPage.ControlPanel, vm.SelectedPage);
            Assert.True(vm.IsControlPanelPage);
            Assert.True(vm.Workspace.IsPollingPaused);
            Assert.False(vm.Workspace.IsPollingActive);

            // 冪等：重複選取相同分頁不拋例外且維持輪詢狀態
            vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
            Assert.False(vm.Workspace.IsPollingPaused);
            vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
            Assert.False(vm.Workspace.IsPollingPaused);
            Assert.True(vm.Workspace.IsPollingActive);

            vm.ToggleFlowMonitorPageCommand.Execute(null);
            Assert.Equal(HmiPage.ControlPanel, vm.SelectedPage);
            Assert.True(vm.Workspace.IsPollingPaused);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task ModeAndSemanticStateFlags_SyncWithSystemModeAndState()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 預設 Auto + Standby：僅 Auto 旗標為真，狀態旗標全否
            Assert.Equal(SystemMode.Auto, vm.SystemMode);
            Assert.True(vm.IsAutoMode);
            Assert.False(vm.IsManualMode);
            Assert.False(vm.IsMaintenanceMode);
            Assert.False(vm.IsSystemRunning);
            Assert.False(vm.IsSystemPaused);
            Assert.False(vm.IsSystemFaultOrEStop);

            vm.SetModeCommand.Execute(SystemMode.Manual);
            await WaitForAsync(() => vm.SystemMode == SystemMode.Manual);
            Assert.True(vm.IsManualMode);
            Assert.False(vm.IsAutoMode);

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            Assert.True(vm.IsSystemRunning);
            Assert.False(vm.IsSystemPaused);
            Assert.False(vm.IsSystemFaultOrEStop);

            vm.PauseCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Paused);
            Assert.True(vm.IsSystemPaused);
            Assert.False(vm.IsSystemRunning);

            vm.ResumeCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            Assert.True(vm.IsSystemRunning);

            // E-Stop：FaultOrEStop 旗標涵蓋 EmergencyStopped
            vm.TriggerEmergencyStopCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.EmergencyStopped);
            Assert.True(vm.IsSystemFaultOrEStop);
            Assert.False(vm.IsSystemRunning);
            Assert.False(vm.IsSystemPaused);

            var ack = await vm.SupervisoryHost.AcknowledgeAllAlarmsAsync();
            Assert.True(ack.IsAccepted);

            vm.ResetCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Standby);
            Assert.False(vm.IsSystemFaultOrEStop);
            Assert.False(vm.IsSystemRunning);
            Assert.False(vm.IsSystemPaused);

            // 回到 Standby 後切換 Maintenance：三者互斥
            vm.SetModeCommand.Execute(SystemMode.Maintenance);
            await WaitForAsync(() => vm.SystemMode == SystemMode.Maintenance);
            Assert.True(vm.IsMaintenanceMode);
            Assert.False(vm.IsAutoMode);
            Assert.False(vm.IsManualMode);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task StationSummaryTexts_ProjectStationStateNodeIdAndBakedReceipt()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 初始（無掃描快照、無回執）：站別退回 Idle、回執預設 "None yet"
            Assert.Equal("PizzaOrder: Idle", vm.PizzaOrderStatusText);
            Assert.Equal("Kitchen: Idle", vm.KitchenStatusText);
            Assert.Equal("None yet", vm.LastBakedReceiptText);

            // dwell=0 需經掃描週期 DrainCommands 套用；此後快照已發布但機台仍 Idle（無當前節點）
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            vm.RefreshTelemetry();
            Assert.Equal("PizzaOrder: Idle", vm.PizzaOrderStatusText);
            Assert.Equal("Kitchen: Idle", vm.KitchenStatusText);

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            vm.RefreshTelemetry();

            // 有快照：含狀態與當前節點 ID
            Assert.Equal("PizzaOrder: Running @ WaitForCall", vm.PizzaOrderStatusText);
            Assert.Equal("Kitchen: Running @ WaitOrder", vm.KitchenStatusText);
            Assert.Equal("None yet", vm.LastBakedReceiptText);

            // 完成一筆訂單烘烤後：回執摘要更新，兩站迴圈回到待機節點
            vm.MakeCallCommand.Execute(null);
            RunUntil(() => vm.Simulation.CurrentTelemetry.PizzasBaked >= 1, vm.Simulation.Coordinator);
            RunUntil(() => vm.Simulation.PizzaOrder.CurrentNodeId == "WaitForCall", vm.Simulation.Coordinator);
            vm.RefreshTelemetry();

            Assert.Equal("PizzaOrder: Running @ WaitForCall", vm.PizzaOrderStatusText);
            Assert.Equal("Kitchen: Running @ WaitOrder", vm.KitchenStatusText);
            Assert.Equal("Pizza #1 baked", vm.LastBakedReceiptText);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task InjectKitchenFault_OutsideRunning_IsRejectedWithoutSettingFaultFlag()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            // Standby：拒絕並寫入回饋，故障旗標未設定且掃描週期不消費任何殘留命令
            vm.InjectKitchenFaultCommand.Execute(null);
            Assert.NotNull(vm.LastCommandFeedback);
            Assert.Contains("Running", vm.LastCommandFeedback, StringComparison.Ordinal);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);

            RunUntil(() => false, vm.Simulation.Coordinator, maxCycles: 5);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.KitchenStation.State);

            // Paused：同樣拒絕，故障旗標維持 false、站別未被觸發
            vm.ClearFeedbackCommand.Execute(null);
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            vm.PauseCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Paused);

            vm.InjectKitchenFaultCommand.Execute(null);
            Assert.NotNull(vm.LastCommandFeedback);
            Assert.Contains("Running", vm.LastCommandFeedback, StringComparison.Ordinal);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);

            RunUntil(() => false, vm.Simulation.Coordinator, maxCycles: 5);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);
            Assert.Equal(MachineRunState.Paused, vm.Simulation.KitchenStation.State);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task InjectKitchenFault_DuringRunning_FaultsKitchen_CascadesAbort_RecoversAfterAckAndReset()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            // 點餐推進至 Kitchen 烘烤握手（BakePizza）
            vm.MakeCallCommand.Execute(null);
            RunUntil(() => vm.Simulation.KitchenHandshake.State == HandshakeState.Busy, vm.Simulation.Coordinator);
            Assert.Equal("BakePizza", vm.Simulation.KitchenStation.CurrentNodeId);

            // Running 中注入：命令接受、回饋清空；旗標僅入隊，尚待下個 Scan 週期套用
            vm.InjectKitchenFaultCommand.Execute(null);
            Assert.Null(vm.LastCommandFeedback);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);

            // 下個 Scan 週期：DrainCommands 套用旗標，BakePizza 回傳 OVEN_OVERHEAT
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            Assert.True(vm.Simulation.ShopStatus.KitchenFaultRequested);
            Assert.Equal(MachineRunState.Faulted, vm.Simulation.KitchenStation.State);
            Assert.Equal("OVEN_OVERHEAT", vm.Simulation.KitchenStation.FaultCode);

            // FaultPolicy.AbortOtherStations：PizzaOrder 同週期級聯 Abort
            Assert.Equal(MachineRunState.Aborted, vm.Simulation.PizzaOrder.State);

            // SupervisoryHost 異步切入 Faulted 並升起阻擋警報
            await WaitForAsync(() => vm.SupervisoryHost.CurrentSnapshot.State == SystemState.Faulted);
            vm.RefreshTelemetry();
            Assert.Equal(SystemState.Faulted, vm.SystemState);
            Assert.True(vm.IsSystemFaultOrEStop);
            Assert.Equal(1, vm.ActiveAlarmCount);
            Assert.True(vm.HasActiveAlarms);

            var alarm = Assert.Single(vm.SupervisoryHost.CurrentSnapshot.ActiveAlarms);
            Assert.Equal("KitchenStation", alarm.Source);
            Assert.Equal("OVEN_OVERHEAT", alarm.Code);
            Assert.Equal(AlarmSeverity.Error, alarm.Severity);
            Assert.Equal(AlarmState.ActiveUnacknowledged, alarm.State);

            // 阻擋警報未 Ack 前 Reset 被拒絕
            vm.ResetCommand.Execute(null);
            await WaitForAsync(() => vm.LastCommandFeedback is not null);
            Assert.Contains("Acknowledge", vm.LastCommandFeedback, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(SystemState.Faulted, vm.SystemState);

            // Ack All + Reset 復歸：KitchenFaultRequested 清零、兩站回到 Idle、警報轉入歷史
            vm.ClearFeedbackCommand.Execute(null);
            vm.AcknowledgeAllAlarmsCommand.Execute(null);
            await WaitForAsync(() => vm.ActiveAlarmCount == 1 && vm.ActiveAlarms.All(
                a => a.State == AlarmState.ActiveAcknowledged));
            Assert.Null(vm.LastCommandFeedback);

            vm.ResetCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Standby);
            Assert.Null(vm.LastCommandFeedback);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.KitchenStation.State);
            Assert.Equal(MachineRunState.Idle, vm.Simulation.PizzaOrder.State);
            Assert.Equal(0, vm.ActiveAlarmCount);
            var cleared = Assert.Single(vm.AlarmHistory);
            Assert.Equal("OVEN_OVERHEAT", cleared.Code);
            Assert.Equal(AlarmState.Cleared, cleared.State);

            // 復歸後可正常 Start 並完成訂單烘烤（不會立即重演故障）
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);

            vm.MakeCallCommand.Execute(null);
            RunUntil(() => vm.Simulation.CurrentTelemetry.PizzasBaked >= 1, vm.Simulation.Coordinator);
            Assert.Equal(1, vm.Simulation.CurrentTelemetry.PizzasBaked);
            Assert.Equal("Pizza #1 baked", vm.Simulation.CurrentTelemetry.LastBakedReceipt);
            Assert.Equal(SystemState.Running, vm.SystemState);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task InjectKitchenFault_WhileWaitingForOrder_FaultsKitchenWithoutActiveOrder()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            Assert.Equal("WaitForCall", vm.Simulation.PizzaOrder.CurrentNodeId);
            Assert.Equal("WaitOrder", vm.Simulation.KitchenStation.CurrentNodeId);

            // 無訂單時注入：WaitOrder 即偵測故障旗標並升起 OVEN_OVERHEAT
            vm.InjectKitchenFaultCommand.Execute(null);
            Assert.Null(vm.LastCommandFeedback);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            Assert.Equal(MachineRunState.Faulted, vm.Simulation.KitchenStation.State);
            Assert.Equal("OVEN_OVERHEAT", vm.Simulation.KitchenStation.FaultCode);
            Assert.Equal(MachineRunState.Aborted, vm.Simulation.PizzaOrder.State);
            Assert.Equal(0, vm.Simulation.OrderStatus.OrdersSaved);

            await WaitForAsync(() => vm.SupervisoryHost.CurrentSnapshot.State == SystemState.Faulted);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task MakeCall_UsesAuthoritativeHostState_WhenCachedSystemStateIsStale()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            // 情境 A：快取仍為 Running，但實際已轉入 Paused -> 不應入隊來電
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            var paused = await vm.SupervisoryHost.PauseAsync();
            Assert.True(paused.IsAccepted);
            Assert.Equal(SystemState.Running, vm.SystemState);

            await vm.MakeCallCommand.ExecuteAsync(null);
            RunUntil(() => false, vm.Simulation.Coordinator, maxCycles: 5);
            Assert.Equal(0, vm.Simulation.ShopStatus.IncomingCallSequence);
            Assert.Equal(0, vm.Simulation.OrderStatus.OrdersSaved);

            // 情境 B：快取仍為 Standby，但實際已啟動為 Running -> 應直接入隊且不報重複 Start 錯誤
            var stopped = await vm.SupervisoryHost.StopAsync();
            Assert.True(stopped.IsAccepted);
            vm.RefreshTelemetry();
            Assert.Equal(SystemState.Standby, vm.SystemState);

            var started = await vm.SupervisoryHost.StartAsync();
            Assert.True(started.IsAccepted);
            Assert.Equal(SystemState.Standby, vm.SystemState);

            await vm.MakeCallCommand.ExecuteAsync(null);
            Assert.Null(vm.LastCommandFeedback);
            Assert.Equal(SystemState.Running, vm.SystemState);

            RunUntil(() => vm.Simulation.CurrentTelemetry.PizzasBaked >= 1, vm.Simulation.Coordinator);
            Assert.Equal(1, vm.Simulation.OrderStatus.OrdersSaved);
            Assert.Equal(1, vm.Simulation.CurrentTelemetry.PizzasBaked);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task InjectKitchenFault_UsesAuthoritativeHostState_WhenCachedSystemStateIsStale()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            // 情境 A：快取仍為 Standby，但實際已 Running -> 應允許注入故障
            var started = await vm.SupervisoryHost.StartAsync();
            Assert.True(started.IsAccepted);
            Assert.Equal(SystemState.Standby, vm.SystemState);

            vm.InjectKitchenFaultCommand.Execute(null);
            Assert.Null(vm.LastCommandFeedback);

            vm.Simulation.Coordinator.ExecuteSingleCycle();
            Assert.True(vm.Simulation.ShopStatus.KitchenFaultRequested);
            Assert.Equal(MachineRunState.Faulted, vm.Simulation.KitchenStation.State);
            Assert.Equal("OVEN_OVERHEAT", vm.Simulation.KitchenStation.FaultCode);

            // 復歸至 Standby，再驗證相反方向
            await WaitForAsync(() => vm.SupervisoryHost.CurrentSnapshot.State == SystemState.Faulted);
            await vm.SupervisoryHost.AcknowledgeAllAlarmsAsync();
            vm.ResetCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Standby);

            // 情境 B：快取仍為 Running，但實際已 Paused -> 應拒絕注入並提示 Paused
            vm.StartCommand.Execute(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);

            var paused = await vm.SupervisoryHost.PauseAsync();
            Assert.True(paused.IsAccepted);
            Assert.Equal(SystemState.Running, vm.SystemState);

            vm.InjectKitchenFaultCommand.Execute(null);
            Assert.NotNull(vm.LastCommandFeedback);
            Assert.Contains("Paused", vm.LastCommandFeedback, StringComparison.Ordinal);
            Assert.False(vm.Simulation.ShopStatus.KitchenFaultRequested);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task CommandCanExecute_AndBlockedReasons_TrackLifecycleModeAndStandbyStepStart()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            // 1. Standby + Auto：Start / MakeCall / Manual / Maintenance / E-STOP 可點，其餘停用
            Assert.True(vm.StartCommand.CanExecute(null));
            Assert.True(vm.MakeCallCommand.CanExecute(null));
            Assert.False(vm.SetModeCommand.CanExecute(SystemMode.Auto));
            Assert.True(vm.SetModeCommand.CanExecute(SystemMode.Manual));
            Assert.True(vm.SetModeCommand.CanExecute(SystemMode.Maintenance));
            Assert.True(vm.TriggerEmergencyStopCommand.CanExecute(null));
            Assert.False(vm.PauseCommand.CanExecute(null));
            Assert.False(vm.ResumeCommand.CanExecute(null));
            Assert.False(vm.StepOnceCommand.CanExecute(null));
            Assert.False(vm.StopCommand.CanExecute(null));
            Assert.False(vm.ResetCommand.CanExecute(null));
            Assert.False(vm.InjectKitchenFaultCommand.CanExecute(null));
            Assert.Contains("Manual", vm.StepOnceBlockedReason, StringComparison.Ordinal);
            Assert.Contains("Auto", vm.AutoModeBlockedReason, StringComparison.Ordinal);
            Assert.Contains("Running", vm.InjectKitchenFaultBlockedReason, StringComparison.Ordinal);

            // 2. Standby + Manual：StepOnce 立即可點
            await vm.SetModeCommand.ExecuteAsync(SystemMode.Manual);
            Assert.True(vm.StepOnceCommand.CanExecute(null));
            Assert.Null(vm.StepOnceBlockedReason);
            Assert.False(vm.SetModeCommand.CanExecute(SystemMode.Manual));
            Assert.True(vm.SetModeCommand.CanExecute(SystemMode.Auto));

            // 3. 直接按 StepOnce：原子進入 Paused，不經過 Running
            await vm.StepOnceCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.Paused, vm.SystemState);
            Assert.Equal(MachineRunState.Paused, vm.Simulation.PizzaOrder.State);
            Assert.Equal("Initialize", vm.Simulation.PizzaOrder.CurrentNodeId);
            Assert.False(vm.StartCommand.CanExecute(null));
            Assert.False(vm.PauseCommand.CanExecute(null));
            Assert.True(vm.ResumeCommand.CanExecute(null));
            Assert.True(vm.StepOnceCommand.CanExecute(null));
            Assert.True(vm.StopCommand.CanExecute(null));
            Assert.True(vm.MakeCallCommand.CanExecute(null));
            Assert.False(vm.SetModeCommand.CanExecute(SystemMode.Auto));

            // 再按一次 StepOnce 推進到 WaitForCall
            await vm.StepOnceCommand.ExecuteAsync(null);
            Assert.Equal("WaitForCall", vm.Simulation.PizzaOrder.CurrentNodeId);

            // 4. Resume 進入 Running：Start / StepOnce / Resume / Reset / SetMode 全停用
            await vm.ResumeCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.Running, vm.SystemState);
            Assert.False(vm.StartCommand.CanExecute(null));
            Assert.True(vm.PauseCommand.CanExecute(null));
            Assert.False(vm.ResumeCommand.CanExecute(null));
            Assert.False(vm.StepOnceCommand.CanExecute(null));
            Assert.True(vm.StopCommand.CanExecute(null));
            Assert.True(vm.MakeCallCommand.CanExecute(null));
            Assert.True(vm.InjectKitchenFaultCommand.CanExecute(null));
            Assert.Null(vm.InjectKitchenFaultBlockedReason);

            // 5. E-STOP 進入 EmergencyStopped：E-STOP 自身也停用，未 Ack 前 Reset 停用
            await vm.TriggerEmergencyStopCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.EmergencyStopped, vm.SystemState);
            Assert.False(vm.TriggerEmergencyStopCommand.CanExecute(null));
            Assert.Contains("EmergencyStopped", vm.EmergencyStopBlockedReason, StringComparison.Ordinal);
            Assert.False(vm.ResetCommand.CanExecute(null));
            Assert.Contains("Acknowledge", vm.ResetBlockedReason, StringComparison.OrdinalIgnoreCase);

            // 6. Ack All 後 Reset 可點，Reset 回到 Standby
            await vm.AcknowledgeAllAlarmsCommand.ExecuteAsync(null);
            Assert.True(vm.ResetCommand.CanExecute(null));
            Assert.Null(vm.ResetBlockedReason);

            await vm.ResetCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.Standby, vm.SystemState);
            Assert.True(vm.StartCommand.CanExecute(null));
            Assert.True(vm.TriggerEmergencyStopCommand.CanExecute(null));
            Assert.False(vm.ResetCommand.CanExecute(null));
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task BlockingAlarm_InStandbyManual_DisablesStartStepMakeCall_UntilCleared()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            await vm.SetModeCommand.ExecuteAsync(SystemMode.Manual);
            Assert.True(vm.StartCommand.CanExecute(null));
            Assert.True(vm.StepOnceCommand.CanExecute(null));
            Assert.True(vm.MakeCallCommand.CanExecute(null));

            await vm.RaiseBlockingAlarmCommand.ExecuteAsync(null);
            Assert.False(vm.StartCommand.CanExecute(null));
            Assert.False(vm.StepOnceCommand.CanExecute(null));
            Assert.False(vm.MakeCallCommand.CanExecute(null));
            Assert.Contains("blocking", vm.StartBlockedReason, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("blocking", vm.StepOnceBlockedReason, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("blocking", vm.MakeCallBlockedReason, StringComparison.OrdinalIgnoreCase);

            var alarmId = Assert.Single(vm.ActiveAlarms).AlarmId;
            await vm.AcknowledgeAlarmCommand.ExecuteAsync(alarmId);
            await vm.ClearAlarmCommand.ExecuteAsync(alarmId);

            Assert.True(vm.StartCommand.CanExecute(null));
            Assert.True(vm.StepOnceCommand.CanExecute(null));
            Assert.True(vm.MakeCallCommand.CanExecute(null));
            Assert.Null(vm.StartBlockedReason);
            Assert.Null(vm.StepOnceBlockedReason);
            Assert.Null(vm.MakeCallBlockedReason);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task StepOnce_WithDefaultDwell_AdvancesPastInitializeWithoutGettingStuck()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 保留預設 StepDwellMs=350ms 且不推進 FakeTime，驗證 StepOnce 可單步跨過所有 dwell 節點
            Assert.Equal(ShopControlInterlock.DefaultStepDwellMs, vm.Simulation.ShopStatus.StepDwellMs);

            await vm.SetModeCommand.ExecuteAsync(SystemMode.Manual);
            await vm.StepOnceCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.Paused, vm.SystemState);
            Assert.Equal("Initialize", vm.Simulation.PizzaOrder.CurrentNodeId);

            await vm.StepOnceCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.Paused, vm.SystemState);
            Assert.Equal("WaitForCall", vm.Simulation.PizzaOrder.CurrentNodeId);
            Assert.True(vm.MakeCallCommand.CanExecute(null));

            await vm.MakeCallCommand.ExecuteAsync(null);
            Assert.Equal(SystemState.Paused, vm.SystemState);

            await vm.StepOnceCommand.ExecuteAsync(null);
            Assert.Equal("GreetCaller", vm.Simulation.PizzaOrder.CurrentNodeId);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task Workspace_RemainsReadOnlyMonitor_AllStates_DesignerWorkspaceStaysOfflineDesign()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // Standby：不再依 SystemState 解鎖；Workspace 恆定唯讀監控，無法切入 Design
            Assert.Equal(SystemState.Standby, vm.SystemState);
            Assert.True(vm.Workspace.IsReadOnlyMonitor);
            Assert.Equal(EditorMode.Monitor, vm.Workspace.EditorMode);
            vm.Workspace.EditorMode = EditorMode.Design;
            Assert.Equal(EditorMode.Monitor, vm.Workspace.EditorMode);
            Assert.True(vm.Workspace.IsMonitorMode);
            Assert.False(vm.Workspace.IsExecutionToolbarVisible);

            // DesignerWorkspace：離線設計，不受整機狀態影響
            Assert.False(vm.DesignerWorkspace.IsReadOnlyMonitor);
            Assert.Equal(EditorMode.Design, vm.DesignerWorkspace.EditorMode);
            Assert.True(vm.DesignerWorkspace.IsDesignMode);
            Assert.False(vm.DesignerWorkspace.ShowExecutionControls);

            // Running：兩工作區設定不變
            await vm.StartCommand.ExecuteAsync(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            Assert.True(vm.Workspace.IsReadOnlyMonitor);
            Assert.Equal(EditorMode.Monitor, vm.Workspace.EditorMode);
            Assert.False(vm.DesignerWorkspace.IsReadOnlyMonitor);
            Assert.True(vm.DesignerWorkspace.IsDesignMode);

            // 回到 Standby：Workspace 仍恆鎖唯讀監控
            await vm.StopCommand.ExecuteAsync(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Standby);
            Assert.True(vm.Workspace.IsReadOnlyMonitor);
            vm.Workspace.EditorMode = EditorMode.Design;
            Assert.Equal(EditorMode.Monitor, vm.Workspace.EditorMode);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task DesignerWorkspace_PresloadsIndependentTemplateCopies_EditsDoNotAffectOnline()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 預載 3 台範本定義複本：名稱集合相同但皆為獨立實例
            Assert.Equal(3, vm.DesignerWorkspace.Documents.Count);
            Assert.Equal(
                vm.Workspace.Documents.Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal),
                vm.DesignerWorkspace.Documents.Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal));

            foreach (var designerDoc in vm.DesignerWorkspace.Documents)
            {
                Assert.True(designerDoc.IsDesignMode);
                var onlineDoc = vm.Workspace.Documents.Single(d => d.Name == designerDoc.Name);
                Assert.NotSame(onlineDoc, designerDoc);
                Assert.False(onlineDoc.IsDesignMode);
            }

            // 設計編輯僅影響 DesignerWorkspace 複本
            var designerPizza = vm.DesignerWorkspace.Documents.Single(d => d.Name == "PizzaOrder");
            var onlinePizza = vm.Workspace.Documents.Single(d => d.Name == "PizzaOrder");
            var designerNodeCount = designerPizza.Nodes.Count;
            var onlineNodeCount = onlinePizza.Nodes.Count;
            designerPizza.AddNode(NodeKind.Step);
            Assert.Equal(designerNodeCount + 1, designerPizza.Nodes.Count);
            Assert.Equal(onlineNodeCount, onlinePizza.Nodes.Count);

            // DesignerWorkspace 未掛載 ScanCoordinator：線上掃描與設計工作區完全隔離
            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            await vm.StartCommand.ExecuteAsync(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            Assert.Equal("WaitForCall", vm.Simulation.PizzaOrder.CurrentNodeId);

            Assert.False(vm.DesignerWorkspace.IsPollingActive);
            Assert.Equal(0L, vm.DesignerWorkspace.TickCount);
            Assert.DoesNotContain(designerPizza.Nodes, n => n.IsActive);
            Assert.Equal(onlineNodeCount, onlinePizza.Nodes.Count);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }

    [Fact]
    public async Task ControlPanelTelemetry_ProjectsStationsSubMachineInterlockRecentActivityAndScanMetrics()
    {
        var vm = CreateViewModel(new FakeTimeProvider());
        try
        {
            // 快照為 null 時安全退回預設值
            Assert.Equal(MachineRunState.Idle, vm.PizzaOrderState);
            Assert.Equal("Idle", vm.PizzaOrderNodeText);
            Assert.Equal("--", vm.PizzaOrderStepElapsedText);
            Assert.False(vm.HasPizzaOrderFault);
            Assert.False(vm.AddressSubMachineActive);
            Assert.Equal("Standby", vm.AddressSubMachineText);
            Assert.Equal("Idle", vm.KitchenHandshakeStateText);
            Assert.False(vm.IsOvenReady);
            Assert.Equal("BUSY / OFF", vm.OvenInterlockText);
            Assert.Equal(MachineRunState.Idle, vm.KitchenState);
            Assert.Equal("Idle", vm.KitchenNodeText);
            Assert.Empty(vm.RecentActivity);
            Assert.False(vm.HasRecentActivity);
            Assert.Equal("0.00 ms", vm.LastScanTimeText);
            Assert.Equal("0", vm.TickCountText);
            Assert.Equal("None", vm.ActiveInterruptText);

            vm.Simulation.SetStepDwellMs(0);
            vm.Simulation.Coordinator.ExecuteSingleCycle();

            await vm.StartCommand.ExecuteAsync(null);
            await WaitForAsync(() => vm.SystemState == SystemState.Running);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            vm.RefreshTelemetry();

            Assert.True(vm.IsPizzaOrderRunning);
            Assert.Equal("WaitForCall", vm.PizzaOrderNodeText);
            Assert.True(vm.IsKitchenRunning);
            Assert.Equal("WaitOrder", vm.KitchenNodeText);
            Assert.True(vm.IsOvenReady);
            Assert.Equal("READY", vm.OvenInterlockText);
            Assert.True(vm.HasRecentActivity);
            Assert.True(vm.RecentActivity.Count <= 8);
            Assert.NotEqual("0", vm.TickCountText);

            // 冪等：快照未變時重複 RefreshTelemetry 不重建 RecentActivity
            var resetEvents = 0;
            vm.RecentActivity.CollectionChanged += (_, _) => resetEvents++;
            vm.RefreshTelemetry();
            Assert.Equal(0, resetEvents);

            // 推進至 AddressVerification 子機台活動中
            await vm.MakeCallCommand.ExecuteAsync(null);
            RunUntil(
                () => vm.Simulation.Coordinator.CurrentSnapshot?.Stations.Any(
                    s => s.ActiveSubMachine is not null) == true,
                vm.Simulation.Coordinator);
            vm.RefreshTelemetry();
            Assert.True(vm.AddressSubMachineActive);
            Assert.Contains("Running", vm.AddressSubMachineText, StringComparison.Ordinal);

            // 完成出餐後投影計數、回執與限制筆數 <= 8
            RunUntil(() => vm.Simulation.CurrentTelemetry.PizzasBaked >= 1, vm.Simulation.Coordinator);
            vm.RefreshTelemetry();
            Assert.Equal(1, vm.OrdersSaved);
            Assert.Equal(1, vm.PizzasBaked);
            Assert.Equal("Pizza #1 baked", vm.LastBakedReceiptText);
            Assert.InRange(vm.RecentActivity.Count, 1, 8);

            // 注入廚房故障：故障與級聯中止訊息投影至兩站
            vm.InjectKitchenFaultCommand.Execute(null);
            vm.Simulation.Coordinator.ExecuteSingleCycle();
            await WaitForAsync(() => vm.SupervisoryHost.CurrentSnapshot.State == SystemState.Faulted);
            vm.RefreshTelemetry();
            Assert.True(vm.IsKitchenFaultOrAborted);
            Assert.True(vm.HasKitchenFault);
            Assert.Contains("OVEN_OVERHEAT", vm.KitchenFaultText, StringComparison.Ordinal);
            Assert.True(vm.IsPizzaOrderFaultOrAborted);
            Assert.True(vm.HasPizzaOrderFault);

            // E-STOP 投影至底部狀態列 INT 欄位
            await vm.AcknowledgeAllAlarmsCommand.ExecuteAsync(null);
            await vm.ResetCommand.ExecuteAsync(null);
            await vm.StartCommand.ExecuteAsync(null);
            await vm.TriggerEmergencyStopCommand.ExecuteAsync(null);
            vm.RefreshTelemetry();
            Assert.Equal("E-STOP", vm.ActiveInterruptText);
        }
        finally
        {
            await vm.ShutdownAsync();
        }
    }
}
