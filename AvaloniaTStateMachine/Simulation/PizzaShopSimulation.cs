using AvaloniaTStateMachine.Machines;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Simulation;

/// <summary>
/// Pizza Shop 示範應用總裝配：共享 context、雙層 PizzaOrder＋並跑 KitchenStation、
/// 單一 ScanCoordinator；UI 與端對端測試皆以此為唯一進入點。
/// </summary>
public sealed class PizzaShopSimulation : IDisposable
{
    public const double ScanCycleMs = 20;

    public PizzaShopContext Context { get; } = new();
    public PizzaMachineResolver Resolver { get; } = new();
    public PizzaOrderMachine PizzaOrder { get; }
    public StateMachineInstance KitchenStation { get; }
    public ScanCoordinator Coordinator { get; } = new();

    public PizzaShopSimulation(TimeProvider? timeProvider = null)
    {
        PizzaOrder = new PizzaOrderMachine(Context, timeProvider, Resolver);
        KitchenStation = new KitchenStationMachine(Context).BuildInstance(timeProvider);
        Coordinator.AddStation(PizzaOrder);
        Coordinator.AddStation(KitchenStation);
    }

    public void Start() => Coordinator.StartAll();

    public void MakeCall()
    {
        if (PizzaOrder.State == MachineRunState.Idle)
            Coordinator.StartAll();

        Context.RequestCall();
    }

    public void EStop() => Coordinator.TriggerInterrupt(InterruptSignal.EStop);

    public void Reset()
    {
        Context.ResetShutdown();
        Coordinator.ResetAll();
    }

    public void Dispose()
    {
        Coordinator.Dispose();
        Context.RequestShutdown();
    }
}

public sealed class PizzaMachineResolver : ISubMachineResolver
{
    public StateMachineDefinition? Resolve(string name) => name switch
    {
        "AddressVerification" => AddressVerificationMachineBase.Definition,
        _ => null,
    };
}