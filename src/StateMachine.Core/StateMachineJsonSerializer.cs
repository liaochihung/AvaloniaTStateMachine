using System.Text.Json;
using System.Text.Json.Serialization;

namespace StateMachine.Core;

public sealed record JsonSerializerResult(
    bool Success,
    StateMachineDefinition? Definition,
    IReadOnlyList<GraphDiagnostic> Diagnostics);

public static class StateMachineJsonSerializer
{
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
            return new JsonSerializerResult(false, null, [new GraphDiagnostic(GraphIssue.InvalidJson, "JSON 內容為空。")]);

        try
        {
            var definition = JsonSerializer.Deserialize<StateMachineDefinition>(json, Options);
            if (definition is null)
                return new JsonSerializerResult(false, null, [new GraphDiagnostic(GraphIssue.InvalidJson, "JSON 解析結果為 null。")]);

            return new JsonSerializerResult(true, definition, []);
        }
        catch (JsonException ex)
        {
            return new JsonSerializerResult(
                false, null,
                [new GraphDiagnostic(GraphIssue.InvalidJson, $"JSON 解析失敗：{ex.Message}")]);
        }
    }
}