using AvaloniaTStateMachine.Machines;
using AvaloniaTStateMachine.Simulation;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace AvaloniaTStateMachine.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    private static readonly int[] SpeedDwellMs = [700, 350, 80];

    public StateMachineWorkspaceViewModel Workspace { get; }
    public PizzaShopSimulation Simulation { get; }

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
    private string _kitchenQueueText = "Kitchen Queue: Empty";

    [ObservableProperty]
    private string _stationStateText = "Idle";

    public MainViewModel()
    {
        Simulation = new PizzaShopSimulation();
        Workspace = BuildWorkspace();
    }

    partial void OnMorePizzaChanged(bool value) => Simulation.Context.MorePizza = value;
    partial void OnAddressValidChanged(bool value) => Simulation.Context.AddressValid = value;
    partial void OnConfirmOrderChanged(bool value) => Simulation.Context.ConfirmOrder = value;
    partial void OnSimulateTimeoutChanged(bool value) => Simulation.Context.SimulateTimeout = value;

    partial void OnSelectedSpeedIndexChanged(int value)
    {
        if (value >= 0 && value < SpeedDwellMs.Length)
            Simulation.Context.StepDwellMs = SpeedDwellMs[value];
    }

    [RelayCommand]
    private void MakeCall()
    {
        Simulation.MakeCall();
        RefreshTelemetry();
    }

    public void StartScanLoop()
    {
        Simulation.Coordinator.StartLoop(PizzaShopSimulation.ScanCycleMs);
        RefreshTelemetry();
    }

    public void RefreshTelemetry()
    {
        var context = Simulation.Context;
        OrdersSaved = context.OrdersSaved;
        PizzasBaked = context.PizzasBaked;
        KitchenQueueText = context.KitchenQueueCount > 0
            ? $"Kitchen Queue: {context.KitchenQueueCount}"
            : "Kitchen Queue: Empty";

        var interrupt = Simulation.Coordinator.ActiveInterrupt;
        StationStateText = interrupt != InterruptSignal.None
            ? $"E-STOP ({Simulation.PizzaOrder.State})"
            : $"PizzaOrder: {Simulation.PizzaOrder.State} | Kitchen: {Simulation.KitchenStation.State}";
    }

    public void Shutdown()
    {
        Simulation.Context.RequestShutdown();
        Simulation.Coordinator.StopLoop();
        Simulation.Coordinator.Dispose();
        Workspace.Dispose();
    }

    private StateMachineWorkspaceViewModel BuildWorkspace()
    {
        var workspace = new StateMachineWorkspaceViewModel();

        var pizzaDoc = GraphDocumentViewModel.FromDefinition(
            PizzaOrderMachineBase.Definition, Simulation.Resolver);
        var addressDoc = GraphDocumentViewModel.FromDefinition(
            AddressVerificationMachineBase.Definition);
        var kitchenDoc = GraphDocumentViewModel.FromDefinition(
            new KitchenStationMachine(Simulation.Context).BuildDefinition());

        workspace.RegisterDocument(pizzaDoc);
        workspace.RegisterDocument(addressDoc);
        workspace.RegisterDocument(kitchenDoc);

        workspace.LayoutMode = WorkspaceLayoutMode.ThreePane;
        workspace.Panes[0].OpenTab(pizzaDoc);
        workspace.Panes[1].OpenTab(addressDoc);
        workspace.Panes[2].OpenTab(kitchenDoc);
        workspace.ActiveDocument = pizzaDoc;
        workspace.EditorMode = EditorMode.Monitor;
        workspace.AttachCoordinator(Simulation.Coordinator);
        return workspace;
    }
}