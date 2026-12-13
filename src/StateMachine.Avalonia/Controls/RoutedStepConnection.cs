using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Nodify.Avalonia.Connections;
using StateMachine.Avalonia.ViewModels;

namespace StateMachine.Avalonia.Controls;

/// <summary>
/// Obstacle-aware orthogonal connection with rounded corners and clean pill labels.
/// Keeps Nodify types internal so the public API of StateMachine.Avalonia stays leak-free.
/// </summary>
internal sealed class RoutedStepConnection : StepConnection
{
    private const double DefaultCornerRadius = 8.0;
    private const double ObstaclePadding = 14.0;
    private const double GutterOffset = 28.0;

    private IReadOnlyList<Point> _cachedWaypoints = [];
    private Point _cachedSource;
    private Point _cachedTarget;

    protected override Geometry? CreateDefiningGeometry()
    {
        var source = Source;
        var target = Target;

        var waypoints = ComputeWaypoints(source, target);
        _cachedSource = source;
        _cachedTarget = target;
        _cachedWaypoints = waypoints;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            if (waypoints.Count >= 2)
            {
                ctx.BeginFigure(waypoints[0], false);
                for (var i = 1; i < waypoints.Count - 1; i++)
                {
                    var prev = waypoints[i - 1];
                    var curr = waypoints[i];
                    var next = waypoints[i + 1];

                    var vIn = curr - prev;
                    var vOut = next - curr;
                    var lenIn = Math.Sqrt(vIn.X * vIn.X + vIn.Y * vIn.Y);
                    var lenOut = Math.Sqrt(vOut.X * vOut.X + vOut.Y * vOut.Y);

                    var r = Math.Min(DefaultCornerRadius, Math.Min(lenIn, lenOut) * 0.45);
                    if (r > 1.0)
                    {
                        var pStart = curr - new Vector(vIn.X / lenIn * r, vIn.Y / lenIn * r);
                        var pEnd = curr + new Vector(vOut.X / lenOut * r, vOut.Y / lenOut * r);
                        ctx.LineTo(pStart);
                        ctx.QuadraticBezierTo(curr, pEnd);
                    }
                    else
                    {
                        ctx.LineTo(curr);
                    }
                }
                ctx.LineTo(waypoints[^1]);
                ctx.EndFigure(false);
            }

            if (ArrowEnds is ArrowHeadEnds.End or ArrowHeadEnds.Both)
                DrawEndArrowhead(ctx, waypoints.Count >= 2 ? waypoints[^2] : source, target);
        }

        return geometry;
    }

    protected override Point GetTextPosition(FormattedText text, Point source, Point target)
    {
        var waypoints = _cachedWaypoints.Count >= 2 && _cachedSource == source && _cachedTarget == target
            ? _cachedWaypoints
            : [source, target];

        var bestMid = new Point((source.X + target.X) / 2, (source.Y + target.Y) / 2);
        var bestScore = -1.0;

        for (var i = 0; i < waypoints.Count - 1; i++)
        {
            var a = waypoints[i];
            var b = waypoints[i + 1];
            var len = Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y);
            // Prefer middle segments over short stub segments next to ports.
            var interiorBonus = (i > 0 && i < waypoints.Count - 2) ? 40.0 : 0.0;
            var score = len + interiorBonus;
            if (score > bestScore)
            {
                bestScore = score;
                bestMid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            }
        }

        return new Point(bestMid.X - text.Width / 2, bestMid.Y - text.Height / 2);
    }

    protected override void DrawTextBackground(DrawingContext context, Rect bounds)
    {
        var isDark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        var fill = TextBackground ?? new SolidColorBrush(isDark ? Color.Parse("#E61E293B") : Color.Parse("#F2F8FAFC"));
        var border = new Pen(new SolidColorBrush(isDark ? Color.Parse("#475569") : Color.Parse("#CBD5E1")), 1);
        context.DrawRectangle(fill, border, bounds, 4, 4);
    }

    private void DrawEndArrowhead(StreamGeometryContext ctx, Point prev, Point tip)
    {
        var dir = tip - prev;
        var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        var ux = len > 0.001 ? dir.X / len : 0;
        var uy = len > 0.001 ? dir.Y / len : 1;

        var aw = ArrowSize.Width > 0 ? ArrowSize.Width : 9;
        var ah = ArrowSize.Height > 0 ? ArrowSize.Height : 9;
        var baseCenter = new Point(tip.X - ux * ah, tip.Y - uy * ah);
        var perp = new Vector(-uy * (aw * 0.45), ux * (aw * 0.45));

        ctx.BeginFigure(tip, true);
        ctx.LineTo(baseCenter + perp);
        ctx.LineTo(baseCenter - perp);
        ctx.EndFigure(true);
    }

    private IReadOnlyList<Point> ComputeWaypoints(Point source, Point target)
    {
        var canvas = this.FindAncestorOfType<StateMachineCanvas>();
        var nodes = canvas?.GraphDocument?.Nodes;
        var transition = DataContext as TransitionViewModel;

        if (nodes is null || nodes.Count == 0 || transition is null)
            return FallbackPoints(source, target);

        var sourceId = transition.SourcePort.NodeId;
        var targetId = transition.TargetPort.NodeId;

        var allRects = new List<Rect>(nodes.Count);
        var intermediateObstacles = new List<Rect>(nodes.Count);
        Rect? sourceRect = null;
        Rect? targetRect = null;

        foreach (var node in nodes)
        {
            var r = new Rect(node.Location, new Size(node.NodeWidth, node.NodeHeight));
            allRects.Add(r.Inflate(ObstaclePadding));
            if (string.Equals(node.Id, sourceId, StringComparison.Ordinal))
                sourceRect = r;
            else if (string.Equals(node.Id, targetId, StringComparison.Ordinal))
                targetRect = r;
            else
                intermediateObstacles.Add(r.Inflate(ObstaclePadding));
        }

        // Downward flow
        if (target.Y > source.Y + 14)
        {
            if (Math.Abs(target.X - source.X) < 4
                && !SegmentHitsAny(source, target, intermediateObstacles))
                return [source, target];

            var midY = (source.Y + target.Y) / 2;
            var p1 = new Point(source.X, midY);
            var p2 = new Point(target.X, midY);
            if (!PathHitsAny([source, p1, p2, target], intermediateObstacles))
                return [source, p1, p2, target];

            var exitY = source.Y + 20;
            var entryY = target.Y - 22;
            if (TryFindGutterX(source, target, exitY, entryY, sourceRect, targetRect, allRects, intermediateObstacles, preferOuter: false, out var gutterX))
            {
                return
                [
                    source,
                    new Point(source.X, exitY),
                    new Point(gutterX, exitY),
                    new Point(gutterX, entryY),
                    new Point(target.X, entryY),
                    target,
                ];
            }

            return [source, p1, p2, target];
        }

        // Upward / loop-back flow: exit down, travel through side gutter, enter top
        var loopExitY = source.Y + 22;
        var loopEntryY = target.Y - 24;
        var preferOuter = Math.Abs(target.X - source.X) < 120;
        if (TryFindGutterX(source, target, loopEntryY, loopExitY, sourceRect, targetRect, allRects, allRects, preferOuter, out var loopGutterX))
        {
            return
            [
                source,
                new Point(source.X, loopExitY),
                new Point(loopGutterX, loopExitY),
                new Point(loopGutterX, loopEntryY),
                new Point(target.X, loopEntryY),
                target,
            ];
        }

        var fallbackX = Math.Min(source.X, target.X) - 120;
        return
        [
            source,
            new Point(source.X, loopExitY),
            new Point(fallbackX, loopExitY),
            new Point(fallbackX, loopEntryY),
            new Point(target.X, loopEntryY),
            target,
        ];
    }

    private static bool TryFindGutterX(
        Point source,
        Point target,
        double minY,
        double maxY,
        Rect? sourceRect,
        Rect? targetRect,
        List<Rect> allRects,
        List<Rect> obstacles,
        bool preferOuter,
        out double gutterX)
    {
        var yTop = Math.Min(minY, maxY);
        var yBot = Math.Max(minY, maxY);

        var candidates = new List<double>();
        if (sourceRect is { } sr && targetRect is { } tr)
        {
            if (!preferOuter)
            {
                candidates.Add((sr.Right + tr.Left) / 2);
                candidates.Add((tr.Right + sr.Left) / 2);
                candidates.Add((source.X + target.X) / 2);
            }

            candidates.Add(Math.Min(sr.Left, tr.Left) - GutterOffset);
            candidates.Add(Math.Max(sr.Right, tr.Right) + GutterOffset);
        }

        if (allRects.Count > 0)
        {
            var minLeft = allRects.Min(r => r.Left);
            var maxRight = allRects.Max(r => r.Right);
            candidates.Add(minLeft - 16);
            candidates.Add(maxRight + 16);
        }

        foreach (var x in candidates)
        {
            var vSegA = new Point(x, yTop);
            var vSegB = new Point(x, yBot);
            if (!SegmentHitsAny(vSegA, vSegB, obstacles))
            {
                gutterX = x;
                return true;
            }
        }

        gutterX = candidates.Count > 0 ? candidates[0] : source.X - 100;
        return false;
    }

    private static bool PathHitsAny(Point[] points, List<Rect> obstacles)
    {
        for (var i = 0; i < points.Length - 1; i++)
        {
            if (SegmentHitsAny(points[i], points[i + 1], obstacles))
                return true;
        }
        return false;
    }

    private static bool SegmentHitsAny(Point a, Point b, List<Rect> obstacles)
    {
        var segRect = new Rect(
            Math.Min(a.X, b.X),
            Math.Min(a.Y, b.Y),
            Math.Max(1, Math.Abs(b.X - a.X)),
            Math.Max(1, Math.Abs(b.Y - a.Y)));

        foreach (var obs in obstacles)
        {
            if (segRect.Intersects(obs))
                return true;
        }
        return false;
    }

    private static IReadOnlyList<Point> FallbackPoints(Point source, Point target)
    {
        var midY = (source.Y + target.Y) / 2;
        return [source, new Point(source.X, midY), new Point(target.X, midY), target];
    }
}
