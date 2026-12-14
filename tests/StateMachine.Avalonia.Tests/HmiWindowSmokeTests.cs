using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaTStateMachine.ViewModels;
using AvaloniaTStateMachine.Views;
using Microsoft.Extensions.Time.Testing;
using StateMachine.Avalonia.Controls;
using StateMachine.Supervisory;
using Xunit;

namespace StateMachine.Avalonia.Tests;

/// <summary>
/// Headless UI 冒煙測試：驗證分頁式設備 HMI 殼層（MainWindow）的兩頁籤切換、
/// 同屏模擬控制與內嵌唯讀 Workspace 工具列隱藏、E-STOP 顯示與生命週期乾淨關閉。
/// </summary>
public class HmiWindowSmokeTests(HeadlessSessionFixture fixture) : IClassFixture<HeadlessSessionFixture>
{
    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition() && stopwatch.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(5);

        Assert.True(condition(), $"條件未於 {timeoutMs}ms 內滿足。");
    }

    private static MainWindow ShowWindow(FakeTimeProvider time)
    {
        var vm = new MainViewModel(time);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        return window;
    }

    private static Control? FindByName(Control root, string name) =>
        root.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => AutomationProperties.GetName(c) == name);

    [Fact]
    public async Task MainWindow_StartsOnFlowMonitorPage_WithPollingActiveAndInlineControlsVisible()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(HmiPage.FlowMonitor, vm.SelectedPage);
                Assert.True(vm.IsFlowMonitorPage);
                Assert.False(vm.Workspace.IsPollingPaused);

                // 同屏模擬控制與流程監控畫布於啟動即同時可見。
                Assert.True(FindByName(window, "Make a Call")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Simulation Speed")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Inject Kitchen Fault")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Flow Monitor Page Content")!.IsEffectivelyVisible);

                var workspaceView = window.GetVisualDescendants()
                    .OfType<StateMachineWorkspaceView>().Single();
                Assert.True(workspaceView.IsEffectivelyVisible);

                // 頂部即時 KPI 摘要標籤可見。
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                foreach (var label in new[] { "ORDERS", "PIZZAS", "KITCHEN", "LAST" })
                    Assert.Contains(label, texts);

                // 警報中心分頁內容不可見。
                Assert.False(FindByName(window, "Alarms Page Content")!.IsEffectivelyVisible);

                window.Close();
            }
            finally
            {
                // window.Close() 已於 Closed 事件呼叫 Shutdown()；此處冪等補執行確保異常路徑下資源仍釋放。
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task FlowMonitorPage_EmbeddedWorkspaceHidesExecutionControls()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(vm.IsFlowMonitorPage);
                Assert.False(vm.Workspace.IsPollingPaused);
                Assert.True(FindByName(window, "Flow Monitor Page Content")!.IsEffectivelyVisible);

                // 內嵌 StateMachineWorkspaceView 存在於可視樹。
                var workspaceView = window.GetVisualDescendants()
                    .OfType<StateMachineWorkspaceView>().Single();
                Assert.Same(vm.Workspace, workspaceView.DataContext);

                var descendants = workspaceView.GetVisualDescendants().ToList();
                Control? FindInWorkspace(string name) =>
                    descendants.OfType<Control>()
                        .FirstOrDefault(c => AutomationProperties.GetName(c) == name);

                // 唯讀監控：Monitor/Design 切換與直連 ScanCoordinator 的執行/E-Stop 按鈕全部隱藏。
                var monitorMode = FindInWorkspace("Monitor Mode");
                var designMode = FindInWorkspace("Design Mode");
                Assert.NotNull(monitorMode);
                Assert.NotNull(designMode);
                Assert.False(monitorMode.IsEffectivelyVisible);
                Assert.False(designMode.IsEffectivelyVisible);

                foreach (var name in new[] { "Start", "Pause", "Resume", "Step Once", "Reset", "Emergency Stop" })
                {
                    var button = FindInWorkspace(name);
                    Assert.NotNull(button);
                    Assert.False(button.IsEffectivelyVisible, $"'{name}' 應於唯讀監控模式隱藏。");
                }

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task AlarmsPage_PausesPolling_AndShowsAlarmCenter()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                vm.SelectPageCommand.Execute(HmiPage.Alarms);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.True(vm.IsAlarmsPage);
                Assert.True(vm.Workspace.IsPollingPaused);
                Assert.False(FindByName(window, "Flow Monitor Page Content")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Alarms Page Content")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Raise Warning")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Raise Blocking Error")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Ack All")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Active Alarms List")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Alarm History List")!.IsEffectivelyVisible);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task EStopButton_ReflectedAsEmergencyStoppedSystemState()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var estop = FindByName(window, "E-STOP");
                Assert.NotNull(estop);
                Assert.True(estop.IsEffectivelyVisible);

                ((Button)estop).Command!.Execute(null);
                await WaitForAsync(() => vm.SystemState == SystemState.EmergencyStopped);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ModeAndPageButtons_InitiallyActiveClasses_OnAutoModeAndFlowMonitorPage()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button Button(string name) => (Button)FindByName(window, name)!;

                // 初始：Auto Mode 與 Flow Monitor Page 為 active，其餘模式／分頁按鈕非 active。
                Assert.Contains("active", Button("Auto Mode").Classes);
                Assert.Contains("active", Button("Flow Monitor Page").Classes);
                Assert.DoesNotContain("active", Button("Manual Mode").Classes);
                Assert.DoesNotContain("active", Button("Maintenance Mode").Classes);
                Assert.DoesNotContain("active", Button("Alarms Page").Classes);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ModeAndPageSwitching_ActiveClassesToggleSynchronously_AndMutuallyExclusive()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button Button(string name) => (Button)FindByName(window, name)!;

                // 切換模式至 Manual：active 類別同步切換且互斥。
                vm.SetModeCommand.Execute(SystemMode.Manual);
                await WaitForAsync(() => vm.IsManualMode);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Contains("active", Button("Manual Mode").Classes);
                Assert.DoesNotContain("active", Button("Auto Mode").Classes);
                Assert.DoesNotContain("active", Button("Maintenance Mode").Classes);

                // 切換分頁至 Alarms：僅 Alarms Page 為 active。
                vm.SelectPageCommand.Execute(HmiPage.Alarms);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Contains("active", Button("Alarms Page").Classes);
                Assert.DoesNotContain("active", Button("Flow Monitor Page").Classes);

                // 切回 FlowMonitor：僅 Flow Monitor Page 為 active。
                vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Contains("active", Button("Flow Monitor Page").Classes);
                Assert.DoesNotContain("active", Button("Alarms Page").Classes);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task AlarmCountBadge_SwitchesToAlarmsPage_WithActiveClass()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                var alarmBadge = (Button)FindByName(window, "Alarm Count Badge")!;
                alarmBadge.Command!.Execute(alarmBadge.CommandParameter);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(HmiPage.Alarms, vm.SelectedPage);
                Assert.True(vm.Workspace.IsPollingPaused);
                Assert.True(FindByName(window, "Alarms Page Content")!.IsEffectivelyVisible);
                Assert.Contains("active", ((Button)FindByName(window, "Alarms Page")!).Classes);
                Assert.DoesNotContain("active", ((Button)FindByName(window, "Flow Monitor Page")!).Classes);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task WindowClose_ReleasesResourcesWithoutException()
    {
        await fixture.Session.Dispatch(() =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            var window = new MainWindow { DataContext = vm };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            // 切頁並升起警報後關閉，確保計時器／Scan 迴圈／SupervisoryHost 均乾淨釋放。
            vm.SelectPageCommand.Execute(HmiPage.Alarms);
            vm.RaiseWarningAlarmCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            window.Close(); // Closed 事件已呼叫 vm.Shutdown()。
            Dispatcher.UIThread.RunJobs();

            // 關閉流程未拋例外即通過；VM 仍保持可觀察的最終分頁狀態。
            Assert.Equal(HmiPage.Alarms, vm.SelectedPage);
        }, CancellationToken.None);
    }

    [Fact]
    public async Task CommandButtons_TrackIsEnabledTooltipsAndResetReadyHighlight()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            try
            {
                var window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button Button(string name) => (Button)FindByName(window, name)!;
                Control TooltipHost(string name) => (Control)Button(name).Parent!;
                void FlushUi()
                {
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }

                // 1. Standby (Auto)：Start / Manual / Maintenance / MakeCall / E-STOP 啟用，Step / Pause / Reset 停用
                Assert.True(Button("HMI Start").IsEnabled);
                Assert.False(Button("Auto Mode").IsEnabled);
                Assert.True(Button("Manual Mode").IsEnabled);
                Assert.False(Button("HMI Pause").IsEnabled);
                Assert.False(Button("HMI Step").IsEnabled);
                Assert.False(Button("HMI Reset").IsEnabled);
                Assert.DoesNotContain("resetReady", Button("HMI Reset").Classes);
                Assert.True(Button("E-STOP").IsEnabled);
                Assert.True(Button("Make a Call").IsEnabled);
                Assert.False(Button("Inject Kitchen Fault").IsEnabled);
                Assert.True(TooltipHost("HMI Step").IsEnabled);
                Assert.Contains("Manual", ToolTip.GetTip(TooltipHost("HMI Step")) as string, StringComparison.Ordinal);

                // 2. 切 Manual：Step 立即啟用，Tooltip 切換為啟用狀態操作說明
                await vm.SetModeCommand.ExecuteAsync(SystemMode.Manual);
                FlushUi();
                Assert.True(Button("HMI Step").IsEnabled);
                Assert.Null(vm.StepOnceBlockedReason);
                Assert.Equal("Execute a single scan step.", ToolTip.GetTip(TooltipHost("HMI Step")));

                // 3. 直接按 Step：進入 Paused，Start 停用、Resume/Step/Stop 啟用
                await vm.StepOnceCommand.ExecuteAsync(null);
                FlushUi();
                Assert.Equal(SystemState.Paused, vm.SystemState);
                Assert.False(Button("HMI Start").IsEnabled);
                Assert.True(Button("HMI Resume").IsEnabled);
                Assert.True(Button("HMI Step").IsEnabled);
                Assert.True(Button("HMI Stop").IsEnabled);
                Assert.True(Button("Make a Call").IsEnabled);

                // 4. Resume 進入 Running：Start / Step / Resume 停用，Pause / Stop / InjectFault / MakeCall 啟用
                await vm.ResumeCommand.ExecuteAsync(null);
                FlushUi();
                Assert.Equal(SystemState.Running, vm.SystemState);
                Assert.False(Button("HMI Start").IsEnabled);
                Assert.False(Button("HMI Step").IsEnabled);
                Assert.True(Button("HMI Pause").IsEnabled);
                Assert.True(Button("Inject Kitchen Fault").IsEnabled);
                Assert.True(Button("Make a Call").IsEnabled);

                // 5. E-STOP：E-STOP 自身停用，未 Ack 前 Reset 停用且無 resetReady
                await vm.TriggerEmergencyStopCommand.ExecuteAsync(null);
                FlushUi();
                Assert.Equal(SystemState.EmergencyStopped, vm.SystemState);
                Assert.False(Button("E-STOP").IsEnabled);
                Assert.False(Button("HMI Reset").IsEnabled);
                Assert.DoesNotContain("resetReady", Button("HMI Reset").Classes);
                Assert.True(TooltipHost("HMI Reset").IsEnabled);
                Assert.Contains("Acknowledge", ToolTip.GetTip(TooltipHost("HMI Reset")) as string, StringComparison.OrdinalIgnoreCase);

                // 6. Ack All 後 Reset 啟用並套用 resetReady 高亮
                await vm.AcknowledgeAllAlarmsCommand.ExecuteAsync(null);
                FlushUi();
                Assert.True(Button("HMI Reset").IsEnabled);
                Assert.Contains("resetReady", Button("HMI Reset").Classes);

                // 7. Reset 回 Standby：Start 與 E-STOP 恢復啟用，Reset 停用並卸除 resetReady
                await vm.ResetCommand.ExecuteAsync(null);
                FlushUi();
                Assert.Equal(SystemState.Standby, vm.SystemState);
                Assert.True(Button("HMI Start").IsEnabled);
                Assert.True(Button("E-STOP").IsEnabled);
                Assert.False(Button("HMI Reset").IsEnabled);
                Assert.DoesNotContain("resetReady", Button("HMI Reset").Classes);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task MainWindow_HeaderButtons_ShowToolTipsOnHover_WhenEnabledAndDisabled()
    {
        await fixture.Session.Dispatch(async () =>
        {
            var vm = new MainViewModel(new FakeTimeProvider());
            MainWindow? window = null;
            try
            {
                window = new MainWindow { DataContext = vm };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Button Button(string name) => (Button)FindByName(window, name)!;
                Control TooltipHost(string name) => (Control)Button(name).Parent!;

                var stepButton = Button("HMI Step");
                var stepHost = TooltipHost("HMI Step");
                var startButton = Button("HMI Start");
                var startHost = TooltipHost("HMI Start");

                Assert.False(stepButton.IsEnabled);
                Assert.True(startButton.IsEnabled);

                Assert.Equal(PlacementMode.Bottom, ToolTip.GetPlacement(stepHost));
                Assert.Equal(6, ToolTip.GetVerticalOffset(stepHost));
                Assert.Equal(PlacementMode.Bottom, ToolTip.GetPlacement(startHost));
                Assert.Equal(6, ToolTip.GetVerticalOffset(startHost));

                ToolTip.SetShowDelay(stepHost, 10);
                ToolTip.SetShowDelay(startHost, 10);

                var stepCenter = stepHost.TranslatePoint(new Point(stepHost.Bounds.Width / 2, stepHost.Bounds.Height / 2), window)!.Value;
                window.MouseMove(stepCenter);
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();

                Assert.True(ToolTip.GetIsOpen(stepHost));

                var startCenter = startHost.TranslatePoint(new Point(startHost.Bounds.Width / 2, startHost.Bounds.Height / 2), window)!.Value;
                window.MouseMove(startCenter);
                await Task.Delay(80);
                Dispatcher.UIThread.RunJobs();

                Assert.True(ToolTip.GetIsOpen(startHost));

                window.Close();
                window = null;
            }
            finally
            {
                window?.Close();
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }
}