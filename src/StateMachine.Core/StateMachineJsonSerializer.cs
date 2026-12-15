using System.Text.Json;
using System.Text.Json.Serialization;

namespace StateMachine.Core;

public sealed record JsonSerializerResult(
    bool Success,
    StateMachineDefinition? Definition,
    IReadOnlyList<GraphDiagnostic> Diagnostics);

public static class StateMachineJsonSerializer
{
    public const long MaxFileSizeBytes = 10 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(StateMachineDefinition definition) =>
        JsonSerializer.Serialize(definition, Options);

    public static JsonSerializerResult Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return InvalidJson("JSON 內容為空。");

        if (json.Length > MaxFileSizeBytes)
            return InvalidJson($"JSON 內容大小超過上限 {MaxFileSizeBytes} 字元。");

        try
        {
            var definition = JsonSerializer.Deserialize<StateMachineDefinition>(json, Options);
            if (definition is null)
                return InvalidJson("JSON 解析結果為 null。");

            if (string.IsNullOrWhiteSpace(definition.Name))
                return InvalidJson("JSON 缺少有效 'name' 欄位。");

            if (definition.Nodes is null || definition.Nodes.Any(n => n is null || n.Id is null))
                return InvalidJson("JSON 'nodes' 欄位不可為 null 或包含 null 節點。");

            if (definition.Transitions is null || definition.Transitions.Any(t => t is null || t.Source is null || t.Target is null))
                return InvalidJson("JSON 'transitions' 欄位不可為 null 或包含無效元素。");

            return new JsonSerializerResult(true, definition, []);
        }
        catch (JsonException ex)
        {
            return InvalidJson($"JSON 解析失敗：{ex.Message}");
        }
    }

    private static JsonSerializerResult InvalidJson(string message) =>
        new(false, null, [new GraphDiagnostic(GraphIssue.InvalidJson, message)]);
}