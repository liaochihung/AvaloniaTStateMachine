using System.Collections.Concurrent;
using AvaloniaTStateMachine.Machines;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Simulation;

/// <summary>
/// Pizza Shop 示範應用總裝配：依角色注入 Single-Writer 互鎖與 StationHandshake，
/// 下行控制指令經 Command Queue 於 ScanCoordinator.OnBeforeScan 套用，UI 僅讀不可變遙測快照。
/// </summary>
public sealed class PizzaShopSimulation : IDisposable
{
    public const double ScanCycleMs = 20;

    private readonly ShopControlInterlock _shopControl = new();
    private readonly OrderStationInterlock _orderInterlock = new();
    private readonly KitchenInterlock _kitchenInterlock = new();
    private readonly KitchenStationMachine _kitchenStationHost;
    private readonly ConcurrentQueue<ShopCommand> _commands = new();
    private PizzaShopTelemetrySnapshot _telemetry;

    public IShopControlStatus ShopStatus => _shopControl;
    public IOrderStationStatus OrderStatus => _orderInterlock;
    public IKitchenStatus KitchenStatus => _kitchenInterlock;
    public StationHandshake<BakeOrderCommand, BakeOrderResult> KitchenHandshake { get; } = new();
    public PizzaShopTelemetrySnapshot CurrentTelemetry => Volatile.Read(ref _telemetry);

    public PizzaMachineResolver Resolver { get; } = new();
    public PizzaOrderMachine PizzaOrder { get; }
    public StateMachineInstance KitchenStation { get; }
    public StateMachineDefinition KitchenDefinition => _kitchenStationHost.BuildDefinition();
    public ScanCoordinator Coordinator { get; } = new();

    public PizzaShopSimulation(TimeProvider? timeProvider = null)
    {
        PizzaOrder = new PizzaOrderMachine(
            _shopControl,
            _orderInterlock,
            _kitchenInterlock,
            KitchenHandshake,
            timeProvider,
            Resolver);
        _kitchenStationHost = new KitchenStationMachine(_shopControl, _kitchenInterlock, KitchenHandshake);
        KitchenStation = _kitchenStationHost.BuildInstance(timeProvider);

        Coordinator.AddStation(PizzaOrder);
        Coordinator.AddStation(KitchenStation);
        Coordinator.OnBeforeScan = DrainCommands;
        Coordinator.OnAfterScan = PublishTelemetry;
        Coordinator.OnSafetyAbort = _ =>
        {
            _kitchenInterlock.IsOvenReady = false;
            PublishTelemetry();
        };
        Coordinator.OnReset = HandleReset;

        _telemetry = CaptureTelemetry();
    }

    public void Start()
    {
        Coordinator.StartAll();
        PublishTelemetry();
    }

    public void MakeCall()
    {
        if (PizzaOrder.State == MachineRunState.Idle)
            Coordinator.StartAll();

        _commands.Enqueue(new ShopCommand.MakeCall());
        PublishTelemetry();
    }

    /// <summary>
    /// 僅將 MakeCall 命令入隊，不呼叫 Coordinator.StartAll()。
    /// 整機啟動權責屬於 SupervisoryHost；本方法供已授權啟動後的 HMI 路徑使用。
    /// </summary>
    public void EnqueueCall()
    {
        _commands.Enqueue(new ShopCommand.MakeCall());
        PublishTelemetry();
    }

    public void SetMorePizza(bool value) => _commands.Enqueue(new ShopCommand.SetMorePizza(value));

    public void SetAddressValid(bool value) => _commands.Enqueue(new ShopCommand.SetAddressValid(value));

    public void SetConfirmOrder(bool value) => _commands.Enqueue(new ShopCommand.SetConfirmOrder(value));

    public void SetSimulateTimeout(bool value) => _commands.Enqueue(new ShopCommand.SetSimulateTimeout(value));

    public void SetStepDwellMs(int dwellMs) => _commands.Enqueue(new ShopCommand.SetStepDwellMs(dwellMs));

    public void RequestShutdown() => _commands.Enqueue(new ShopCommand.RequestShutdown());

    public void InjectKitchenFault() => _commands.Enqueue(new ShopCommand.InjectKitchenFault());

    public void EStop() => Coordinator.TriggerInterrupt(InterruptSignal.EStop);

    public void Reset() => Coordinator.ResetAll();

    public void Dispose() => Coordinator.Dispose();

    private void DrainCommands()
    {
        while (_commands.TryDequeue(out var command))
            ApplyCommand(command);
    }

    private void ApplyCommand(ShopCommand command)
    {
        switch (command)
        {
            case ShopCommand.MakeCall:
                _shopControl.IncomingCallSequence++;
                break;
            case ShopCommand.SetMorePizza c:
                _shopControl.MorePizza = c.Value;
                break;
            case ShopCommand.SetAddressValid c:
                _shopControl.AddressValid = c.Value;
                break;
            case ShopCommand.SetConfirmOrder c:
                _shopControl.ConfirmOrder = c.Value;
                break;
            case ShopCommand.SetSimulateTimeout c:
                _shopControl.SimulateTimeout = c.Value;
                break;
            case ShopCommand.SetStepDwellMs c:
                _shopControl.StepDwellMs = Math.Max(0, c.DwellMs);
                break;
            case ShopCommand.RequestShutdown:
                _shopControl.IsShutdownRequested = true;
                break;
            case ShopCommand.InjectKitchenFault:
                _shopControl.KitchenFaultRequested = true;
                break;
        }
    }

    private void HandleReset()
    {
        KitchenHandshake.Reset();
        _kitchenInterlock.IsOvenReady = false;
        _shopControl.IsShutdownRequested = false;
        _shopControl.KitchenFaultRequested = false;

        while (_commands.TryDequeue(out var command))
        {
            if (command is not (ShopCommand.MakeCall or ShopCommand.RequestShutdown or ShopCommand.InjectKitchenFault))
                ApplyCommand(command);
        }

        PizzaOrder.ResetRuntimeState(_shopControl.IncomingCallSequence);
        _kitchenStationHost.ResetRuntimeState();
        PublishTelemetry();
    }

    private void PublishTelemetry() => Volatile.Write(ref _telemetry, CaptureTelemetry());

    private PizzaShopTelemetrySnapshot CaptureTelemetry() =>
        new(
            _orderInterlock.OrdersSaved,
            _kitchenInterlock.PizzasBaked,
            _kitchenInterlock.IsOvenReady,
            KitchenHandshake.State,
            _kitchenInterlock.LastBakedReceipt);
}

public sealed class PizzaMachineResolver : ISubMachineResolver
{
    public StateMachineDefinition? Resolve(string name) => name switch
    {
        "AddressVerification" => AddressVerificationMachineBase.Definition,
        _ => null,
    };
}
