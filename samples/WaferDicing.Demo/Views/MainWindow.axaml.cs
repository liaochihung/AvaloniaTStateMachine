using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.ViewModels;
using WaferDicing.Demo.ViewModels;

namespace WaferDicing.Demo.Views;

public partial class MainWindow : Window
{
    // 背景 Scan Thread 的目標週期（ms）；各步驟的實際停留時間由 WaferDicingControlInterlock.StepDwellMs 另行控制，
    // 與 PizzaOrder.Demo 的 20ms 掃描週期基準一致。
    private const double ScanCycleMs = 20;

    private readonly DispatcherTimer _telemetryTimer;

    // 進入 FullScreen 前的視窗狀態（Normal／Maximized）；離開 FullScreen 時還原，避免卡死在無邊框全螢幕。
    private WindowState _preFullScreenState = WindowState.Normal;
    private bool _allowCloseWithUnsaved;
    private bool _checkingUnsavedOnClose;
    private bool _scanLoopStarted;

    public MainWindow()
    {
        InitializeComponent();

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _telemetryTimer.Tick += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.RefreshTelemetry();
        };

        Opened += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                if (!_scanLoopStarted)
                {
                    vm.Simulation.Coordinator.StartLoop(ScanCycleMs);
                    _scanLoopStarted = true;
                }

                _telemetryTimer.Start();
            }
        };

        Closing += OnWindowClosing;

        Closed += (_, _) =>
        {
            _telemetryTimer.Stop();
            if (DataContext is MainViewModel vm)
                vm.Shutdown();
        };
    }

    public void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen)
        {
            WindowState = _preFullScreenState;
            return;
        }

        if (WindowState is WindowState.Normal or WindowState.Maximized)
            _preFullScreenState = WindowState;

        WindowState = WindowState.FullScreen;
    }

    private void ToggleMaximizeRestore() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullScreen();
                e.Handled = true;
            }
            else if (DataContext is MainViewModel vm)
            {
                const KeyModifiers engineeringModifiers = KeyModifiers.Control | KeyModifiers.Shift;
                if ((e.KeyModifiers & engineeringModifiers) == engineeringModifiers)
                {
                    if (e.Key == Key.M)
                    {
                        vm.ToggleFlowMonitorPageCommand.Execute(null);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.D)
                    {
                        vm.ToggleDesignerPageCommand.Execute(null);
                        e.Handled = true;
                    }
                    else if (e.Key == Key.A)
                    {
                        vm.ToggleAlarmsPageCommand.Execute(null);
                        e.Handled = true;
                    }
                }
                else if (e.Key == Key.Escape
                    && vm.SelectedPage != HmiPage.ControlPanel
                    && FocusManager?.GetFocusedElement() is not TextBox
                    && e.Source is not TextBox)
                {
                    vm.ReturnToControlPanelCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }

        base.OnKeyDown(e);
    }

    // 拖拉與雙擊僅限主控列空白處：沿視覺樹往上檢查是否有可互動（IsTabStop）控制項，
    // 避免按鈕／輸入框的點擊被視窗拖拽吞掉。
    private void OnSystemControlBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (IsInteractiveSource(e.Source as Visual, sender as Visual))
            return;

        if (e.ClickCount == 2)
            ToggleMaximizeRestore();
        else
            BeginMoveDrag(e);
    }

    private static bool IsInteractiveSource(Visual? source, Visual? boundary)
    {
        while (source is not null && !ReferenceEquals(source, boundary))
        {
            if (source is InputElement { IsTabStop: true })
                return true;

            source = source.GetVisualParent();
        }

        return false;
    }

    private void OnToggleFullScreenClick(object? sender, RoutedEventArgs e) => ToggleFullScreen();

    private void OnMinimizeWindowClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) => ToggleMaximizeRestore();

    private void OnCloseWindowClick(object? sender, RoutedEventArgs e) => Close();

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowCloseWithUnsaved)
            return;

        var dirtyViews = this.GetVisualDescendants()
            .OfType<StateMachineWorkspaceView>()
            .Where(v => (v.DataContext as StateMachineWorkspaceViewModel)?.Documents.Any(d => d.IsDirty) == true)
            .ToList();

        if (dirtyViews.Count == 0)
            return;

        e.Cancel = true;
        if (_checkingUnsavedOnClose)
            return;

        _ = ConfirmAndCloseAsync(dirtyViews);
    }

    private async Task ConfirmAndCloseAsync(List<StateMachineWorkspaceView> dirtyViews)
    {
        _checkingUnsavedOnClose = true;
        try
        {
            foreach (var view in dirtyViews)
            {
                if (!await view.ConfirmCloseAllDirtyDocumentsAsync())
                    return;
            }

            _allowCloseWithUnsaved = true;
            Close();
        }
        finally
        {
            _checkingUnsavedOnClose = false;
        }
    }
}
