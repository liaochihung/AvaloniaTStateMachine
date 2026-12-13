using StateMachine.Core;
using Xunit;

namespace StateMachine.Supervisory.Tests;

public sealed class HostLifecycleAndLeakTests
{
    [Fact]
    public void PublicApi_DoesNotLeakProtoActorTypes()
    {
        var leaked = SupervisoryLeakScanner.ScanForProtoActorLeaks(typeof(SupervisoryHost).Assembly);
        Assert.Empty(leaked);
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent_AndSubsequentCallsThrowObjectDisposed()
    {
        using var coordinator = new ScanCoordinator();
        var host = new SupervisoryHost(coordinator);

        var initial = host.CurrentSnapshot;
        Assert.Equal(SystemState.Standby, initial.State);
        Assert.Equal(SystemMode.Auto, initial.Mode);

        await host.DisposeAsync();
        await host.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => _ = host.CurrentSnapshot);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.GetSnapshotAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.StartAsync());
        Assert.Throws<ObjectDisposedException>(() => host.Subscribe(_ => { }));
    }

    [Fact]
    public void SupervisoryOptions_RejectsNonPositiveBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupervisoryOptions { EventChannelCapacity = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupervisoryOptions { MaxAlarmHistory = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SupervisoryOptions { CommandTimeout = TimeSpan.Zero });
    }
}
