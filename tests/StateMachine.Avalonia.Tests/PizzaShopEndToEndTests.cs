using AvaloniaTStateMachine.Simulation;
using Microsoft.Extensions.Time.Testing;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

/// <summary>
/// Task 8 端對端行為測試：以 FakeTimeProvider + ScanCoordinator.ExecuteSingleCycle()
/// 確定性驗證 PizzaOrder 雙層流程、KitchenStation 並跑互鎖、超時、E-Stop 與復機。
/// </summary>
public sealed class PizzaShopEndToEndTests
{
    private static PizzaShopSimulation CreateSimulation(FakeTimeProvider time)
    {
        var simulation = new PizzaShopSimulation(time);
        simulation.Context.StepDwellMs = 0;
        return simulation;
    }

    private static void RunCycles(ScanCoordinator coordinator, int count)
    {
        for (var i = 0; i < count; i++)
            coordinator.ExecuteSingleCycle();
    }

    private static void RunUntil(Func<bool> condition, ScanCoordinator coordinator, int maxCycles = 200)
    {
        for (var i = 0; i < maxCycles && !condition(); i++)
            coordinator.ExecuteSingleCycle();
    }

    [Fact]
    public void 正常點餐_父層存單後KitchenStation同步烘烤完成()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);

        simulation.MakeCall();
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);

        RunUntil(() => simulation.Context.OrdersSaved == 1, simulation.Coordinator);
        Assert.Equal(1, simulation.Context.OrdersSaved);

        RunUntil(() => simulation.Context.PizzasBaked == 1, simulation.Coordinator);
        Assert.Equal(1, simulation.Context.PizzasBaked);
        Assert.Equal(0, simulation.Context.KitchenQueueCount);

        // 兩站皆持續迴圈運轉（Link 回到 Initialize / WaitOrder），不會誤入終態。
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Running, simulation.KitchenStation.State);

        // 第二層子狀態機确实走過完整驗證並由父層收斂到 SaveOrder。
        Assert.True(HasTransition(simulation.PizzaOrder, "CollectAddress"));
        Assert.True(HasTransition(simulation.PizzaOrder, "SaveOrder"));
        Assert.Contains(
            simulation.PizzaOrder.CaptureSnapshot().History,
            record => record.FromNodeId == "CollectAddress" && record.Port == "Done");
    }

    [Fact]
    public void 地址驗證失敗_第二層重試後父層取消點餐_Kitchen不动火()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.Context.AddressValid = false;

        simulation.MakeCall();
        RunUntil(() => HasTransition(simulation.PizzaOrder, "GoodbyeNoOrder"), simulation.Coordinator);

        Assert.True(HasTransition(simulation.PizzaOrder, "CancelOrder"));
        Assert.True(HasTransition(simulation.PizzaOrder, "GoodbyeNoOrder"));
        Assert.False(HasTransition(simulation.PizzaOrder, "SaveOrder"));
        Assert.Equal(0, simulation.Context.OrdersSaved);
        Assert.Equal(0, simulation.Context.PizzasBaked);
        Assert.Equal(0, simulation.Context.KitchenQueueCount);

        // 取消後回到迴圈，站機仍可在下一通電話續跑。
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);
    }

    [Fact]
    public void 點餐超時_PromptPizza超過2500ms走Timeout出口()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.Context.SimulateTimeout = true;

        simulation.MakeCall();
        RunUntil(() => simulation.PizzaOrder.CurrentNodeId == "PromptPizza", simulation.Coordinator);
        Assert.Equal("PromptPizza", simulation.PizzaOrder.CurrentNodeId);

        // 未超過 2500ms：Stay，不轉移。
        time.Advance(TimeSpan.FromMilliseconds(2000));
        simulation.Coordinator.ExecuteSingleCycle();
        Assert.Equal("PromptPizza", simulation.PizzaOrder.CurrentNodeId);

        // 超過 TimeoutMs：引擎確定性走 "Timeout" 出口。
        time.Advance(TimeSpan.FromMilliseconds(600));
        simulation.Coordinator.ExecuteSingleCycle();
        Assert.Equal("GoodbyeNoOrder", simulation.PizzaOrder.CurrentNodeId);

        RunCycles(simulation.Coordinator, 6);
        Assert.Equal(0, simulation.Context.OrdersSaved);
        Assert.Equal(0, simulation.Context.PizzasBaked);
    }

    [Fact]
    public void EStop_全站級聯Aborted_ResetAll後可重新運轉()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);

        simulation.MakeCall();
        RunCycles(simulation.Coordinator, 6);

        simulation.EStop();
        simulation.Coordinator.ExecuteSingleCycle();

        Assert.Equal(InterruptSignal.EStop, simulation.Coordinator.ActiveInterrupt);
        Assert.Equal(MachineRunState.Aborted, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Aborted, simulation.KitchenStation.State);

        // 中斷锁存期間：再多的 Scan 週期也不得推進任何站別。
        var frozenNode = simulation.PizzaOrder.CurrentNodeId;
        RunCycles(simulation.Coordinator, 5);
        Assert.Equal(frozenNode, simulation.PizzaOrder.CurrentNodeId);
        Assert.Equal(MachineRunState.Aborted, simulation.PizzaOrder.State);

        simulation.Reset();
        Assert.Equal(MachineRunState.Idle, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Idle, simulation.KitchenStation.State);
        Assert.Equal(InterruptSignal.None, simulation.Coordinator.ActiveInterrupt);

        Assert.Equal(2, simulation.Coordinator.StartAll());
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Running, simulation.KitchenStation.State);
    }

    [Fact]
    public void Dwell節奏_未達StepDwellMs不轉移_推進TimeProvider後才前進()
    {
        var time = new FakeTimeProvider();
        using var simulation = new PizzaShopSimulation(time);
        Assert.Equal(PizzaShopContext.DefaultStepDwellMs, simulation.Context.StepDwellMs);

        simulation.Start();

        // Initialize 停留中：dwell 未_elapsed 前任何 Tick 都不轉移。
        RunCycles(simulation.Coordinator, 3);
        Assert.Equal("Initialize", simulation.PizzaOrder.CurrentNodeId);

        time.Advance(TimeSpan.FromMilliseconds(simulation.Context.StepDwellMs));
        simulation.Coordinator.ExecuteSingleCycle();
        Assert.Equal("WaitForCall", simulation.PizzaOrder.CurrentNodeId);

        // 未點餐：WaitForCall 持續 Stay，Kitchen 也待命。
        RunCycles(simulation.Coordinator, 5);
        Assert.Equal("WaitForCall", simulation.PizzaOrder.CurrentNodeId);
        Assert.Equal(0, simulation.Context.OrdersSaved);
    }

    [Fact]
    public void Shutdown請求_WaitForCall走Shutdown出口全站收尾()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);

        simulation.Start();
        RunUntil(() => simulation.PizzaOrder.CurrentNodeId == "WaitForCall", simulation.Coordinator);

        simulation.Context.RequestShutdown();
        RunUntil(() => simulation.PizzaOrder.State == MachineRunState.Completed, simulation.Coordinator);

        Assert.Equal("Shutdown", simulation.PizzaOrder.FinalOutcome);
        Assert.Equal("Shutdown", simulation.PizzaOrder.CaptureSnapshot().FinalOutcome);

        RunUntil(() => simulation.KitchenStation.State == MachineRunState.Completed, simulation.Coordinator);
        Assert.Equal("Done", simulation.KitchenStation.FinalOutcome);
    }

    private static bool HasTransition(StateMachineInstance machine, string nodeId) =>
        machine.CaptureSnapshot().History.Any(record =>
            record.ToNodeId == nodeId || record.FromNodeId == nodeId);
}