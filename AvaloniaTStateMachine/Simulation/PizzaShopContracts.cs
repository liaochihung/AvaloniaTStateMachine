using StateMachine.Core;

namespace AvaloniaTStateMachine.Simulation;

public readonly record struct BakeOrderCommand(long OrderNumber);

public readonly record struct BakeOrderResult(long OrderNumber, string Receipt);

public abstract record ShopCommand
{
    public sealed record MakeCall : ShopCommand;
    public sealed record SetMorePizza(bool Value) : ShopCommand;
    public sealed record SetAddressValid(bool Value) : ShopCommand;
    public sealed record SetConfirmOrder(bool Value) : ShopCommand;
    public sealed record SetSimulateTimeout(bool Value) : ShopCommand;
    public sealed record SetStepDwellMs(int DwellMs) : ShopCommand;
    public sealed record RequestShutdown : ShopCommand;
    public sealed record InjectKitchenFault : ShopCommand;
}

public interface IShopControlStatus
{
    int StepDwellMs { get; }
    bool MorePizza { get; }
    bool AddressValid { get; }
    bool ConfirmOrder { get; }
    bool SimulateTimeout { get; }
    bool IsShutdownRequested { get; }
    bool KitchenFaultRequested { get; }
    long IncomingCallSequence { get; }
    bool DwellElapsed(StepContext context);
}

public sealed class ShopControlInterlock : IShopControlStatus
{
    public const int DefaultStepDwellMs = 350;

    public int StepDwellMs { get; set; } = DefaultStepDwellMs;
    public bool MorePizza { get; set; }
    public bool AddressValid { get; set; } = true;
    public bool ConfirmOrder { get; set; } = true;
    public bool SimulateTimeout { get; set; }
    public bool IsShutdownRequested { get; set; }
    public bool KitchenFaultRequested { get; set; }
    public long IncomingCallSequence { get; set; }

    public bool DwellElapsed(StepContext context) =>
        context.IsStepOnce || context.StepElapsed >= TimeSpan.FromMilliseconds(StepDwellMs);
}

public interface IOrderStationStatus
{
    long OrdersSaved { get; }
}

public sealed class OrderStationInterlock : IOrderStationStatus
{
    public long OrdersSaved { get; set; }
}

public interface IKitchenStatus
{
    bool IsOvenReady { get; }
    long PizzasBaked { get; }
    string? LastBakedReceipt { get; }
}

public sealed class KitchenInterlock : IKitchenStatus
{
    public bool IsOvenReady { get; set; }
    public long PizzasBaked { get; set; }
    public string? LastBakedReceipt { get; set; }
}

public sealed record PizzaShopTelemetrySnapshot(
    long OrdersSaved,
    long PizzasBaked,
    bool IsOvenReady,
    HandshakeState KitchenHandshakeState,
    string? LastBakedReceipt);
