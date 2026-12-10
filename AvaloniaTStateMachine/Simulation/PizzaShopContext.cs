using System.Collections.Concurrent;
using StateMachine.Core;

namespace AvaloniaTStateMachine.Simulation;

/// <summary>
/// 三張站別狀態機共享的無鎖互鎖.context：
///  incoming-call / shutdown 旗標、 kitchens 待烘烤佇列、計數器與飛拍回單槽，
///  全部以 Interlocked / ConcurrentQueue 操作，Scan Thread 與 UI Thread 皆可直接呼叫。
/// </summary>
public sealed class PizzaShopContext
{
    public const int DefaultStepDwellMs = 350;

    private readonly ConcurrentQueue<long> _bakeQueue = new();
    private int _dwellMs = DefaultStepDwellMs;
    private int _incomingCall;
    private int _shutdown;
    private long _callSequence;
    private long _ordersSaved;
    private long _pizzasBaked;

    public int StepDwellMs
    {
        get => Volatile.Read(ref _dwellMs);
        set => Volatile.Write(ref _dwellMs, Math.Max(0, value));
    }

    public bool MorePizza { get; set; }
    public bool AddressValid { get; set; } = true;
    public bool ConfirmOrder { get; set; } = true;
    public bool SimulateTimeout { get; set; }

    public bool ShutdownRequested => Volatile.Read(ref _shutdown) != 0;

    public long OrdersSaved => Volatile.Read(ref _ordersSaved);
    public long PizzasBaked => Volatile.Read(ref _pizzasBaked);
    public int KitchenQueueCount => _bakeQueue.Count;

    public AsyncResultSlot<string> KitchenReceipt { get; } = new();

    public long RequestCall()
    {
        var sequence = Interlocked.Increment(ref _callSequence);
        KitchenReceipt.Arm(sequence);
        Volatile.Write(ref _incomingCall, 1);
        return sequence;
    }

    public bool TryConsumeCall() => Interlocked.CompareExchange(ref _incomingCall, 0, 1) == 1;

    public void RequestShutdown() => Volatile.Write(ref _shutdown, 1);

    public void ResetShutdown() => Volatile.Write(ref _shutdown, 0);

    public void SaveOrder()
    {
        var orderNumber = Interlocked.Increment(ref _ordersSaved);
        _bakeQueue.Enqueue(orderNumber);
    }

    public bool TryDequeueBakeOrder() => _bakeQueue.TryDequeue(out _);

    public void MarkBaked()
    {
        var count = Interlocked.Increment(ref _pizzasBaked);
        KitchenReceipt.Publish(KitchenReceipt.ArmedSequenceId, $"Pizza #{count} baked");
    }

    public bool TryRecordKitchenReceipt(out string receipt) =>
        KitchenReceipt.TryConsume(Volatile.Read(ref _callSequence), out receipt);

    public bool DwellElapsed(StepContext context) =>
        context.StepElapsed >= TimeSpan.FromMilliseconds(StepDwellMs);
}