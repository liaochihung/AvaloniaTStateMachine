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
    public string? FillColor { get; init; }
    public string? BorderColor { get; init; }
    public string? TextColor { get; init; }
    public string? BorderStyle { get; init; }
    public double? FontSize { get; init; }
    public bool? IsBold { get; init; }
    public bool? IsItalic { get; init; }
    public TextRange Span { get; init; }
    public TextRange? IdSpan { get; init; }
}

internal sealed record SmRoutePoint(double X, double Y);

internal sealed class SmTransition
{
    public required string Source { get; init; }
    public string? Port { get; init; }
    public required string Target { get; init; }
    public IReadOnlyList<SmRoutePoint>? Waypoints { get; init; }
    public string? LineStyle { get; init; }
    public string? CurveStyle { get; init; }
    public string? StrokeColor { get; init; }
    public double? StrokeThickness { get; init; }
    public string? SourceAnchor { get; init; }
    public string? TargetAnchor { get; init; }
    public TextRange Span { get; init; }
}

internal sealed class SmMachine
{
    public required string Name { get; init; }
    public string? Namespace { get; init; }
    public int Version { get; init; } = 1;
    public required IReadOnlyList<SmNode> Nodes { get; init; }
    public required IReadOnlyList<SmTransition> Transitions { get; init; }
    public TextRange Span { get; init; }
    public TextRange? NameSpan { get; init; }
    public TextRange? NamespaceSpan { get; init; }
}

internal sealed record SmParseError(string Message, TextRange Span = default);

internal sealed class SmParseResult
{
    private SmParseResult(SmMachine? machine, IReadOnlyList<SmParseError> errors)
    {
        Machine = machine;
        Errors = errors;
    }

    public SmMachine? Machine { get; }

    public IReadOnlyList<SmParseError> Errors { get; }

    public bool Success => Machine is not null && Errors.Count == 0;

    public static SmParseResult Ok(SmMachine machine) => new(machine, []);

    public static SmParseResult Fail(IReadOnlyList<SmParseError> errors) => new(null, errors);
}

internal static class SmDocumentParser
{
    public static SmParseResult Parse(string json)
    {
        var root = MinimalJson.Parse(json, out var error, out var errorSpan);
        if (error is not null || !root.TryGetObject(out var fields))
            return SmParseResult.Fail([new SmParseError(error ?? "JSON 根節點必須是物件。", error is not null ? errorSpan : root.Span)]);

        var errors = new List<SmParseError>();

        if (!TryRequiredString(fields, "name", out var name, out var nameSpan))
            errors.Add(new SmParseError("缺少必填欄位 'name'（字串）。", root.Span));

        var @namespace = TryOptionalString(fields, "namespace", out var ns, out var nsSpan) ? ns : null;
        var version = 1;
        if (fields.TryGetValue("version", out var versionValue)
            && versionValue.Kind != JsonKind.Null)
        {
            if (versionValue.TryGetNumber(out var v) && v is >= 1 and <= int.MaxValue)
                version = (int)v;
            else
                errors.Add(new SmParseError("'version' 必須為正整數。", versionValue.Span));
        }

        var nodes = ParseNodes(fields, root.Span, errors);
        var transitions = ParseTransitions(fields, root.Span, errors);

        if (errors.Count > 0)
            return SmParseResult.Fail(errors);

        return SmParseResult.Ok(new SmMachine
        {
            Name = name!,
            Namespace = @namespace,
            Version = version,
            Nodes = nodes,
            Transitions = transitions,
            Span = root.Span,
            NameSpan = nameSpan,
            NamespaceSpan = nsSpan,
        });
    }

    private static List<SmNode> ParseNodes(Dictionary<string, JsonValue> fields, TextRange rootSpan, List<SmParseError> errors)
    {
        var result = new List<SmNode>();
        if (!fields.TryGetValue("nodes", out var nodesValue) || !nodesValue.TryGetArray(out var items))
        {
            errors.Add(new SmParseError("缺少必填欄位 'nodes'（陣列）。", fields.TryGetValue("nodes", out var raw) ? raw.Span : rootSpan));
            return result;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.TryGetObject(out var node))
            {
                errors.Add(new SmParseError($"nodes[{i}] 必須為物件。", item.Span));
                continue;
            }

            var id = TryRequiredString(node, "id", out var nodeId, out var idSpan) ? nodeId : null;
            if (id is null)
                errors.Add(new SmParseError($"nodes[{i}] 缺少必填欄位 'id'（字串）。", item.Span));

            if (!node.TryGetValue("kind", out var kindValue) || !kindValue.TryGetString(out var kindText))
            {
                errors.Add(new SmParseError($"nodes[{i}] 缺少必填欄位 'kind'（字串）。", item.Span));
                continue;
            }

            if (!TryParseNodeKind(kindText, out var kind))
            {
                errors.Add(new SmParseError($"nodes[{i}] 的 kind '{kindText}' 不是合法節點類型（Start/Stop/Step/Decision/SubMachine/Link）。", kindValue.Span));
                continue;
            }

            var node0 = new SmNode
            {
                Id = id ?? string.Empty,
                Kind = kind,
                Title = TryOptionalString(node, "title", out var title, out _) ? title : null,
                X = TryOptionalNumber(node, "x", out var x) ? x : 0,
                Y = TryOptionalNumber(node, "y", out var y) ? y : 0,
                TimeoutMs = TryOptionalPositiveInt(node, "timeoutMs", out var timeoutMs) ? timeoutMs : null,
                SubMachineRef = TryOptionalString(node, "subMachineRef", out var subRef, out _) ? subRef : null,
                LinkTarget = TryOptionalString(node, "linkTarget", out var linkTarget, out _) ? linkTarget : null,
                StopOutcome = TryOptionalString(node, "stopOutcome", out var stopOutcome, out _) ? stopOutcome : null,
                FillColor = TryOptionalString(node, "fillColor", out var fillColor, out _) ? fillColor : null,
                BorderColor = TryOptionalString(node, "borderColor", out var borderColor, out _) ? borderColor : null,
                TextColor = TryOptionalString(node, "textColor", out var textColor, out _) ? textColor : null,
                BorderStyle = TryOptionalLineStyle(node, "borderStyle", out var borderStyle) ? borderStyle : null,
                FontSize = TryOptionalNumber(node, "fontSize", out var fontSize) ? fontSize : null,
                IsBold = TryOptionalBool(node, "isBold", out var isBold) ? isBold : null,
                IsItalic = TryOptionalBool(node, "isItalic", out var isItalic) ? isItalic : null,
                Span = item.Span,
                IdSpan = idSpan,
            };

            if (node.TryGetValue("timeoutMs", out var timeoutValue) && node0.TimeoutMs is null && timeoutValue.Kind == JsonKind.Number)
                errors.Add(new SmParseError($"nodes[{i}] ('{id}') 的 timeoutMs 必須為正整數。", timeoutValue.Span));

            result.Add(node0);
        }

        return result;
    }

    private static List<SmTransition> ParseTransitions(Dictionary<string, JsonValue> fields, TextRange rootSpan, List<SmParseError> errors)
    {
        var result = new List<SmTransition>();
        if (!fields.TryGetValue("transitions", out var transitionsValue) || !transitionsValue.TryGetArray(out var items))
        {
            errors.Add(new SmParseError("缺少必填欄位 'transitions'（陣列）。", fields.TryGetValue("transitions", out var raw) ? raw.Span : rootSpan));
            return result;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.TryGetObject(out var transition))
            {
                errors.Add(new SmParseError($"transitions[{i}] 必須為物件。", item.Span));
                continue;
            }

            if (!TryRequiredString(transition, "source", out var source, out _)
                || !TryRequiredString(transition, "target", out var target, out _))
            {
                errors.Add(new SmParseError($"transitions[{i}] 缺少必填欄位 'source' 或 'target'（字串）。", item.Span));
                continue;
            }

            result.Add(new SmTransition
            {
                Source = source,
                Port = TryOptionalString(transition, "port", out var port, out _) ? port : null,
                Target = target,
                Waypoints = ParseWaypoints(transition),
                LineStyle = TryOptionalLineStyle(transition, "lineStyle", out var lineStyle) ? lineStyle : null,
                CurveStyle = TryOptionalCurveStyle(transition, "curveStyle", out var curveStyle) ? curveStyle : null,
                StrokeColor = TryOptionalString(transition, "strokeColor", out var strokeColor, out _) ? strokeColor : null,
                StrokeThickness = TryOptionalNumber(transition, "strokeThickness", out var strokeThickness) ? strokeThickness : null,
                SourceAnchor = TryOptionalAnchorSide(transition, "sourceAnchor", out var sourceAnchor) ? sourceAnchor : null,
                TargetAnchor = TryOptionalAnchorSide(transition, "targetAnchor", out var targetAnchor) ? targetAnchor : null,
                Span = item.Span,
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

    private static bool TryRequiredString(Dictionary<string, JsonValue> fields, string key, out string value, out TextRange? span)
    {
        if (fields.TryGetValue(key, out var v) && v.TryGetString(out value!))
        {
            span = v.Span;
            return true;
        }
        value = string.Empty;
        span = null;
        return false;
    }

    private static bool TryOptionalString(Dictionary<string, JsonValue> fields, string key, out string value, out TextRange? span)
    {
        if (!fields.TryGetValue(key, out var v) || v.Kind == JsonKind.Null)
        {
            value = string.Empty;
            span = null;
            return false;
        }

        if (v.TryGetString(out value!))
        {
            span = v.Span;
            return true;
        }

        value = string.Empty;
        span = null;
        return false;
    }

    private static bool TryOptionalNumber(Dictionary<string, JsonValue> fields, string key, out double value)
    {
        if (fields.TryGetValue(key, out var v)
            && v.TryGetNumber(out value)
            && !double.IsNaN(value)
            && !double.IsInfinity(value))
        {
            return true;
        }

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

    private static bool TryOptionalBool(Dictionary<string, JsonValue> fields, string key, out bool value)
    {
        if (fields.TryGetValue(key, out var v))
        {
            if (v.Kind == JsonKind.True) { value = true; return true; }
            if (v.Kind == JsonKind.False) { value = false; return true; }
        }
        value = false;
        return false;
    }

    private static IReadOnlyList<SmRoutePoint>? ParseWaypoints(Dictionary<string, JsonValue> transition)
    {
        if (!transition.TryGetValue("waypoints", out var wpVal) || !wpVal.TryGetArray(out var items) || items.Count == 0)
            return null;

        var pts = new List<SmRoutePoint>(items.Count);
        foreach (var item in items)
        {
            if (item.TryGetObject(out var obj)
                && TryOptionalNumber(obj, "x", out var x)
                && TryOptionalNumber(obj, "y", out var y))
            {
                pts.Add(new SmRoutePoint(x, y));
            }
        }
        return pts.Count > 0 ? pts : null;
    }

    private static bool TryOptionalLineStyle(Dictionary<string, JsonValue> fields, string key, out string value)
    {
        if (TryOptionalString(fields, key, out var raw, out _))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "solid": value = "Solid"; return true;
                case "dashed": value = "Dashed"; return true;
                case "dotted": value = "Dotted"; return true;
            }
        }
        value = string.Empty;
        return false;
    }

    private static bool TryOptionalCurveStyle(Dictionary<string, JsonValue> fields, string key, out string value)
    {
        if (TryOptionalString(fields, key, out var raw, out _))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "orthogonal": value = "Orthogonal"; return true;
                case "bezier": value = "Bezier"; return true;
                case "straight": value = "Straight"; return true;
            }
        }
        value = string.Empty;
        return false;
    }

    private static bool TryOptionalAnchorSide(Dictionary<string, JsonValue> fields, string key, out string value)
    {
        if (TryOptionalString(fields, key, out var raw, out _))
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "topleft": value = "TopLeft"; return true;
                case "top": value = "Top"; return true;
                case "topright": value = "TopRight"; return true;
                case "right": value = "Right"; return true;
                case "bottomright": value = "BottomRight"; return true;
                case "bottom": value = "Bottom"; return true;
                case "bottomleft": value = "BottomLeft"; return true;
                case "left": value = "Left"; return true;
            }
        }
        value = string.Empty;
        return false;
    }
}