using System.Collections.ObjectModel;
using AvaloniaTStateMachine.Machines;
using AvaloniaTStateMachine.Simulation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using StateMachine.Supervisory;

namespace AvaloniaTStateMachine.ViewModels;

/// <summary>HMI 殼層分頁：生產主頁／流程監控／警報中心。</summary>
public enum HmiPage
{
    Production,
    FlowMonitor,
    Alarms,
}

public sealed partial class MainViewModel : ViewModelBase
{
    private static readonly int[] SpeedDwellMs = [700, 350, 80];
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private int _shutdownStarted;
    private readonly TimeProvider _timeProvider;

    public StateMachineWorkspaceViewModel Workspace { get; }
    public PizzaShopSimulation Simulation { get; }

    /// <summary>整機控制權威：所有生命週期指令與模式切換皆經此授權，HMI 不繞過重寫控制規則。</summary>
    public SupervisoryHost SupervisoryHost { get; }

    public IReadOnlyList<string> SpeedLabels { get; } = ["Slow (700ms)", "Normal (350ms)", "Fast (80ms)"];

    [ObservableProperty]
    private bool _morePizza;

    [ObservableProperty]
    private bool _addressValid = true;

    [ObservableProperty]
    private bool _confirmOrder = true;

    [ObservableProperty]
    private bool _simulateTimeout;

    [ObservableProperty]
    private int _selectedSpeedIndex = 1;

    [ObservableProperty]
    private long _ordersSaved;

    [ObservableProperty]
    private long _pizzasBaked;

    [ObservableProperty]
    private string _kitchenHandshakeText = "Handshake: Idle | Oven: Busy/Off";

    [ObservableProperty]
    private string _stationStateText = "Idle";

    [ObservableProperty]
    private string _pizzaOrderStatusText = "PizzaOrder: Idle";

    [ObservableProperty]
    private string _kitchenStatusText = "Kitchen: Idle";

    [ObservableProperty]
    private string _lastBakedReceiptText = "None yet";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommandFeedback))]
    private string? _lastCommandFeedback;

    /// <summary>活動警報清單：由 SupervisoryHost.CurrentSnapshot 投影，僅於警報來源清單變更時重建。</summary>
    public ObservableCollection<AlarmRecord> ActiveAlarms { get; } = new();

    /// <summary>歷史警報清單：已清除並轉入歷史的警報紀錄。</summary>
    public ObservableCollection<AlarmRecord> AlarmHistory { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAlarms))]
    private int _activeAlarmCount;

    /// <summary>存在活動警報（ActiveAlarmCount > 0）。</summary>
    public bool HasActiveAlarms => ActiveAlarmCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemRunning), nameof(IsSystemPaused), nameof(IsSystemFaultOrEStop))]
    private SystemState _systemState;

    /// <summary>整機處於 Running。</summary>
    public bool IsSystemRunning => SystemState == SystemState.Running;

    /// <summary>整機處於 Paused。</summary>
    public bool IsSystemPaused => SystemState == SystemState.Paused;

    /// <summary>整機處於 Faulted 或 EmergencyStopped。</summary>
    public bool IsSystemFaultOrEStop => SystemState is SystemState.Faulted or SystemState.EmergencyStopped;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoMode), nameof(IsManualMode), nameof(IsMaintenanceMode))]
    private SystemMode _systemMode;

    /// <summary>目前為 Auto 模式。</summary>
    public bool IsAutoMode => SystemMode == SystemMode.Auto;

    /// <summary>目前為 Manual 模式。</summary>
    public bool IsManualMode => SystemMode == SystemMode.Manual;

    /// <summary>目前為 Maintenance 模式。</summary>
    public bool IsMaintenanceMode => SystemMode == SystemMode.Maintenance;

    /// <summary>目前選取的 HMI 分頁；預設生產主頁。僅 FlowMonitor 頁允許背景輪詢。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProductionPage), nameof(IsFlowMonitorPage), nameof(IsAlarmsPage))]
    private HmiPage _selectedPage = HmiPage.Production;

    /// <summary>目前為生產主頁。</summary>
    public bool IsProductionPage => SelectedPage == HmiPage.Production;

    /// <summary>目前為流程監控頁（內嵌唯讀狀態機監控）。</summary>
    public bool IsFlowMonitorPage => SelectedPage == HmiPage.FlowMonitor;

    /// <summary>目前為警報中心頁。</summary>
    public bool IsAlarmsPage => SelectedPage == HmiPage.Alarms;

    public bool HasCommandFeedback => LastCommandFeedback is not null;

    /// <summary>供 XAML Design.DataContext 使用；運行時由 App 注入 TimeProvider 的過載。</summary>
    public MainViewModel() : this(null)
    {
    }

    public MainViewModel(TimeProvider? timeProvider)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;

        Simulation = new PizzaShopSimulation(timeProvider);
        SupervisoryHost = new SupervisoryHost(
            Simulation.Coordinator,
            new SupervisoryOptions
            {
                TimeProvider = timeProvider,
                FaultPolicy = FaultPolicy.AbortOtherStations,
            });
        Workspace = BuildWorkspace();

        // 不變量：非流程監控頁暫停輪詢（預設 Production 頁於建構後即為暫停）。
        Workspace.IsPollingPaused = SelectedPage != HmiPage.FlowMonitor;
        RefreshTelemetry();
    }

    partial void OnSelectedPageChanged(HmiPage value) =>
        Workspace.IsPollingPaused = value != HmiPage.FlowMonitor;

    /// <summary>分頁切換：維持 Workspace.IsPollingPaused == (SelectedPage != FlowMonitor) 不變量。</summary>
    [RelayCommand]
    private void SelectPage(HmiPage page) => SelectedPage = page;

    partial void OnMorePizzaChanged(bool value) => Simulation.SetMorePizza(value);
    partial void OnAddressValidChanged(bool value) => Simulation.SetAddressValid(value);
    partial void OnConfirmOrderChanged(bool value) => Simulation.SetConfirmOrder(value);
    partial void OnSimulateTimeoutChanged(bool value) => Simulation.SetSimulateTimeout(value);

    partial void OnSelectedSpeedIndexChanged(int value)
    {
        if (value >= 0 && value < SpeedDwellMs.Length)
            Simulation.SetStepDwellMs(SpeedDwellMs[value]);
    }

    // ------------------------------------------------------------
    // Supervisory 整機生命週期指令（全走 SupervisoryHost 授權）
    // ------------------------------------------------------------

    [RelayCommand]
    private Task StartAsync() => RunSupervisoryCommandAsync(static host => host.StartAsync());

    [RelayCommand]
    private Task PauseAsync() => RunSupervisoryCommandAsync(static host => host.PauseAsync());

    [RelayCommand]
    private Task ResumeAsync() => RunSupervisoryCommandAsync(static host => host.ResumeAsync());

    [RelayCommand]
    private Task StepOnceAsync() => RunSupervisoryCommandAsync(static host => host.StepOnceAsync());

    [RelayCommand]
    private Task StopAsync() => RunSupervisoryCommandAsync(static host => host.StopAsync());

    [RelayCommand]
    private Task ResetAsync() => RunSupervisoryCommandAsync(static host => host.ResetAsync());

    [RelayCommand]
    private Task TriggerEmergencyStopAsync() =>
        RunSupervisoryCommandAsync(static host => host.TriggerEmergencyStopAsync("Operator E-STOP"));

    [RelayCommand]
    private Task SetModeAsync(SystemMode mode) =>
        RunSupervisoryCommandAsync(host => host.SetModeAsync(mode));

    [RelayCommand]
    private void ClearFeedback() => LastCommandFeedback = null;

    /// <summary>
    /// 示範用故障注入：僅於整機 Running 時將 InjectKitchenFault 命令入隊
    /// （下個 Scan 週期由 KitchenStation 消費並升起 OVEN_OVERHEAT）；其餘狀態拒絕入隊並寫入回饋。
    /// </summary>
    [RelayCommand]
    private void InjectKitchenFault()
    {
        var hostState = SupervisoryHost.CurrentSnapshot.State;
        if (SystemState == SystemState.Running && hostState == SystemState.Running)
        {
            Simulation.InjectKitchenFault();
            LastCommandFeedback = null;
            return;
        }

        LastCommandFeedback = $"Kitchen fault injection is only allowed while Running (current state: {hostState}).";
    }

    // ------------------------------------------------------------
    // 警報中心指令（Ack / AckAll / Clear 與示範警報，全走 SupervisoryHost 授權）
    // ------------------------------------------------------------

    /// <summary>確認單一警報；被拒絕（如警報不存在）時寫入 LastCommandFeedback。</summary>
    [RelayCommand]
    private Task AcknowledgeAlarmAsync(Guid alarmId) =>
        RunSupervisoryCommandAsync(host => host.AcknowledgeAlarmAsync(alarmId));

    /// <summary>批次確認所有活動警報；無活動警報時冪等接受。</summary>
    [RelayCommand]
    private Task AcknowledgeAllAlarmsAsync() =>
        RunSupervisoryCommandAsync(static host => host.AcknowledgeAllAlarmsAsync());

    /// <summary>清除單一警報；成功後自 ActiveAlarms 移除並轉入 AlarmHistory。</summary>
    [RelayCommand]
    private Task ClearAlarmAsync(Guid alarmId) =>
        RunSupervisoryCommandAsync(host => host.ClearAlarmAsync(alarmId));

    /// <summary>示範用：升起 Warning 警報，驗證警報中心投影與去重。</summary>
    [RelayCommand]
    private Task RaiseWarningAlarmAsync() =>
        RaiseDemoAlarmAsync("DEMO_WARN", "Demo warning alarm raised by operator.", AlarmSeverity.Warning);

    /// <summary>示範用：升起 Error 阻擋警報；未清除前 Start 與 MakeCall 皆被拒絕。</summary>
    [RelayCommand]
    private Task RaiseBlockingAlarmAsync() =>
        RaiseDemoAlarmAsync("DEMO_BLOCK", "Blocking error alarm raised by operator.", AlarmSeverity.Error);

    private async Task RaiseDemoAlarmAsync(string code, string message, AlarmSeverity severity)
    {
        try
        {
            await SupervisoryHost.RaiseAlarmAsync("HMI", code, message, severity);
            RefreshTelemetry();
        }
        catch (Exception ex)
        {
            LastCommandFeedback = ex.Message;
        }
    }

    private async Task RunSupervisoryCommandAsync(Func<SupervisoryHost, Task<CommandResult>> send)
    {
        CommandResult result;
        try
        {
            result = await send(SupervisoryHost);
        }
        catch (Exception ex)
        {
            LastCommandFeedback = ex.Message;
            return;
        }

        ApplyCommandResult(result);
    }

    private void ApplyCommandResult(CommandResult result)
    {
        if (result.IsAccepted)
        {
            LastCommandFeedback = null;
            RefreshTelemetry();
        }
        else
        {
            LastCommandFeedback = result.Message ?? result.RejectionCode ?? "Command was rejected.";
        }
    }

    /// <summary>
    /// 來電互鎖：Standby 時先經 SupervisoryHost 核准啟動（被拒則寫入回饋且不入隊），
    /// 僅於 Running 時將 MakeCall 命令入隊；不直接呼叫 Coordinator.StartAll()。
    /// </summary>
    [RelayCommand]
    private async Task MakeCallAsync()
    {
        try
        {
            if (SystemState == SystemState.Standby)
            {
                var start = await SupervisoryHost.StartAsync();
                if (!start.IsAccepted)
                {
                    LastCommandFeedback = start.Message ?? start.RejectionCode ?? "Start was rejected.";
                    return;
                }

                RefreshTelemetry();
            }

            if (SystemState == SystemState.Running)
            {
                Simulation.EnqueueCall();
                LastCommandFeedback = null;
                RefreshTelemetry();
            }
        }
        catch (Exception ex)
        {
            LastCommandFeedback = ex.Message;
        }
    }

    /// <summary>
    /// 一鍵診斷匯出：以純函式 HmiDiagnosticExporter 序列化整機快照、Pizza Shop 遙測、
    /// 各站運行快照與轉換歷程、Active／歷史警報為 indented camelCase JSON。
    /// </summary>
    public string BuildDiagnosticJson() => HmiDiagnosticExporter.BuildJson(
        SupervisoryHost.CurrentSnapshot,
        Simulation.CurrentTelemetry,
        _timeProvider.GetUtcNow());

    public void StartScanLoop()
    {
        Simulation.Coordinator.StartLoop(PizzaShopSimulation.ScanCycleMs);
        RefreshTelemetry();
    }

    public void RefreshTelemetry()
    {
        var supervisory = SupervisoryHost.CurrentSnapshot;
        SystemState = supervisory.State;
        SystemMode = supervisory.Mode;
        SyncAlarmProjections(supervisory);

        var telemetry = Simulation.CurrentTelemetry;
        OrdersSaved = telemetry.OrdersSaved;
        PizzasBaked = telemetry.PizzasBaked;
        KitchenHandshakeText =
            $"Handshake: {telemetry.KitchenHandshakeState} | Oven: {(telemetry.IsOvenReady ? "Ready" : "Busy/Off")}";

        var interrupt = Simulation.Coordinator.ActiveInterrupt;
        StationStateText = interrupt != InterruptSignal.None
            ? $"E-STOP ({Simulation.PizzaOrder.State})"
            : $"PizzaOrder: {Simulation.PizzaOrder.State} | Kitchen: {Simulation.KitchenStation.State}";

        // 站別摘要：有掃描快照時含狀態與當前節點；快照尚未發布時安全退回機台自身狀態。
        var controlSnapshot = Simulation.Coordinator.CurrentSnapshot;
        var pizzaRuntime = controlSnapshot?.Stations.FirstOrDefault(s => s.MachineName == "PizzaOrder");
        var kitchenRuntime = controlSnapshot?.Stations.FirstOrDefault(s => s.MachineName == "KitchenStation");
        PizzaOrderStatusText = FormatStationText(
            "PizzaOrder",
            pizzaRuntime?.State ?? Simulation.PizzaOrder.State,
            pizzaRuntime?.CurrentNodeId ?? Simulation.PizzaOrder.CurrentNodeId);
        KitchenStatusText = FormatStationText(
            "Kitchen",
            kitchenRuntime?.State ?? Simulation.KitchenStation.State,
            kitchenRuntime?.CurrentNodeId ?? Simulation.KitchenStation.CurrentNodeId);
        LastBakedReceiptText = telemetry.LastBakedReceipt ?? "None yet";
    }

    private static string FormatStationText(string label, MachineRunState state, string? nodeId) =>
        nodeId is null ? $"{label}: {state}" : $"{label}: {state} @ {nodeId}";

    private IReadOnlyList<AlarmRecord>? _activeAlarmsSource;
    private IReadOnlyList<AlarmRecord>? _alarmHistorySource;

    /// <summary>
    /// 從整機快照投影活動／歷史警報至可觀察集合。以參考比對跳過未變更的快照，
    /// 並輔以逐元素值比對，避免快照重新發布（內容未變）時重建集合造成 UI 閃爍。
    /// </summary>
    private void SyncAlarmProjections(SupervisorySnapshot snapshot)
    {
        if (!ReferenceEquals(snapshot.ActiveAlarms, _activeAlarmsSource))
        {
            _activeAlarmsSource = snapshot.ActiveAlarms;
            SyncAlarmRecords(snapshot.ActiveAlarms, ActiveAlarms);
        }

        if (!ReferenceEquals(snapshot.AlarmHistory, _alarmHistorySource))
        {
            _alarmHistorySource = snapshot.AlarmHistory;
            SyncAlarmRecords(snapshot.AlarmHistory, AlarmHistory);
        }

        ActiveAlarmCount = ActiveAlarms.Count;
    }

    private static void SyncAlarmRecords(IReadOnlyList<AlarmRecord> source, ObservableCollection<AlarmRecord> target)
    {
        if (source.Count == target.Count && source.SequenceEqual(target))
            return;

        target.Clear();
        foreach (var record in source)
            target.Add(record);
    }

    /// <summary>
    /// 冪等安全關閉：先停用 Scan 迴圈，再以有限逾時釋放 SupervisoryHost（非 UI 同步等待），
    /// 最後釋放 Simulation 與 Workspace。重複呼叫為 no-op。
    /// </summary>
    public async ValueTask ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            return;

        Simulation.RequestShutdown();
        Simulation.Coordinator.StopLoop();

        try
        {
            await SupervisoryHost.DisposeAsync().AsTask()
                .WaitAsync(ShutdownTimeout)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 有限逾時：Actor 系統未在期限內關閉時不無限阻塞，繼續釋放剩餘資源。
        }
        catch (ObjectDisposedException)
        {
        }

        Simulation.Dispose();
        Workspace.Dispose();
    }

    /// <summary>供 MainWindow.Closed 呼叫的同步包裝；內部已於非 UI 同步內容等待，不死鎖 UI 執行緒。</summary>
    public void Shutdown() => ShutdownAsync().AsTask().GetAwaiter().GetResult();

    private StateMachineWorkspaceViewModel BuildWorkspace()
    {
        var workspace = new StateMachineWorkspaceViewModel();

        var pizzaDoc = GraphDocumentViewModel.FromDefinition(
            PizzaOrderMachineBase.Definition, Simulation.Resolver);
        var addressDoc = GraphDocumentViewModel.FromDefinition(
            AddressVerificationMachineBase.Definition);
        var kitchenDoc = GraphDocumentViewModel.FromDefinition(
            Simulation.KitchenDefinition);

        workspace.RegisterDocument(pizzaDoc);
        workspace.RegisterDocument(addressDoc);
        workspace.RegisterDocument(kitchenDoc);

        workspace.LayoutMode = WorkspaceLayoutMode.ThreePane;
        workspace.Panes[0].OpenTab(pizzaDoc);
        workspace.Panes[1].OpenTab(addressDoc);
        workspace.Panes[2].OpenTab(kitchenDoc);
        workspace.ActiveDocument = pizzaDoc;
        workspace.IsReadOnlyMonitor = true;
        workspace.EditorMode = EditorMode.Monitor;
        workspace.AttachCoordinator(Simulation.Coordinator);
        return workspace;
    }
}
