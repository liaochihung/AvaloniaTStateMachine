using AvaloniaTStateMachine.Simulation;
using Microsoft.Extensions.Time.Testing;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

/// <summary>
/// PizzaShop 端對端行為測試：以 FakeTimeProvider + ScanCoordinator.ExecuteSingleCycle()
/// 確定性驗證 Single-Writer 互鎖、StationHandshake 1-to-1 交接、Command Queue、超時、E-Stop 與 OnReset 復機。
/// </summary>
public sealed class PizzaShopEndToEndTests
{
    private static PizzaShopSimulation CreateSimulation(FakeTimeProvider time)
    {
        var simulation = new PizzaShopSimulation(time);
        simulation.SetStepDwellMs(0);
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

        RunUntil(() => simulation.OrderStatus.OrdersSaved == 1, simulation.Coordinator);
        Assert.Equal(1, simulation.OrderStatus.OrdersSaved);

        RunUntil(
            () => simulation.KitchenStatus.PizzasBaked == 1 && simulation.KitchenHandshake.State == HandshakeState.Idle,
            simulation.Coordinator);
        Assert.Equal(1, simulation.KitchenStatus.PizzasBaked);
        Assert.Equal(HandshakeState.Idle, simulation.KitchenHandshake.State);
        Assert.Equal("Pizza #1 baked", simulation.CurrentTelemetry.LastBakedReceipt);
        Assert.True(simulation.CurrentTelemetry.IsOvenReady);

        // 兩站皆持續迴圈運轉（Link 回到 Initialize / WaitOrder），不會誤入終態。
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Running, simulation.KitchenStation.State);

        // 第二層子狀態機確實走過完整驗證並由父層收斂到 SaveOrder。
        Assert.True(HasTransition(simulation.PizzaOrder, "CollectAddress"));
        Assert.True(HasTransition(simulation.PizzaOrder, "SaveOrder"));
        Assert.Contains(
            simulation.PizzaOrder.CaptureSnapshot().History,
            record => record.FromNodeId == "CollectAddress" && record.Port == "Done");
    }

    [Fact]
    public void 地址驗證失敗_第二層重試後父層取消點餐_Kitchen不動火()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.SetAddressValid(false);

        simulation.MakeCall();
        RunUntil(() => HasTransition(simulation.PizzaOrder, "GoodbyeNoOrder"), simulation.Coordinator);

        Assert.True(HasTransition(simulation.PizzaOrder, "CancelOrder"));
        Assert.True(HasTransition(simulation.PizzaOrder, "GoodbyeNoOrder"));
        Assert.False(HasTransition(simulation.PizzaOrder, "SaveOrder"));
        Assert.Equal(0, simulation.OrderStatus.OrdersSaved);
        Assert.Equal(0, simulation.KitchenStatus.PizzasBaked);
        Assert.Equal(HandshakeState.Idle, simulation.KitchenHandshake.State);

        // 取消後回到迴圈，站機仍可在下一通電話續跑。
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);
    }

    [Fact]
    public void 點餐超時_PromptPizza超過2500ms走Timeout出口()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);
        simulation.SetSimulateTimeout(true);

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
        Assert.Equal(0, simulation.OrderStatus.OrdersSaved);
        Assert.Equal(0, simulation.KitchenStatus.PizzasBaked);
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
        Assert.False(simulation.KitchenStatus.IsOvenReady);

        // 中斷鎖存期間：再多的 Scan 週期也不得推進任何站別。
        var frozenNode = simulation.PizzaOrder.CurrentNodeId;
        RunCycles(simulation.Coordinator, 5);
        Assert.Equal(frozenNode, simulation.PizzaOrder.CurrentNodeId);
        Assert.Equal(MachineRunState.Aborted, simulation.PizzaOrder.State);

        simulation.Reset();
        Assert.Equal(MachineRunState.Idle, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Idle, simulation.KitchenStation.State);
        Assert.Equal(InterruptSignal.None, simulation.Coordinator.ActiveInterrupt);
        Assert.Equal(HandshakeState.Idle, simulation.KitchenHandshake.State);

        Assert.Equal(2, simulation.Coordinator.StartAll());
        Assert.Equal(MachineRunState.Running, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Running, simulation.KitchenStation.State);
    }

    [Fact]
    public void EStop於烘烤握手期間發生_CoordinatorResetAll透過OnReset清理Handshake與Interlock後可再次接單()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);

        simulation.MakeCall();
        RunUntil(() => simulation.KitchenHandshake.State == HandshakeState.Busy, simulation.Coordinator);
        Assert.Equal(HandshakeState.Busy, simulation.KitchenHandshake.State);

        simulation.EStop();
        simulation.Coordinator.ExecuteSingleCycle();
        Assert.Equal(MachineRunState.Aborted, simulation.PizzaOrder.State);
        Assert.Equal(MachineRunState.Aborted, simulation.KitchenStation.State);
        Assert.False(simulation.KitchenStatus.IsOvenReady);

        // 直接透過 Coordinator.ResetAll() 觸發 OnReset，確保不經由 simulation.Reset() 也能完整復歸。
        simulation.Coordinator.ResetAll();
        Assert.Equal(HandshakeState.Idle, simulation.KitchenHandshake.State);
        Assert.False(simulation.KitchenStatus.IsOvenReady);

        Assert.Equal(2, simulation.Coordinator.StartAll());
        simulation.MakeCall();
        RunUntil(
            () => simulation.KitchenStatus.PizzasBaked == 1 && simulation.KitchenHandshake.State == HandshakeState.Idle,
            simulation.Coordinator);

        Assert.Equal(1, simulation.KitchenStatus.PizzasBaked);
        Assert.Equal(HandshakeState.Idle, simulation.KitchenHandshake.State);
    }

    [Fact]
    public void Dwell節奏_未達StepDwellMs不轉移_推進TimeProvider後才前進()
    {
        var time = new FakeTimeProvider();
        using var simulation = new PizzaShopSimulation(time);
        Assert.Equal(ShopControlInterlock.DefaultStepDwellMs, simulation.ShopStatus.StepDwellMs);

        simulation.Start();

        // Initialize 停留中：dwell 未達前任何 Tick 都不轉移。
        RunCycles(simulation.Coordinator, 3);
        Assert.Equal("Initialize", simulation.PizzaOrder.CurrentNodeId);

        time.Advance(TimeSpan.FromMilliseconds(simulation.ShopStatus.StepDwellMs));
        simulation.Coordinator.ExecuteSingleCycle();
        Assert.Equal("WaitForCall", simulation.PizzaOrder.CurrentNodeId);

        // 未點餐：WaitForCall 持續 Stay，Kitchen 也待命。
        RunCycles(simulation.Coordinator, 5);
        Assert.Equal("WaitForCall", simulation.PizzaOrder.CurrentNodeId);
        Assert.Equal(0, simulation.OrderStatus.OrdersSaved);
    }

    [Fact]
    public void Shutdown請求_WaitForCall走Shutdown出口全站收尾()
    {
        var time = new FakeTimeProvider();
        using var simulation = CreateSimulation(time);

        simulation.Start();
        RunUntil(() => simulation.PizzaOrder.CurrentNodeId == "WaitForCall", simulation.Coordinator);

        simulation.RequestShutdown();
        RunUntil(() => simulation.PizzaOrder.State == MachineRunState.Completed, simulation.Coordinator);

        Assert.Equal("Shutdown", simulation.PizzaOrder.FinalOutcome);
        Assert.Equal("Shutdown", simulation.PizzaOrder.CaptureSnapshot().FinalOutcome);

        RunUntil(() => simulation.KitchenStation.State == MachineRunState.Completed, simulation.Coordinator);
        Assert.Equal("Done", simulation.KitchenStation.FinalOutcome);
        Assert.False(simulation.KitchenStatus.IsOvenReady);
    }

    [Fact]
    public void UI指令透過CommandQueue於OnBeforeScan生效_Scan前不改動ControlPlane狀態()
    {
        var time = new FakeTimeProvider();
        using var simulation = new PizzaShopSimulation(time);

        simulation.SetAddressValid(false);
        simulation.SetStepDwellMs(120);

        Assert.True(simulation.ShopStatus.AddressValid);
        Assert.Equal(ShopControlInterlock.DefaultStepDwellMs, simulation.ShopStatus.StepDwellMs);

        simulation.Coordinator.ExecuteSingleCycle();

        Assert.False(simulation.ShopStatus.AddressValid);
        Assert.Equal(120, simulation.ShopStatus.StepDwellMs);
    }

    private static bool HasTransition(StateMachineInstance machine, string nodeId) =>
        machine.CaptureSnapshot().History.Any(record =>
            record.ToNodeId == nodeId || record.FromNodeId == nodeId);
}
