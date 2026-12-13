using System.Text.Json;
using StateMachine.Core;
using StateMachine.Supervisory;

namespace AvaloniaTStateMachine.Simulation;

/// <summary>
/// 一鍵診斷 JSON 匯出的純函式：將整機 Supervisory 快照（狀態／模式／丟棄事件數）、
/// Pizza Shop 遙測、各站運行快照（含遞迴 ActiveSubMachine 與 TransitionRingBuffer 轉換歷程）
/// 以及 Active／歷史警報紀錄序列化為 indented camelCase JSON；列舉一律轉字串，
/// 方便人工判讀與日誌管線匯入。不触碰任何可變狀態，可於執行緒集區安全呼叫。
/// </summary>
public static class HmiDiagnosticExporter
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string BuildJson(
        SupervisorySnapshot supervisory,
        PizzaShopTelemetrySnapshot telemetry,
        DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(supervisory);
        ArgumentNullException.ThrowIfNull(telemetry);

        var payload = new
        {
            exportedAtUtc,
            systemState = supervisory.State.ToString(),
            systemMode = supervisory.Mode.ToString(),
            droppedEventCount = supervisory.DroppedEventCount,
            telemetry = new
            {
                ordersSaved = telemetry.OrdersSaved,
                pizzasBaked = telemetry.PizzasBaked,
                isOvenReady = telemetry.IsOvenReady,
                kitchenHandshakeState = telemetry.KitchenHandshakeState.ToString(),
                lastBakedReceipt = telemetry.LastBakedReceipt,
            },
            stations = MapStations(supervisory.ControlSnapshot?.Stations),
            activeAlarms = MapAlarms(supervisory.ActiveAlarms),
            alarmHistory = MapAlarms(supervisory.AlarmHistory),
        };

        return JsonSerializer.Serialize(payload, SerializerOptions);
    }

    private static object[] MapStations(IReadOnlyList<MachineRuntimeSnapshot>? stations)
    {
        if (stations is null)
            return [];

        var mapped = new object[stations.Count];
        for (var i = 0; i < stations.Count; i++)
            mapped[i] = MapStation(stations[i]);

        return mapped;
    }

    private static object MapStation(MachineRuntimeSnapshot station) => new
    {
        machineName = station.MachineName,
        state = station.State.ToString(),
        currentNodeId = station.CurrentNodeId,
        stepElapsedMs = station.StepElapsed?.TotalMilliseconds,
        finalOutcome = station.FinalOutcome,
        faultCode = station.FaultCode,
        faultMessage = station.FaultMessage,
        abortReason = station.AbortReason,
        history = station.History.Select(MapTransition).ToArray(),
        activeSubMachine = station.ActiveSubMachine is { } sub ? MapStation(sub) : null,
    };

    private static object MapTransition(TransitionRecord transition) => new
    {
        fromNodeId = transition.FromNodeId,
        port = transition.Port,
        toNodeId = transition.ToNodeId,
        timestamp = transition.Timestamp,
    };

    private static object[] MapAlarms(IReadOnlyList<AlarmRecord> alarms) =>
        alarms.Select(MapAlarm).ToArray();

    private static object MapAlarm(AlarmRecord alarm) => new
    {
        alarmId = alarm.AlarmId,
        source = alarm.Source,
        code = alarm.Code,
        message = alarm.Message,
        severity = alarm.Severity.ToString(),
        state = alarm.State.ToString(),
        firstOccurredAt = alarm.FirstOccurredAt,
        lastOccurredAt = alarm.LastOccurredAt,
        occurrenceCount = alarm.OccurrenceCount,
        acknowledgedAt = alarm.AcknowledgedAt,
        clearedAt = alarm.ClearedAt,
    };
}