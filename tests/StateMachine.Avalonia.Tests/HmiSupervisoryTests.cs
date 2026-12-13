using System.Diagnostics;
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
/// MakeCall 啟動／拒絕互鎖，以及 ShutdownAsync 冪等釋放。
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
    public async Task ShutdownAsync_IsIdempotentAndReleasesResourcesWithoutException()
    {
        var vm = CreateViewModel(new FakeTimeProvider());

        vm.StartScanLoop();
        await Task.Delay(50);

        await vm.ShutdownAsync();
        await vm.ShutdownAsync(); // 冪等：第二次呼叫為 no-op，不拋例外

        Assert.Equal(SystemState.Standby, vm.SystemState);
    }
}
