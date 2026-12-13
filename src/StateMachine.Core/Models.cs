namespace StateMachine.Core;

public enum NodeKind
{
    Start,
    Stop,
    Step,
    Decision,
    SubMachine,
    Link,
}

public enum LineStyle
{
    Solid,
    Dashed,
    Dotted,
}

public enum ConnectionCurveStyle
{
    Orthogonal,
    Bezier,
    Straight,
}

public enum AnchorSide
{
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
}

public sealed record NodeDefinition
{
    public required string Id { get; init; }
    public required NodeKind Kind { get; init; }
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
    public LineStyle? BorderStyle { get; init; }
    public double? FontSize { get; init; }
    public bool? IsBold { get; init; }
    public bool? IsItalic { get; init; }
}

/// <summary>A manual routing waypoint on a connection path (pure data; no UI types).</summary>
public sealed record RoutePoint(double X, double Y);

public sealed record TransitionDefinition
{
    public required string Source { get; init; }
    public string? Port { get; init; }
    public required string Target { get; init; }

    /// <summary>Optional manual routing points; null falls back to automatic obstacle-aware routing.</summary>
    public IReadOnlyList<RoutePoint>? Waypoints { get; init; }
    public LineStyle? LineStyle { get; init; }
    public ConnectionCurveStyle? CurveStyle { get; init; }
    public string? StrokeColor { get; init; }
    public double? StrokeThickness { get; init; }
    public AnchorSide? SourceAnchor { get; init; }
    public AnchorSide? TargetAnchor { get; init; }
}

public sealed record StateMachineDefinition
{
    public required string Name { get; init; }
    public string? Namespace { get; init; }
    public int Version { get; init; } = 1;
    public required IReadOnlyList<NodeDefinition> Nodes { get; init; }
    public required IReadOnlyList<TransitionDefinition> Transitions { get; init; }

    public NodeDefinition? NodeById(string id) =>
        Nodes.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.Ordinal));

    public IReadOnlyList<TransitionDefinition> Outgoing(string nodeId) =>
        Transitions.Where(t => string.Equals(t.Source, nodeId, StringComparison.Ordinal)).ToList();

    public bool HasIncoming(string nodeId) =>
        Transitions.Any(t => string.Equals(t.Target, nodeId, StringComparison.Ordinal));
}