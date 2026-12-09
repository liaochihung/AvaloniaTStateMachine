using System;
using System.Collections.Generic;

namespace StateMachine.Generators;

internal enum SmNodeKind
{
    Start,
    Stop,
    Step,
    Decision,
    SubMachine,
    Link,
}

internal sealed class SmNode
{
    public required string Id { get; init; }
    public required SmNodeKind Kind { get; init; }
    public string? Title { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public int? TimeoutMs { get; init; }
    public string? SubMachineRef { get; init; }
    public string? LinkTarget { get; init; }
    public string? StopOutcome { get; init; }
}

internal sealed class SmTransition
{
    public required string Source { get; init; }
    public string? Port { get; init; }
    public required string Target { get; init; }
}

internal sealed class SmMachine
{
    public required string Name { get; init; }
    public string? Namespace { get; init; }
    public int Version { get; init; } = 1;
    public required IReadOnlyList<SmNode> Nodes { get; init; }
    public required IReadOnlyList<SmTransition> Transitions { get; init; }
}

internal sealed class SmParseResult
{
    private SmParseResult(SmMachine? machine, IReadOnlyList<string> errors)
    {
        Machine = machine;
        Errors = errors;
    }

    public SmMachine? Machine { get; }

    public IReadOnlyList<string> Errors { get; }

    public bool Success => Machine is not null && Errors.Count == 0;

    public static SmParseResult Ok(SmMachine machine) => new(machine, []);

    public static SmParseResult Fail(IReadOnlyList<string> errors) => new(null, errors);
}

internal static class SmDocumentParser
{
    public static SmParseResult Parse(string json)
    {
        var root = MinimalJson.Parse(json, out var error);
        if (error is not null || !root.TryGetObject(out var fields))
            return SmParseResult.Fail([error ?? "JSON 根節點必須是物件。"]);

        var errors = new List<string>();

        if (!TryRequiredString(fields, "name", out var name))
            errors.Add("缺少必填欄位 'name'（字串）。");

        var @namespace = TryOptionalString(fields, "namespace", out var ns) ? ns : null;
        var version = 1;
        if (fields.TryGetValue("version", out var versionValue)
            && versionValue.Kind != JsonKind.Null)
        {
            if (versionValue.TryGetNumber(out var v) && v is >= 1 and <= int.MaxValue)
                version = (int)v;
            else
                errors.Add("'version' 必須為正整數。");
        }

        var nodes = ParseNodes(fields, errors);
        var transitions = ParseTransitions(fields, errors);

        if (errors.Count > 0)
            return SmParseResult.Fail(errors);

        return SmParseResult.Ok(new SmMachine
        {
            Name = name!,
            Namespace = @namespace,
            Version = version,
            Nodes = nodes,
            Transitions = transitions,
        });
    }

    private static List<SmNode> ParseNodes(Dictionary<string, JsonValue> fields, List<string> errors)
    {
        var result = new List<SmNode>();
        if (!fields.TryGetValue("nodes", out var nodesValue) || !nodesValue.TryGetArray(out var items))
        {
            errors.Add("缺少必填欄位 'nodes'（陣列）。");
            return result;
        }

        for (var i = 0; i < items.Count; i++)
        {
            if (!items[i].TryGetObject(out var node))
            {
                errors.Add($"nodes[{i}] 必須為物件。");
                continue;
            }

            var id = TryRequiredString(node, "id", out var nodeId) ? nodeId : null;
            if (id is null)
                errors.Add($"nodes[{i}] 缺少必填欄位 'id'（字串）。");

            if (!node.TryGetValue("kind", out var kindValue) || !kindValue.TryGetString(out var kindText))
            {
                errors.Add($"nodes[{i}] 缺少必填欄位 'kind'（字串）。");
                continue;
            }

            if (!TryParseNodeKind(kindText, out var kind))
            {
                errors.Add($"nodes[{i}] 的 kind '{kindText}' 不是合法節點類型（Start/Stop/Step/Decision/SubMachine/Link）。");
                continue;
            }

            var node0 = new SmNode
            {
                Id = id ?? string.Empty,
                Kind = kind,
                Title = TryOptionalString(node, "title", out var title) ? title : null,
                X = TryOptionalNumber(node, "x", out var x) ? x : 0,
                Y = TryOptionalNumber(node, "y", out var y) ? y : 0,
                TimeoutMs = TryOptionalPositiveInt(node, "timeoutMs", out var timeoutMs) ? timeoutMs : null,
                SubMachineRef = TryOptionalString(node, "subMachineRef", out var subRef) ? subRef : null,
                LinkTarget = TryOptionalString(node, "linkTarget", out var linkTarget) ? linkTarget : null,
                StopOutcome = TryOptionalString(node, "stopOutcome", out var stopOutcome) ? stopOutcome : null,
            };

            if (node.ContainsKey("timeoutMs") && node0.TimeoutMs is null && TryOptionalNumber(node, "timeoutMs", out _))
                errors.Add($"nodes[{i}] ('{id}') 的 timeoutMs 必須為正整數。");

            result.Add(node0);
        }

        return result;
    }

    private static List<SmTransition> ParseTransitions(Dictionary<string, JsonValue> fields, List<string> errors)
    {
        var result = new List<SmTransition>();
        if (!fields.TryGetValue("transitions", out var transitionsValue) || !transitionsValue.TryGetArray(out var items))
        {
            errors.Add("缺少必填欄位 'transitions'（陣列）。");
            return result;
        }

        for (var i = 0; i < items.Count; i++)
        {
            if (!items[i].TryGetObject(out var transition))
            {
                errors.Add($"transitions[{i}] 必須為物件。");
                continue;
            }

            if (!TryRequiredString(transition, "source", out var source)
                || !TryRequiredString(transition, "target", out var target))
            {
                errors.Add($"transitions[{i}] 缺少必填欄位 'source' 或 'target'（字串）。");
                continue;
            }

            result.Add(new SmTransition
            {
                Source = source,
                Port = TryOptionalString(transition, "port", out var port) ? port : null,
                Target = target,
            });
        }

        return result;
    }

    private static bool TryParseNodeKind(string text, out SmNodeKind kind)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "start": kind = SmNodeKind.Start; return true;
            case "stop": kind = SmNodeKind.Stop; return true;
            case "step": kind = SmNodeKind.Step; return true;
            case "decision": kind = SmNodeKind.Decision; return true;
            case "submachine": kind = SmNodeKind.SubMachine; return true;
            case "link": kind = SmNodeKind.Link; return true;
            default: kind = default; return false;
        }
    }

    private static bool TryRequiredString(Dictionary<string, JsonValue> fields, string key, out string value)
    {
        if (fields.TryGetValue(key, out var v) && v.TryGetString(out value!))
            return true;
        value = string.Empty;
        return false;
    }

    private static bool TryOptionalString(Dictionary<string, JsonValue> fields, string key, out string value)
    {
        if (!fields.TryGetValue(key, out var v) || v.Kind == JsonKind.Null)
        {
            value = string.Empty;
            return false;
        }

        if (v.TryGetString(out value!))
            return true;

        value = string.Empty;
        return false;
    }

    private static bool TryOptionalNumber(Dictionary<string, JsonValue> fields, string key, out double value)
    {
        if (fields.TryGetValue(key, out var v) && v.TryGetNumber(out value))
            return true;
        value = 0;
        return false;
    }

    private static bool TryOptionalPositiveInt(Dictionary<string, JsonValue> fields, string key, out int value)
    {
        if (TryOptionalNumber(fields, key, out var d) && d is > 0 and <= int.MaxValue && d == Math.Floor(d))
        {
            value = (int)d;
            return true;
        }

        value = 0;
        return false;
    }
}