using Microsoft.Extensions.Time.Testing;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Supervisory.Tests;

public sealed class AlarmManagementTests
{
    private static StateMachineInstance CreateStation(string name) =>
        new StateMachineBuilder(name)
            .Start("start")
            .Step("work", onTick: _ => StepOutcome.Next)
            .Stop("stop")
            .Transition("start", "work")
            .Transition("work", "stop")
            .BuildInstance();

    [Fact]
    public async Task RaiseAlarmAsync_DeduplicatesBySourceAndCode_AndTracksOccurrenceAndTimestamps()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new ScanCoordinator();
        await using var host = new SupervisoryHost(coordinator, new SupervisoryOptions { TimeProvider = fakeTime });

        var first = await host.RaiseAlarmAsync("Loader", "JAM", "Jam 1", AlarmSeverity.Error);
        fakeTime.Advance(TimeSpan.FromSeconds(5));
        var second = await host.RaiseAlarmAsync("Loader", "JAM", "Jam 2", AlarmSeverity.Error);
        fakeTime.Advance(TimeSpan.FromSeconds(5));
        var third = await host.RaiseAlarmAsync("Loader", "JAM", "Jam 3", AlarmSeverity.Error);

        Assert.Equal(first.AlarmId, second.AlarmId);
        Assert.Equal(first.AlarmId, third.AlarmId);
        Assert.Equal(3, third.OccurrenceCount);
        Assert.Equal("Jam 3", third.Message);
        Assert.Equal(first.FirstOccurredAt, third.FirstOccurredAt);
        Assert.Equal(first.FirstOccurredAt + TimeSpan.FromSeconds(10), third.LastOccurredAt);
        Assert.Single(host.CurrentSnapshot.ActiveAlarms);
    }

    [Fact]
    public async Task AcknowledgeAndClear_SupportsBothOrderings_AndIsIdempotent()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
        using var coordinator = new ScanCoordinator();
        await using var host = new SupervisoryHost(coordinator, new SupervisoryOptions { TimeProvider = fakeTime });

        var a1 = await host.RaiseAlarmAsync("AxisX", "OVER", "Overtravel", AlarmSeverity.Warning);
        Assert.True((await host.AcknowledgeAlarmAsync(a1.AlarmId)).IsAccepted);
        Assert.True((await host.AcknowledgeAlarmAsync(a1.AlarmId)).IsAccepted);
        Assert.Equal(AlarmState.ActiveAcknowledged, host.CurrentSnapshot.ActiveAlarms.Single().State);

        Assert.True((await host.ClearAlarmAsync(a1.AlarmId)).IsAccepted);
        Assert.True((await host.ClearAlarmAsync(a1.AlarmId)).IsAccepted);
        Assert.Empty(host.CurrentSnapshot.ActiveAlarms);
        Assert.Single(host.CurrentSnapshot.AlarmHistory);
        Assert.Equal(AlarmState.Cleared, host.CurrentSnapshot.AlarmHistory[0].State);

        var a2 = await host.RaiseAlarmAsync("AxisY", "TEMP", "High temp", AlarmSeverity.Warning);
        Assert.True((await host.ClearAlarmAsync(a2.AlarmId)).IsAccepted);
        Assert.Equal(AlarmState.ClearedUnacknowledged, host.CurrentSnapshot.ActiveAlarms.Single().State);

        Assert.True((await host.AcknowledgeAlarmAsync(a2.AlarmId)).IsAccepted);
        Assert.Empty(host.CurrentSnapshot.ActiveAlarms);
        Assert.Equal(2, host.CurrentSnapshot.AlarmHistory.Count);

        var unknown = await host.AcknowledgeAlarmAsync(Guid.NewGuid());
        Assert.False(unknown.IsAccepted);
        Assert.Equal("ALARM_NOT_FOUND", unknown.RejectionCode);
    }

    [Fact]
    public async Task BlockingAlarms_PreventStartAsync_WhileInfoAndWarningAllowStart()
    {
        using var coordinator = new ScanCoordinator();
        coordinator.AddStation(CreateStation("StationA"));
        await using var host = new SupervisoryHost(coordinator);

        var info = await host.RaiseAlarmAsync("Vision", "INFO_1", "Calibrating", AlarmSeverity.Info);
        var warn = await host.RaiseAlarmAsync("Vision", "WARN_1", "Low light", AlarmSeverity.Warning);
        var error = await host.RaiseAlarmAsync("Motor", "DRV_ERR", "Drive fault", AlarmSeverity.Error);

        var blocked = await host.StartAsync();
        Assert.False(blocked.IsAccepted);
        Assert.Equal("ACTIVE_BLOCKING_ALARMS", blocked.RejectionCode);

        Assert.True((await host.AcknowledgeAlarmAsync(error.AlarmId)).IsAccepted);
        Assert.Equal("ACTIVE_BLOCKING_ALARMS", (await host.StartAsync()).RejectionCode);

        Assert.True((await host.ClearAlarmAsync(error.AlarmId)).IsAccepted);

        var allowed = await host.StartAsync();
        Assert.True(allowed.IsAccepted);
        Assert.Equal(SystemState.Running, host.CurrentSnapshot.State);

        Assert.True((await host.AcknowledgeAllAlarmsAsync()).IsAccepted);
        Assert.True((await host.ClearAlarmAsync(info.AlarmId)).IsAccepted);
        Assert.True((await host.ClearAlarmAsync(warn.AlarmId)).IsAccepted);
        Assert.Empty(host.CurrentSnapshot.ActiveAlarms);
    }

    [Fact]
    public async Task AlarmHistory_EnforcesMaxAlarmHistoryBound()
    {
        using var coordinator = new ScanCoordinator();
        await using var host = new SupervisoryHost(
            coordinator,
            new SupervisoryOptions { MaxAlarmHistory = 3 });

        for (var i = 0; i < 6; i++)
        {
            var alarm = await host.RaiseAlarmAsync("Src", $"C{i}", $"Msg {i}", AlarmSeverity.Info);
            Assert.True((await host.AcknowledgeAlarmAsync(alarm.AlarmId)).IsAccepted);
            Assert.True((await host.ClearAlarmAsync(alarm.AlarmId)).IsAccepted);
        }

        var snapshot = await host.GetSnapshotAsync();
        Assert.Empty(snapshot.ActiveAlarms);
        Assert.Equal(3, snapshot.AlarmHistory.Count);
        Assert.Equal(["C3", "C4", "C5"], snapshot.AlarmHistory.Select(a => a.Code).ToArray());
    }
}
