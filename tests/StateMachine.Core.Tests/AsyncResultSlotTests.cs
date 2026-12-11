using Xunit;

namespace StateMachine.Core.Tests;

public class AsyncResultSlotTests
{
    [Fact]
    public void ArmPublishConsume_HappyPath()
    {
        var slot = new AsyncResultSlot<int>();

        slot.Arm(2);
        Assert.Equal(2, slot.ArmedSequenceId);
        Assert.False(slot.HasValue);

        Assert.True(slot.Publish(2, 42));
        Assert.True(slot.HasValue);

        Assert.True(slot.TryConsume(2, out var value));
        Assert.Equal(42, value);
    }

    [Fact]
    public void TryConsume_CannotReadSameResultTwice()
    {
        var slot = new AsyncResultSlot<string>();
        slot.Arm(1);
        slot.Publish(1, "die-A");

        Assert.True(slot.TryConsume(1, out _));
        Assert.False(slot.TryConsume(1, out _));
    }

    [Fact]
    public void StalePublish_AfterRearm_IsDiscarded()
    {
        var slot = new AsyncResultSlot<int>();
        slot.Arm(1);

        slot.Arm(2);
        Assert.False(slot.HasValue);

        // 上一顆 Die（seq=1）的結果遲到，必被丟棄不污染 seq=2
        Assert.False(slot.Publish(1, 100));
        Assert.False(slot.HasValue);

        Assert.True(slot.Publish(2, 200));
        Assert.True(slot.TryConsume(2, out var value));
        Assert.Equal(200, value);
    }

    [Fact]
    public void Publish_WhileConsumed_IsRejected()
    {
        var slot = new AsyncResultSlot<int>();
        slot.Arm(1);
        slot.Publish(1, 1);
        slot.TryConsume(1, out _);

        Assert.False(slot.Publish(1, 2));
        Assert.False(slot.TryConsume(1, out _));
    }

    [Fact]
    public void TryConsume_WrongExpectedSequence_Fails()
    {
        var slot = new AsyncResultSlot<int>();
        slot.Arm(5);
        slot.Publish(5, 7);

        Assert.False(slot.TryConsume(4, out _));
        Assert.False(slot.TryConsume(6, out _));
        Assert.True(slot.TryConsume(5, out _));
    }

    [Fact]
    public void Arm_ClearsPreviousResult()
    {
        var slot = new AsyncResultSlot<int>();
        slot.Arm(1);
        slot.Publish(1, 9);

        slot.Arm(2);
        Assert.False(slot.HasValue);
        Assert.False(slot.TryConsume(1, out _));
    }

    [Fact]
    public void ConcurrentProducerConsumer_NoResultLostOrCorrupted()
    {
        const int count = 10_000;
        var slot = new AsyncResultSlot<long>();
        var consumed = new List<long>();
        var consumedSequence = 0;

        var producer = new Thread(() =>
        {
            for (var seq = 1; seq <= count; seq++)
            {
                // 真實飛拍協議：Arm 下一顆 Die 前，前一顆必已消費完毕（Arm 會清除舊結果）
                while (Volatile.Read(ref consumedSequence) < seq - 1)
                    Thread.SpinWait(16);
                slot.Arm(seq);
                while (!slot.Publish(seq, seq * 3))
                    Thread.SpinWait(1);
            }
        });

        var consumer = new Thread(() =>
        {
            for (var seq = 1; seq <= count; seq++)
            {
                long value;
                while (!slot.TryConsume(seq, out value))
                    Thread.SpinWait(1);
                lock (consumed)
                    consumed.Add(value);
                Volatile.Write(ref consumedSequence, seq);
            }
        });

        producer.Start();
        consumer.Start();
        Assert.True(producer.Join(TimeSpan.FromSeconds(10)));
        Assert.True(consumer.Join(TimeSpan.FromSeconds(10)));

        Assert.Equal(count, consumed.Count);
        Assert.Equal(Enumerable.Range(1, count).Select(i => (long)i * 3), consumed);
    }
}