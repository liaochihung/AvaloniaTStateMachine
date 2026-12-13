using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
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
/// Headless UI 冒煙測試：驗證分頁式設備 HMI 殼層（MainWindow）的三頁籤切換、
/// 內嵌唯讀 Workspace 工具列隱藏、E-STOP 顯示與生命週期乾淨關閉。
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
    public async Task MainWindow_StartsOnProductionPage_WithPollingPaused()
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

                Assert.Equal(HmiPage.Production, vm.SelectedPage);
                Assert.True(vm.IsProductionPage);
                Assert.True(vm.Workspace.IsPollingPaused);

                // 生產主頁控制與產能指標卡可見。
                Assert.True(FindByName(window, "Make a Call")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Simulation Speed")!.IsEffectivelyVisible);
                Assert.True(FindByName(window, "Production Page Content")!.IsEffectivelyVisible);

                // 其他分頁內容不可見。
                Assert.False(FindByName(window, "Flow Monitor Page Content")!.IsEffectivelyVisible);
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
    public async Task FlowMonitorPage_ResumesPolling_AndEmbeddedWorkspaceHidesExecutionControls()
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

                // 切換至 FlowMonitor 頁。
                vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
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
    public async Task AlarmsPage_ResumesPollingPaused_AndShowsAlarmCenter()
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
    public async Task ModeAndPageButtons_InitiallyActiveClasses_OnAutoModeAndProductionPage()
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

                // 初始：Auto Mode 與 Production Page 為 active，其餘模式／分頁按鈕非 active。
                Assert.Contains("active", Button("Auto Mode").Classes);
                Assert.Contains("active", Button("Production Page").Classes);
                Assert.DoesNotContain("active", Button("Manual Mode").Classes);
                Assert.DoesNotContain("active", Button("Maintenance Mode").Classes);
                Assert.DoesNotContain("active", Button("Flow Monitor Page").Classes);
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

                // 切換分頁至 FlowMonitor：分頁 active 類別同步切換且互斥。
                vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Contains("active", Button("Flow Monitor Page").Classes);
                Assert.DoesNotContain("active", Button("Production Page").Classes);
                Assert.DoesNotContain("active", Button("Alarms Page").Classes);

                // 切換分頁至 Alarms：僅 Alarms Page 為 active。
                vm.SelectPageCommand.Execute(HmiPage.Alarms);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Contains("active", Button("Alarms Page").Classes);
                Assert.DoesNotContain("active", Button("Flow Monitor Page").Classes);
                Assert.DoesNotContain("active", Button("Production Page").Classes);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ProductionPage_CardOverview_ExposesKeyControls_AndInjectionShortcuts()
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

                // 卡片區關鍵控制項可見。
                foreach (var name in new[] { "Make a Call", "Simulation Speed", "Inject Kitchen Fault", "Open Flow Monitor" })
                {
                    var control = FindByName(window, name);
                    Assert.NotNull(control);
                    Assert.True(control.IsEffectivelyVisible, $"'{name}' 應於 Production 頁卡片區可見。");
                }

                // KPI 卡片標題存在。
                var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                foreach (var label in new[] { "ORDERS SAVED", "PIZZAS BAKED", "KITCHEN HANDSHAKE", "SYSTEM STATE & MODE" })
                    Assert.Contains(label, texts);

                window.Close();
            }
            finally
            {
                await vm.ShutdownAsync();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task OpenFlowMonitorButton_SwitchesToFlowMonitorPage_WithActiveClass()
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

                var openButton = (Button)FindByName(window, "Open Flow Monitor")!;
                openButton.Command!.Execute(null);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(HmiPage.FlowMonitor, vm.SelectedPage);
                Assert.True(FindByName(window, "Flow Monitor Page Content")!.IsEffectivelyVisible);
                Assert.Contains("active", ((Button)FindByName(window, "Flow Monitor Page")!).Classes);
                Assert.DoesNotContain("active", ((Button)FindByName(window, "Production Page")!).Classes);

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
            vm.SelectPageCommand.Execute(HmiPage.FlowMonitor);
            vm.RaiseWarningAlarmCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            window.Close(); // Closed 事件已呼叫 vm.Shutdown()。
            Dispatcher.UIThread.RunJobs();

            // 關閉流程未拋例外即通過；VM 仍保持可觀察的最終分頁狀態。
            Assert.Equal(HmiPage.FlowMonitor, vm.SelectedPage);
        }, CancellationToken.None);
    }
}