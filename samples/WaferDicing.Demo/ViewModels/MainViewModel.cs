using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using StateMachine.Supervisory;
using WaferDicing.Demo.Logging;
using WaferDicing.Demo.Machines;
using WaferDicing.Demo.Simulation;

namespace WaferDicing.Demo.ViewModels;

public enum HmiPage
{
    ControlPanel,
    FlowMonitor,
    Designer,
    Alarms,
}

public sealed record CassetteSlotRow(int SlotIndex, WaferSlotStatus Status, bool IsZSlotHere);

public sealed record WaferProductionRow(
    string TimeText,
    string LotSlotText,
    string RecipeName,
    WaferSlotStatus Outcome,
    string Detail,
    string CycleTimeText,
    string BladeText,
    bool IsRejected);

public sealed partial class MainViewModel : ViewModelBase
{
    private static readonly int[] SpeedDwellMs = [700, 350, 80];
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    private int _shutdownStarted;
    private readonly ILogger _logger;
    private readonly IDisposable _auditSubscription;
    private SupervisoryCapabilities _capabilities;
    private IReadOnlyList<AlarmRecord>? _activeAlarmsSource;
    private IReadOnlyList<AlarmRecord>? _alarmHistorySource;

    public StateMachineWorkspaceViewModel Workspace { get; }

    public StateMachineWorkspaceViewModel DesignerWorkspace { get; }

    public WaferDicingSimulation Simulation { get; }

    public SupervisoryHost SupervisoryHost { get; }

    public IReadOnlyList<string> SpeedLabels { get; } = ["Slow (700ms)", "Normal (350ms)", "Fast (80ms)"];

    public IReadOnlyList<string> VisionModeLabels { get; } = ["Pass", "RetryThenPass", "Fail", "Timeout"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsControlPanelPage),
        nameof(IsFlowMonitorPage),
        nameof(IsDesignerPage),
        nameof(IsAlarmsPage),
        nameof(IsEngineeringPage),
        nameof(EngineeringPageTitle),
        nameof(EngineeringPageHint))]
    private HmiPage _selectedPage = HmiPage.ControlPanel;

    public bool IsControlPanelPage => SelectedPage == HmiPage.ControlPanel;

    public bool IsFlowMonitorPage => SelectedPage == HmiPage.FlowMonitor;

    public bool IsDesignerPage => SelectedPage == HmiPage.Designer;

    public bool IsEngineeringPage => SelectedPage is HmiPage.FlowMonitor or HmiPage.Designer;

    public string EngineeringPageTitle => SelectedPage == HmiPage.Designer
        ? "ENGINEERING — OFFLINE DESIGNER"
        : "ENGINEERING — LIVE FLOW MONITOR";

    public string EngineeringPageHint => SelectedPage == HmiPage.Designer
        ? "(Ctrl+Shift+D / Esc to return)"
        : "(Ctrl+Shift+M / Esc to return)";

    public bool IsAlarmsPage => SelectedPage == HmiPage.Alarms;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemRunning), nameof(IsSystemPaused), nameof(IsSystemFaultOrEStop))]
    private SystemState _systemState;

    public bool IsSystemRunning => SystemState == SystemState.Running;

    public bool IsSystemPaused => SystemState == SystemState.Paused;

    public bool IsSystemFaultOrEStop => SystemState is SystemState.Faulted or SystemState.EmergencyStopped;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAutoMode), nameof(IsManualMode), nameof(IsMaintenanceMode))]
    private SystemMode _systemMode;

    public bool IsAutoMode => SystemMode == SystemMode.Auto;

    public bool IsManualMode => SystemMode == SystemMode.Manual;

    public bool IsMaintenanceMode => SystemMode == SystemMode.Maintenance;

    public ObservableCollection<AlarmRecord> ActiveAlarms { get; } = new();

    public ObservableCollection<AlarmRecord> AlarmHistory { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveAlarms))]
    private int _activeAlarmCount;

    public bool HasActiveAlarms => ActiveAlarmCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommandFeedback))]
    private string? _lastCommandFeedback;

    public bool HasCommandFeedback => LastCommandFeedback is not null;

    [ObservableProperty]
    private bool _isHomed;

    [ObservableProperty]
    private bool _isRecipeLoaded;

    [ObservableProperty]
    private bool _safetyDoorClosed = true;

    [ObservableProperty]
    private bool _coolantFlowOk = true;

    [ObservableProperty]
    private int _selectedSpeedIndex = 1;

    [ObservableProperty]
    private int _selectedVisionModeIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BladeCheckOkSelected), nameof(BladeReplaceRequiredSelected))]
    private SimulatedBladeCheckMode _bladeCheckMode = SimulatedBladeCheckMode.Ok;

    public bool BladeCheckOkSelected
    {
        get => BladeCheckMode == SimulatedBladeCheckMode.Ok;
        set
        {
            if (value)
                BladeCheckMode = SimulatedBladeCheckMode.Ok;
        }
    }

    public bool BladeReplaceRequiredSelected
    {
        get => BladeCheckMode == SimulatedBladeCheckMode.ReplaceRequired;
        set
        {
            if (value)
                BladeCheckMode = SimulatedBladeCheckMode.ReplaceRequired;
        }
    }

    [ObservableProperty]
    private long _bladeReplacementsCount;

    [ObservableProperty]
    private bool _isAirBlowActive;

    [ObservableProperty]
    private bool _isVacuumChuckLocked;

    [ObservableProperty]
    private int _simulatedRpm;

    [ObservableProperty]
    private WashPhase _washPhase;

    [ObservableProperty]
    private bool _transferBusy;

    [ObservableProperty]
    private bool _isCassetteLoaded;

    [ObservableProperty]
    private bool _canUnloadCassette;

    [ObservableProperty]
    private bool _isCassetteMapped;

    [ObservableProperty]
    private int _cassetteZSlot;

    [ObservableProperty]
    private int _detectedWaferCount;

    [ObservableProperty]
    private int _wafersCompleted;

    [ObservableProperty]
    private int _wafersRejected;

    [ObservableProperty]
    private string _loadedRecipeText = "Not Loaded";

    [ObservableProperty]
    private int _currentCassetteNumber;

    [ObservableProperty]
    private int _totalWafersCompleted;

    [ObservableProperty]
    private int _totalWafersRejected;

    [ObservableProperty]
    private string _yieldText = "--";

    [ObservableProperty]
    private string _lastCycleTimeText = "--";

    [ObservableProperty]
    private string _estimatedUphText = "--";

    [ObservableProperty]
    private bool _hasProductionRecords;

    public ObservableCollection<CassetteSlotRow> CassetteSlots { get; } = new();

    public ObservableCollection<WaferProductionRow> ProductionRecords { get; } = new();

    [ObservableProperty]
    private string _dicingSawStatusText = "DicingSaw: Idle";

    [ObservableProperty]
    private string _cassetteStatusText = "CassetteStation: Idle";

    [ObservableProperty]
    private string _transferHandlerStatusText = "TransferHandler: Idle";

    [ObservableProperty]
    private string _spindleStatusText = "SpindleStation: Idle";

    [ObservableProperty]
    private string _washStationStatusText = "WashStation: Idle";

    [ObservableProperty]
    private bool _visionSubMachineActive;

    [ObservableProperty]
    private string _visionSubMachineText = "Standby";

    [ObservableProperty]
    private string _activeInterruptText = "None";

    public MainViewModel() : this(null, null)
    {
    }

    public MainViewModel(TimeProvider? timeProvider, ILogger? logger = null)
    {
        _logger = (logger ?? Log.Logger).ForContext<MainViewModel>();
        Simulation = new WaferDicingSimulation(timeProvider);
        SupervisoryHost = new SupervisoryHost(
            Simulation.Coordinator,
            new SupervisoryOptions
            {
                TimeProvider = timeProvider,
                FaultPolicy = FaultPolicy.AbortOtherStations,
            });
        _auditSubscription = WaferDicingLogging.AttachSupervisoryAudit(SupervisoryHost, _logger);
        Simulation.ProductionRecorded += OnProductionRecorded;
        _capabilities = SupervisoryHost.CurrentSnapshot.Capabilities;
        Workspace = BuildWorkspace();
        DesignerWorkspace = BuildDesignerWorkspace();

        Workspace.IsPollingPaused = SelectedPage != HmiPage.FlowMonitor;
        RefreshTelemetry();
    }

    partial void OnSelectedPageChanged(HmiPage value) =>
        Workspace.IsPollingPaused = value != HmiPage.FlowMonitor;

    [RelayCommand]
    private void SelectPage(HmiPage page) => SelectedPage = page;

    [RelayCommand]
    private void ToggleAlarmsPage() =>
        SelectedPage = SelectedPage == HmiPage.Alarms ? HmiPage.ControlPanel : HmiPage.Alarms;

    [RelayCommand]
    private void ToggleFlowMonitorPage() =>
        SelectedPage = SelectedPage == HmiPage.FlowMonitor ? HmiPage.ControlPanel : HmiPage.FlowMonitor;

    [RelayCommand]
    private void ToggleDesignerPage() =>
        SelectedPage = SelectedPage == HmiPage.Designer ? HmiPage.ControlPanel : HmiPage.Designer;

    [RelayCommand]
    private void ReturnToControlPanel() => SelectedPage = HmiPage.ControlPanel;

    public bool CanStart => _capabilities.Start.IsAllowed;
    public bool CanPause => _capabilities.Pause.IsAllowed;
    public bool CanResume => _capabilities.Resume.IsAllowed;
    public bool CanStepOnce => _capabilities.StepOnce.IsAllowed;
    public bool CanStop => _capabilities.Stop.IsAllowed;
    public bool CanReset => _capabilities.Reset.IsAllowed;
    public bool CanTriggerEmergencyStop => _capabilities.EmergencyStop.IsAllowed;
    public bool CanSetMode(SystemMode mode) => _capabilities.SetMode.IsAllowed && mode != SystemMode;
    public bool CanInjectCoolantFault => IsSystemRunning;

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
    public string? InjectCoolantFaultBlockedReason => CanInjectCoolantFault
        ? null
        : $"Coolant fault injection is only allowed while Running (current state: {SystemState}).";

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
    public string InjectCoolantFaultToolTip =>
        InjectCoolantFaultBlockedReason ?? "Inject a simulated coolant loss fault into SpindleStation.";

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

    [RelayCommand]
    private void CompleteHoming() =>
        EnqueueSimulationCommand(() => Simulation.CompleteHoming(), "Complete homing");

    [RelayCommand]
    private void LoadRecipe() =>
        EnqueueSimulationCommand(() => Simulation.LoadRecipe(), "Recipe load");

    [RelayCommand]
    private void LoadMixedCassette() =>
        EnqueueSimulationCommand(
            () => Simulation.LoadCassette(BuildMixedOccupancy(Simulation.CassetteStation.SlotCount)),
            "Mixed cassette load");

    [RelayCommand]
    private void LoadFullCassette() =>
        EnqueueSimulationCommand(() => Simulation.LoadCassette(), "Full cassette load");

    [RelayCommand]
    private void LoadEmptyCassette() =>
        EnqueueSimulationCommand(
            () => Simulation.LoadCassette(new bool[Simulation.CassetteStation.SlotCount]),
            "Empty cassette load");

    [RelayCommand(CanExecute = nameof(CanUnloadCassette))]
    private void UnloadCassette() =>
        EnqueueSimulationCommand(() => Simulation.UnloadCassette(), "Take away cassette");

    [RelayCommand(CanExecute = nameof(CanInjectCoolantFault))]
    private void InjectCoolantFault()
    {
        var hostState = SupervisoryHost.CurrentSnapshot.State;
        if (hostState == SystemState.Running)
        {
            Simulation.InjectCoolantFault();
            LastCommandFeedback = null;
            return;
        }

        LastCommandFeedback =
            $"Coolant fault injection is only allowed while Running (current state: {hostState}).";
        RefreshTelemetry();
    }

    private void EnqueueSimulationCommand(Action enqueue, string label)
    {
        enqueue();
        _logger.Information("Operator action queued: {Action}", label);
        LastCommandFeedback = IsSystemRunning || IsSystemPaused
            ? null
            : $"{label} queued; it takes effect when the scan cycle resumes.";
        RefreshTelemetry();
    }

    private static bool[] BuildMixedOccupancy(int slotCount)
    {
        var occupancy = new bool[slotCount];
        for (var i = 0; i < slotCount; i++)
            occupancy[i] = i % 3 != 2;
        return occupancy;
    }

    partial void OnSafetyDoorClosedChanged(bool value)
    {
        if (Simulation.CurrentTelemetry.IsSafetyDoorClosed != value)
            Simulation.SetSafetyDoorClosed(value);
    }

    partial void OnCoolantFlowOkChanged(bool value)
    {
        if (Simulation.CurrentTelemetry.IsCoolantFlowOk != value)
            Simulation.SetCoolantFlowOk(value);
    }

    partial void OnSelectedSpeedIndexChanged(int value)
    {
        if (value >= 0 && value < SpeedDwellMs.Length)
            Simulation.SetStepDwellMs(SpeedDwellMs[value]);
    }

    partial void OnSelectedVisionModeIndexChanged(int value)
    {
        var mode = MapVisionMode(value);
        if (mode.HasValue && Simulation.CurrentTelemetry.VisionMode != mode.Value)
            Simulation.SetVisionOutcome(mode.Value);
    }

    partial void OnBladeCheckModeChanged(SimulatedBladeCheckMode value)
    {
        if (Simulation.CurrentTelemetry.BladeCheckMode != value)
            Simulation.SetBladeCheckMode(value);
    }

    private static SimulatedVisionMode? MapVisionMode(int index) => index switch
    {
        0 => SimulatedVisionMode.Pass,
        1 => SimulatedVisionMode.RetryThenPass,
        2 => SimulatedVisionMode.Fail,
        3 => SimulatedVisionMode.Timeout,
        _ => null,
    };

    private static int IndexOfVisionMode(SimulatedVisionMode mode) => mode switch
    {
        SimulatedVisionMode.Pass => 0,
        SimulatedVisionMode.RetryThenPass => 1,
        SimulatedVisionMode.Fail => 2,
        SimulatedVisionMode.Timeout => 3,
        _ => 0,
    };

    [RelayCommand]
    private Task AcknowledgeAlarmAsync(Guid alarmId) =>
        RunSupervisoryCommandAsync(host => host.AcknowledgeAlarmAsync(alarmId));

    [RelayCommand]
    private Task AcknowledgeAllAlarmsAsync() =>
        RunSupervisoryCommandAsync(static host => host.AcknowledgeAllAlarmsAsync());

    [RelayCommand]
    private Task ClearAlarmAsync(Guid alarmId) =>
        RunSupervisoryCommandAsync(host => host.ClearAlarmAsync(alarmId));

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
        if (!result.IsAccepted)
        {
            _logger.Warning(
                "Supervisory command rejected: {RejectionCode} - {Message}",
                result.RejectionCode,
                result.Message);
        }

        LastCommandFeedback = result.IsAccepted
            ? null
            : result.Message ?? result.RejectionCode ?? "Command was rejected.";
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
        IsHomed = telemetry.IsHomed;
        IsRecipeLoaded = telemetry.IsRecipeLoaded;
        SafetyDoorClosed = telemetry.IsSafetyDoorClosed;
        CoolantFlowOk = telemetry.IsCoolantFlowOk;
        SelectedVisionModeIndex = IndexOfVisionMode(telemetry.VisionMode);
        BladeCheckMode = telemetry.BladeCheckMode;
        BladeReplacementsCount = telemetry.BladeReplacementsCount;
        IsAirBlowActive = telemetry.IsAirBlowActive;
        SimulatedRpm = telemetry.SimulatedRpm;
        IsVacuumChuckLocked = telemetry.IsVacuumChuckLocked;
        WashPhase = telemetry.WashPhase;
        TransferBusy = telemetry.TransferBusy;
        IsCassetteLoaded = telemetry.IsCassetteLoaded;
        IsCassetteMapped = telemetry.IsCassetteMapped;
        CassetteZSlot = telemetry.CassetteZSlot;
        DetectedWaferCount = telemetry.DetectedWaferCount;
        WafersCompleted = telemetry.WafersCompleted;
        WafersRejected = telemetry.WafersRejected;
        LoadedRecipeText = telemetry.LoadedRecipe is { } recipe
            ? $"{recipe.Name} · {recipe.SimulatedRpm:N0} RPM"
            : "Not Loaded";
        CurrentCassetteNumber = telemetry.CurrentCassetteNumber;
        TotalWafersCompleted = telemetry.TotalWafersCompleted;
        TotalWafersRejected = telemetry.TotalWafersRejected;
        var totalProcessed = telemetry.TotalWafersCompleted + telemetry.TotalWafersRejected;
        YieldText = totalProcessed == 0
            ? "--"
            : $"{100.0 * telemetry.TotalWafersCompleted / totalProcessed:F1}%";
        LastCycleTimeText = telemetry.LastCycleTime is { } cycle
            ? $"{cycle.TotalSeconds:F2} s"
            : "--";
        EstimatedUphText = FormatEstimatedUph(telemetry.ProductionRecords);
        SyncCassetteSlots(telemetry.CassetteSlots, telemetry.CassetteZSlot);
        SyncProductionRecords(telemetry.ProductionRecords);

        var nextCanUnload = telemetry.IsCassetteLoaded
            && telemetry.IsCassetteMapped
            && !telemetry.TransferBusy
            && telemetry.WashPhase == WashPhase.Idle
            && !telemetry.IsVacuumChuckLocked
            && telemetry.CassetteSlots.All(slot =>
                slot is WaferSlotStatus.Empty or WaferSlotStatus.Completed or WaferSlotStatus.Rejected);
        if (CanUnloadCassette != nextCanUnload)
        {
            CanUnloadCassette = nextCanUnload;
            UnloadCassetteCommand.NotifyCanExecuteChanged();
        }

        var controlSnapshot = Simulation.Coordinator.CurrentSnapshot;
        DicingSawStatusText = FormatStationText("DicingSaw", controlSnapshot);
        CassetteStatusText = FormatStationText("CassetteStation", controlSnapshot);
        TransferHandlerStatusText = FormatStationText("TransferHandler", controlSnapshot);
        SpindleStatusText = FormatStationText("SpindleStation", controlSnapshot);
        WashStationStatusText = FormatStationText("WashStation", controlSnapshot);

        var sawRuntime = FindStation(controlSnapshot, "DicingSaw");
        var visionSubMachine = sawRuntime?.ActiveSubMachine;
        VisionSubMachineActive = visionSubMachine is not null;
        VisionSubMachineText = visionSubMachine is null
            ? "Standby"
            : $"{visionSubMachine.State} @ {visionSubMachine.CurrentNodeId ?? "-"}";

        var interrupt = Simulation.Coordinator.ActiveInterrupt;
        ActiveInterruptText = (interrupt != InterruptSignal.None
                ? interrupt
                : controlSnapshot?.ActiveInterrupt ?? InterruptSignal.None) switch
        {
            InterruptSignal.EStop => "E-STOP",
            InterruptSignal.SafetyGuard => "SafetyGuard",
            _ => "None",
        };
    }

    private static MachineRuntimeSnapshot? FindStation(SystemRuntimeSnapshot? snapshot, string machineName) =>
        snapshot?.Stations.FirstOrDefault(s => s.MachineName == machineName);

    private static string FormatStationText(string machineName, SystemRuntimeSnapshot? snapshot)
    {
        var runtime = FindStation(snapshot, machineName);
        var state = runtime?.State ?? MachineRunState.Idle;
        return runtime?.CurrentNodeId is { } nodeId
            ? $"{machineName}: {state} @ {nodeId}"
            : $"{machineName}: {state}";
    }

    private void SyncCassetteSlots(IReadOnlyList<WaferSlotStatus> slots, int zSlot)
    {
        var rows = new List<CassetteSlotRow>(slots.Count);
        for (var i = 0; i < slots.Count; i++)
            rows.Add(new CassetteSlotRow(i, slots[i], i == zSlot));

        if (rows.Count == CassetteSlots.Count && rows.SequenceEqual(CassetteSlots))
            return;

        CassetteSlots.Clear();
        foreach (var row in rows)
            CassetteSlots.Add(row);
    }

    private void SyncProductionRecords(IReadOnlyList<WaferProductionRecord> records)
    {
        HasProductionRecords = records.Count > 0;
        var rows = new List<WaferProductionRow>(records.Count);
        foreach (var record in records)
        {
            rows.Add(new WaferProductionRow(
                record.CompletedAt.ToLocalTime().ToString("HH:mm:ss"),
                $"Lot #{record.CassetteNumber} · S{record.SlotIndex}",
                record.RecipeName,
                record.Outcome,
                record.Detail ?? "-",
                $"{record.CycleTime.TotalSeconds:F2} s",
                record.BladeReplaced ? "Blade Replaced" : "Blade OK",
                record.Outcome == WaferSlotStatus.Rejected));
        }

        if (rows.Count == ProductionRecords.Count && rows.SequenceEqual(ProductionRecords))
            return;

        ProductionRecords.Clear();
        foreach (var row in rows)
            ProductionRecords.Add(row);
    }

    private static string FormatEstimatedUph(IReadOnlyList<WaferProductionRecord> records)
    {
        if (records.Count == 0)
            return "--";

        var avgSeconds = records.Average(r => r.CycleTime.TotalSeconds);
        return avgSeconds <= 0.001 ? "--" : $"{3600.0 / avgSeconds:F0} WPH";
    }

    private void OnProductionRecorded(WaferProductionRecord record) =>
        _logger.Information(
            "ProductionRecord Lot #{CassetteNumber} Slot {SlotIndex} [{Recipe}] -> {Outcome} ({Detail}), CycleTime={CycleSeconds:F2}s, BladeReplaced={BladeReplaced}",
            record.CassetteNumber,
            record.SlotIndex,
            record.RecipeName,
            record.Outcome,
            record.Detail ?? "-",
            record.CycleTime.TotalSeconds,
            record.BladeReplaced);

    private void NotifyCommandAvailabilityChanged()
    {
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
        OnPropertyChanged(nameof(InjectCoolantFaultBlockedReason));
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
        OnPropertyChanged(nameof(InjectCoolantFaultToolTip));

        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        ResumeCommand.NotifyCanExecuteChanged();
        StepOnceCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
        TriggerEmergencyStopCommand.NotifyCanExecuteChanged();
        SetModeCommand.NotifyCanExecuteChanged();
        InjectCoolantFaultCommand.NotifyCanExecuteChanged();
    }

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

    public async ValueTask ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
            return;

        Simulation.Coordinator.StopLoop();

        try
        {
            await SupervisoryHost.DisposeAsync().AsTask()
                .WaitAsync(ShutdownTimeout)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        Simulation.ProductionRecorded -= OnProductionRecorded;
        _auditSubscription.Dispose();
        Simulation.Dispose();
        Workspace.Dispose();
        DesignerWorkspace.Dispose();
    }

    public void Shutdown() => ShutdownAsync().AsTask().GetAwaiter().GetResult();

    private GraphDocumentViewModel[] BuildMachineDocuments() =>
    [
        GraphDocumentViewModel.FromDefinition(DicingSawMachineBase.Definition, Simulation.Resolver),
        GraphDocumentViewModel.FromDefinition(VisionAlignmentMachineBase.Definition),
        GraphDocumentViewModel.FromDefinition(Simulation.CassetteStation.BuildDefinition()),
        GraphDocumentViewModel.FromDefinition(Simulation.TransferHandler.BuildDefinition()),
        GraphDocumentViewModel.FromDefinition(Simulation.SpindleStation.BuildDefinition()),
        GraphDocumentViewModel.FromDefinition(Simulation.WashStation.BuildDefinition()),
    ];

    private StateMachineWorkspaceViewModel BuildWorkspace()
    {
        var workspace = new StateMachineWorkspaceViewModel();
        var documents = BuildMachineDocuments();
        foreach (var document in documents)
            workspace.RegisterDocument(document);

        workspace.LayoutMode = WorkspaceLayoutMode.Single;
        workspace.Panes[0].OpenTab(documents[0]);
        workspace.ActiveDocument = documents[0];
        workspace.IsReadOnlyMonitor = true;
        workspace.IsExecutionToolbarVisible = false;
        workspace.EditorMode = EditorMode.Monitor;
        workspace.AttachCoordinator(Simulation.Coordinator);
        return workspace;
    }

    private StateMachineWorkspaceViewModel BuildDesignerWorkspace()
    {
        var workspace = new StateMachineWorkspaceViewModel
        {
            IsReadOnlyMonitor = false,
            IsExecutionToolbarVisible = false,
            EditorMode = EditorMode.Design,
        };

        var documents = BuildMachineDocuments();
        foreach (var document in documents)
            workspace.RegisterDocument(document);

        workspace.LayoutMode = WorkspaceLayoutMode.Single;
        workspace.Panes[0].OpenTab(documents[0]);
        workspace.ActiveDocument = documents[0];
        return workspace;
    }
}
