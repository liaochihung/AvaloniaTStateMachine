using System.Collections.ObjectModel;
using AvaloniaTStateMachine.Machines;
using AvaloniaTStateMachine.Simulation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using StateMachine.Supervisory;

namespace AvaloniaTStateMachine.ViewModels;

/// <summary>HMI 殼層分頁：流程監控與模擬控制／離線設計／警報中心。</summary>
public enum HmiPage
{
    FlowMonitor,
    Designer,
    Alarms,
}

public sealed partial class MainViewModel : ViewModelBase
{
    private static readonly int[] SpeedDwellMs = [700, 350, 80];
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private int _shutdownStarted;
    private readonly TimeProvider _timeProvider;
    private SupervisoryCapabilities _capabilities;

    /// <summary>FlowMonitor 頁專用：恆定唯讀監控，掛載線上 ScanCoordinator。</summary>
    public StateMachineWorkspaceViewModel Workspace { get; }

    /// <summary>Designer 頁專用：離線設計工作區，與線上 Workspace 完全隔離（不共用文件實例、不掛載 ScanCoordinator）。</summary>
    public StateMachineWorkspaceViewModel DesignerWorkspace { get; }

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

    /// <summary>目前選取的 HMI 分頁；預設流程監控主頁。僅 FlowMonitor 頁允許背景輪詢。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFlowMonitorPage), nameof(IsDesignerPage), nameof(IsAlarmsPage))]
    private HmiPage _selectedPage = HmiPage.FlowMonitor;

    /// <summary>目前為流程監控主頁（同屏模擬控制 + 內嵌唯讀狀態機監控）。</summary>
    public bool IsFlowMonitorPage => SelectedPage == HmiPage.FlowMonitor;

    /// <summary>目前為離線設計頁（DesignerWorkspace）。</summary>
    public bool IsDesignerPage => SelectedPage == HmiPage.Designer;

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
        _capabilities = SupervisoryHost.CurrentSnapshot.Capabilities;
        Workspace = BuildWorkspace();
        DesignerWorkspace = BuildDesignerWorkspace();

        // 不變量：非流程監控頁暫停輪詢（預設 FlowMonitor 頁於建構後即啟動輪詢）。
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
    // Supervisory 整機生命週期指令（全走 SupervisoryHost 授權，CanExecute 與 Snapshot.Capabilities 同源）
    // ------------------------------------------------------------

    public bool CanStart => _capabilities.Start.IsAllowed;
    public bool CanPause => _capabilities.Pause.IsAllowed;
    public bool CanResume => _capabilities.Resume.IsAllowed;
    public bool CanStepOnce => _capabilities.StepOnce.IsAllowed;
    public bool CanStop => _capabilities.Stop.IsAllowed;
    public bool CanReset => _capabilities.Reset.IsAllowed;
    public bool CanTriggerEmergencyStop => _capabilities.EmergencyStop.IsAllowed;
    public bool CanSetMode(SystemMode mode) => _capabilities.SetMode.IsAllowed && mode != SystemMode;
    public bool CanMakeCall =>
        IsSystemRunning
        || _capabilities.Start.IsAllowed
        || (SystemState == SystemState.Paused && _capabilities.StepOnce.IsAllowed);
    public bool CanInjectKitchenFault => IsSystemRunning;

    public string? StartBlockedReason => _capabilities.Start.Reason;
    public string? PauseBlockedReason => _capabilities.Pause.Reason;
    public string? ResumeBlockedReason => _capabilities.Resume.Reason;
    public string? StepOnceBlockedReason => _capabilities.StepOnce.Reason;
    public string? StopBlockedReason => _capabilities.Stop.Reason;
    public string? ResetBlockedReason => _capabilities.Reset.Reason;
    public string? EmergencyStopBlockedReason => _capabilities.EmergencyStop.Reason;
    public string? AutoModeBlockedReason => GetModeBlockedReason(SystemMode.Auto);
    public string? ManualModeBlockedReason => GetModeBlockedReason(SystemMode.Manual);
    public string? MaintenanceModeBlockedReason => GetModeBlockedReason(SystemMode.Maintenance);
    public string? MakeCallBlockedReason => CanMakeCall
        ? null
        : SystemState == SystemState.Paused
            ? $"Make a Call while Paused is only allowed in Manual or Maintenance step mode (current mode: {SystemMode})."
            : _capabilities.Start.Reason;
    public string? InjectKitchenFaultBlockedReason => CanInjectKitchenFault
        ? null
        : $"Kitchen fault injection is only allowed while Running (current state: {SystemState}).";

    public string StartToolTip => StartBlockedReason ?? "Start system execution.";
    public string PauseToolTip => PauseBlockedReason ?? "Pause system execution.";
    public string ResumeToolTip => ResumeBlockedReason ?? "Resume paused execution.";
    public string StepOnceToolTip => StepOnceBlockedReason ?? "Execute a single scan step.";
    public string StopToolTip => StopBlockedReason ?? "Stop system and return to Standby.";
    public string ResetToolTip => ResetBlockedReason ?? "Reset fault or E-STOP and return to Standby.";
    public string EmergencyStopToolTip => EmergencyStopBlockedReason ?? "Trigger Emergency Stop immediately.";
    public string AutoModeToolTip => AutoModeBlockedReason ?? "Switch to Auto mode (continuous execution).";
    public string ManualModeToolTip => ManualModeBlockedReason ?? "Switch to Manual mode (enables single-step).";
    public string MaintenanceModeToolTip => MaintenanceModeBlockedReason ?? "Switch to Maintenance mode (enables single-step).";
    public string MakeCallToolTip => MakeCallBlockedReason ?? "Place a new pizza order call.";
    public string InjectKitchenFaultToolTip => InjectKitchenFaultBlockedReason ?? "Inject a simulated kitchen station fault.";

    private string? GetModeBlockedReason(SystemMode target) =>
        !_capabilities.SetMode.IsAllowed
            ? _capabilities.SetMode.Reason
            : SystemMode == target
                ? $"Already in {target} mode."
                : null;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private Task StartAsync() => RunSupervisoryCommandAsync(static host => host.StartAsync());

    [RelayCommand(CanExecute = nameof(CanPause))]
    private Task PauseAsync() => RunSupervisoryCommandAsync(static host => host.PauseAsync());

    [RelayCommand(CanExecute = nameof(CanResume))]
    private Task ResumeAsync() => RunSupervisoryCommandAsync(static host => host.ResumeAsync());

    [RelayCommand(CanExecute = nameof(CanStepOnce))]
    private Task StepOnceAsync() => RunSupervisoryCommandAsync(static host => host.StepOnceAsync());

    [RelayCommand(CanExecute = nameof(CanStop))]
    private Task StopAsync() => RunSupervisoryCommandAsync(static host => host.StopAsync());

    [RelayCommand(CanExecute = nameof(CanReset))]
    private Task ResetAsync() => RunSupervisoryCommandAsync(static host => host.ResetAsync());

    [RelayCommand(CanExecute = nameof(CanTriggerEmergencyStop))]
    private Task TriggerEmergencyStopAsync() =>
        RunSupervisoryCommandAsync(static host => host.TriggerEmergencyStopAsync("Operator E-STOP"));

    [RelayCommand(CanExecute = nameof(CanSetMode))]
    private Task SetModeAsync(SystemMode mode) =>
        RunSupervisoryCommandAsync(host => host.SetModeAsync(mode));

    [RelayCommand]
    private void ClearFeedback() => LastCommandFeedback = null;

    /// <summary>
    /// 示範用故障注入：僅於整機 Running 時將 InjectKitchenFault 命令入隊
    /// （下個 Scan 週期由 KitchenStation 消費並升起 OVEN_OVERHEAT）；其餘狀態拒絕入隊並寫入回饋。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInjectKitchenFault))]
    private void InjectKitchenFault()
    {
        var hostState = SupervisoryHost.CurrentSnapshot.State;
        if (hostState == SystemState.Running)
        {
            Simulation.InjectKitchenFault();
            LastCommandFeedback = null;
            return;
        }

        LastCommandFeedback = $"Kitchen fault injection is only allowed while Running (current state: {hostState}).";
        RefreshTelemetry();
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
        LastCommandFeedback = result.IsAccepted
            ? null
            : result.Message ?? result.RejectionCode ?? "Command was rejected.";
        RefreshTelemetry();
    }

    /// <summary>
    /// 來電互鎖：以 SupervisoryHost.CurrentSnapshot.State 為唯一權威；
    /// Standby 時先經 SupervisoryHost 核准啟動（被拒則寫入回饋且不入隊），
    /// 僅於 Running 時將 MakeCall 命令入隊；不直接呼叫 Coordinator.StartAll()。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanMakeCall))]
    private async Task MakeCallAsync()
    {
        try
        {
            var snapshot = SupervisoryHost.CurrentSnapshot;
            if (snapshot.State == SystemState.Standby)
            {
                var start = await SupervisoryHost.StartAsync();
                if (!start.IsAccepted)
                {
                    LastCommandFeedback = start.Message ?? start.RejectionCode ?? "Start was rejected.";
                    RefreshTelemetry();
                    return;
                }

                RefreshTelemetry();
                snapshot = SupervisoryHost.CurrentSnapshot;
            }

            if (snapshot.State == SystemState.Running
                || (snapshot.State == SystemState.Paused && snapshot.Capabilities.StepOnce.IsAllowed))
            {
                Simulation.EnqueueCall();
                LastCommandFeedback = null;
            }

            RefreshTelemetry();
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
        var previousState = SystemState;
        var previousMode = SystemMode;
        var previousCapabilities = _capabilities;

        var supervisory = SupervisoryHost.CurrentSnapshot;
        SystemState = supervisory.State;
        SystemMode = supervisory.Mode;
        _capabilities = supervisory.Capabilities;
        SyncAlarmProjections(supervisory);

        if (!Equals(previousCapabilities, _capabilities) ||
            previousState != SystemState ||
            previousMode != SystemMode)
        {
            NotifyCommandAvailabilityChanged();
        }

        var telemetry = Simulation.CurrentTelemetry;
        OrdersSaved = telemetry.OrdersSaved;
        PizzasBaked = telemetry.PizzasBaked;
        KitchenHandshakeText =
            $"Handshake: {telemetry.KitchenHandshakeState} | Oven: {(telemetry.IsOvenReady ? "Ready" : "Busy/Off")}";

        var controlSnapshot = Simulation.Coordinator.CurrentSnapshot;
        var pizzaRuntime = controlSnapshot?.Stations.FirstOrDefault(s => s.MachineName == "PizzaOrder");
        var kitchenRuntime = controlSnapshot?.Stations.FirstOrDefault(s => s.MachineName == "KitchenStation");
        var pizzaState = pizzaRuntime?.State ?? MachineRunState.Idle;
        var kitchenState = kitchenRuntime?.State ?? MachineRunState.Idle;

        var interrupt = Simulation.Coordinator.ActiveInterrupt;
        StationStateText = interrupt != InterruptSignal.None
            ? $"E-STOP ({pizzaState})"
            : $"PizzaOrder: {pizzaState} | Kitchen: {kitchenState}";

        // 站別摘要：完全由不可變掃描快照投影；快照尚未發布時安全退回 Idle。
        PizzaOrderStatusText = FormatStationText("PizzaOrder", pizzaState, pizzaRuntime?.CurrentNodeId);
        KitchenStatusText = FormatStationText("Kitchen", kitchenState, kitchenRuntime?.CurrentNodeId);
        LastBakedReceiptText = telemetry.LastBakedReceipt ?? "None yet";
    }

    private static string FormatStationText(string label, MachineRunState state, string? nodeId) =>
        nodeId is null ? $"{label}: {state}" : $"{label}: {state} @ {nodeId}";

    private void NotifyCommandAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanReset));
        OnPropertyChanged(nameof(StartBlockedReason));
        OnPropertyChanged(nameof(PauseBlockedReason));
        OnPropertyChanged(nameof(ResumeBlockedReason));
        OnPropertyChanged(nameof(StepOnceBlockedReason));
        OnPropertyChanged(nameof(StopBlockedReason));
        OnPropertyChanged(nameof(ResetBlockedReason));
        OnPropertyChanged(nameof(EmergencyStopBlockedReason));
        OnPropertyChanged(nameof(AutoModeBlockedReason));
        OnPropertyChanged(nameof(ManualModeBlockedReason));
        OnPropertyChanged(nameof(MaintenanceModeBlockedReason));
        OnPropertyChanged(nameof(MakeCallBlockedReason));
        OnPropertyChanged(nameof(InjectKitchenFaultBlockedReason));
        OnPropertyChanged(nameof(StartToolTip));
        OnPropertyChanged(nameof(PauseToolTip));
        OnPropertyChanged(nameof(ResumeToolTip));
        OnPropertyChanged(nameof(StepOnceToolTip));
        OnPropertyChanged(nameof(StopToolTip));
        OnPropertyChanged(nameof(ResetToolTip));
        OnPropertyChanged(nameof(EmergencyStopToolTip));
        OnPropertyChanged(nameof(AutoModeToolTip));
        OnPropertyChanged(nameof(ManualModeToolTip));
        OnPropertyChanged(nameof(MaintenanceModeToolTip));
        OnPropertyChanged(nameof(MakeCallToolTip));
        OnPropertyChanged(nameof(InjectKitchenFaultToolTip));

        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        StepOnceCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
        TriggerEmergencyStopCommand.NotifyCanExecuteChanged();
        SetModeCommand.NotifyCanExecuteChanged();
        MakeCallCommand.NotifyCanExecuteChanged();
        InjectKitchenFaultCommand.NotifyCanExecuteChanged();
    }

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
        DesignerWorkspace.Dispose();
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

        workspace.LayoutMode = WorkspaceLayoutMode.Single;
        workspace.Panes[0].OpenTab(pizzaDoc);
        workspace.ActiveDocument = pizzaDoc;
        workspace.IsReadOnlyMonitor = true;
        workspace.IsExecutionToolbarVisible = false;
        workspace.EditorMode = EditorMode.Monitor;
        workspace.AttachCoordinator(Simulation.Coordinator);
        return workspace;
    }

    /// <summary>
    /// 離線設計工作區：預載 3 台範本機器的獨立定義複本（不與 Workspace 共用實例），
    /// 不掛載 ScanCoordinator，任何設計編輯皆不影響線上掃描與站別運行。
    /// </summary>
    private StateMachineWorkspaceViewModel BuildDesignerWorkspace()
    {
        var workspace = new StateMachineWorkspaceViewModel
        {
            IsReadOnlyMonitor = false,
            IsExecutionToolbarVisible = false,
            EditorMode = EditorMode.Design,
        };

        var pizzaDoc = GraphDocumentViewModel.FromDefinition(
            PizzaOrderMachineBase.Definition, Simulation.Resolver);
        var addressDoc = GraphDocumentViewModel.FromDefinition(
            AddressVerificationMachineBase.Definition);
        var kitchenDoc = GraphDocumentViewModel.FromDefinition(
            Simulation.KitchenDefinition);

        workspace.RegisterDocument(pizzaDoc);
        workspace.RegisterDocument(addressDoc);
        workspace.RegisterDocument(kitchenDoc);

        workspace.LayoutMode = WorkspaceLayoutMode.Single;
        workspace.Panes[0].OpenTab(pizzaDoc);
        workspace.ActiveDocument = pizzaDoc;
        return workspace;
    }
}
