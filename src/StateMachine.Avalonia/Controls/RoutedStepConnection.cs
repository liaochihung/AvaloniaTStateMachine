using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Nodify.Avalonia.Connections;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;

namespace StateMachine.Avalonia.Controls;

/// <summary>
/// Obstacle-aware orthogonal connection with rounded corners, custom waypoints,
/// 8-point node anchor attachment, and visual edit handles when selected in Design mode.
/// </summary>
internal sealed class RoutedStepConnection : StepConnection
{
    private const double DefaultCornerRadius = 8.0;
    private const double ObstaclePadding = 14.0;
    private const double GutterOffset = 28.0;

    private static readonly IBrush HandleFillBrush = new SolidColorBrush(Color.Parse("#F8FAFC"));
    private static readonly Pen EndpointHandlePen = new(new SolidColorBrush(Color.Parse("#0284C7")), 2);
    private static readonly IBrush MidHandleBrush = new SolidColorBrush(Color.Parse("#38BDF8"));
    private static readonly IBrush BezierHandleBrush = new SolidColorBrush(Color.Parse("#F59E0B"));
    private static readonly Pen BezierGuidePen = new(new SolidColorBrush(Color.Parse("#9938BDF8")), 1.2, new DashStyle([4, 3], 0));

    private static readonly StyledProperty<int> RouteRevisionProperty =
        AvaloniaProperty.Register<RoutedStepConnection, int>("RouteRevision");

    static RoutedStepConnection()
    {
        AffectsGeometry<RoutedStepConnection>(RouteRevisionProperty);
    }

    private TransitionViewModel? _hookedTransition;
    private IReadOnlyList<Point> _cachedWaypoints = [];
    private Point _cachedSource;
    private Point _cachedTarget;
    private Point? _cachedBezierC1;
    private Point? _cachedBezierC2;

    public RoutedStepConnection()
    {
        DataContextChanged += (_, _) => HookTransition();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookTransition();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_hookedTransition is { } previous)
        {
            previous.PropertyChanged -= OnTransitionPropertyChanged;
            _hookedTransition = null;
        }
    }

    private void HookTransition()
    {
        if (_hookedTransition is { } previous)
        {
            previous.PropertyChanged -= OnTransitionPropertyChanged;
            _hookedTransition = null;
        }

        if (DataContext is TransitionViewModel transition)
        {
            transition.PropertyChanged += OnTransitionPropertyChanged;
            _hookedTransition = transition;
            BumpRouteRevision();
        }
    }

    private void OnTransitionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        => BumpRouteRevision();

    private void BumpRouteRevision()
    {
        SetValue(RouteRevisionProperty, GetValue(RouteRevisionProperty) + 1);
        InvalidateVisual();
    }

    protected override Geometry? CreateDefiningGeometry()
    {
        var canvas = this.FindAncestorOfType<StateMachineCanvas>();
        var nodes = canvas?.GraphDocument?.Nodes;
        var transition = DataContext as TransitionViewModel;

        var (source, target) = transition is not null && nodes is not null
            ? ResolveEndpoints(transition, nodes)
            : (Source, Target);

        var curveStyle = transition?.CurveStyle ?? ConnectionCurveStyle.Orthogonal;

        if (curveStyle == ConnectionCurveStyle.Bezier)
        {
            var (c1, c2) = ResolveBezierControls(transition, source, target);
            _cachedSource = source;
            _cachedTarget = target;
            _cachedBezierC1 = c1;
            _cachedBezierC2 = c2;
            _cachedWaypoints = SampleCubicBezier(source, c1, c2, target, steps: 12);

            var bezier = new StreamGeometry();
            using (var ctx = bezier.Open())
            {
                ctx.BeginFigure(source, false);
                ctx.CubicBezierTo(c1, c2, target);
                ctx.EndFigure(false);
            }
            return bezier;
        }

        _cachedBezierC1 = null;
        _cachedBezierC2 = null;

        var waypoints = transition is not null && nodes is not null
            ? ComputeWaypoints(transition, nodes, source, target)
            : FallbackPoints(source, target);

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
                var lastPt = waypoints[^1];
                if (ArrowEnds is ArrowHeadEnds.End or ArrowHeadEnds.Both && waypoints.Count >= 2)
                {
                    // Stop the stroke slightly behind the solid arrowhead tip so dashed/dotted
                    // strokes never poke through the filled triangle.
                    var prevPt = waypoints[^2];
                    var dir = lastPt - prevPt;
                    var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
                    var trim = Math.Min((ArrowSize.Height > 0 ? ArrowSize.Height : 9) * 0.65, len * 0.4);
                    if (len > 0.001 && trim > 0)
                        lastPt = new Point(lastPt.X - dir.X / len * trim, lastPt.Y - dir.Y / len * trim);
                }
                ctx.LineTo(lastPt);
                ctx.EndFigure(false);
            }
        }

        return geometry;
    }

    protected override void Render(DrawingContext context)
    {
        base.Render(context);

        if (_cachedWaypoints.Count >= 2
            && ArrowEnds is ArrowHeadEnds.End or ArrowHeadEnds.Both
            && Stroke is { } strokeBrush)
        {
            var arrowGeometry = BuildEndArrowheadGeometry(_cachedWaypoints[^2], _cachedWaypoints[^1]);
            context.DrawGeometry(strokeBrush, null, arrowGeometry);
        }

        if (DataContext is not TransitionViewModel { IsSelected: true })
            return;
        var canvas = this.FindAncestorOfType<StateMachineCanvas>();
        if (canvas?.GraphDocument?.EditorMode != EditorMode.Design)
            return;
        if (_cachedWaypoints.Count < 2)
            return;

        // Endpoint rewire handles (Start & End)
        context.DrawEllipse(HandleFillBrush, EndpointHandlePen, _cachedWaypoints[0], 6, 6);
        context.DrawEllipse(HandleFillBrush, EndpointHandlePen, _cachedWaypoints[^1], 6, 6);

        if (DataContext is TransitionViewModel { CurveStyle: ConnectionCurveStyle.Bezier })
        {
            if (_cachedBezierC1 is { } c1 && _cachedBezierC2 is { } c2)
            {
                context.DrawLine(BezierGuidePen, _cachedWaypoints[0], c1);
                context.DrawLine(BezierGuidePen, _cachedWaypoints[^1], c2);
                context.DrawEllipse(BezierHandleBrush, EndpointHandlePen, c1, 5.5, 5.5);
                context.DrawEllipse(BezierHandleBrush, EndpointHandlePen, c2, 5.5, 5.5);
            }
            return;
        }

        // Segment midpoint handles for orthogonal X/Y dragging
        for (var i = 0; i < _cachedWaypoints.Count - 1; i++)
        {
            var a = _cachedWaypoints[i];
            var b = _cachedWaypoints[i + 1];
            var len = Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y);
            if (len < 20)
                continue;
            var mid = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            context.DrawRectangle(MidHandleBrush, EndpointHandlePen, new Rect(mid.X - 4, mid.Y - 4, 8, 8), 2, 2);
        }
    }

    protected override Point GetTextPosition(FormattedText text, Point source, Point target)
    {
        var waypoints = _cachedWaypoints.Count >= 2
            ? _cachedWaypoints
            : [source, target];

        var bestMid = new Point((source.X + target.X) / 2, (source.Y + target.Y) / 2);
        var bestScore = -1.0;

        for (var i = 0; i < waypoints.Count - 1; i++)
        {
            var a = waypoints[i];
            var b = waypoints[i + 1];
            var len = Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y);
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

    private StreamGeometry BuildEndArrowheadGeometry(Point prev, Point tip)
    {
        var dir = tip - prev;
        var len = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
        var ux = len > 0.001 ? dir.X / len : 0;
        var uy = len > 0.001 ? dir.Y / len : 1;

        var aw = ArrowSize.Width > 0 ? ArrowSize.Width : 10;
        var ah = ArrowSize.Height > 0 ? ArrowSize.Height : 10;
        var baseCenter = new Point(tip.X - ux * ah, tip.Y - uy * ah);
        var perp = new Vector(-uy * (aw * 0.45), ux * (aw * 0.45));

        var arrow = new StreamGeometry();
        using var ctx = arrow.Open();
        ctx.BeginFigure(tip, true);
        ctx.LineTo(baseCenter + perp);
        ctx.LineTo(baseCenter - perp);
        ctx.EndFigure(true);
        return arrow;
    }

    internal static (Point Source, Point Target) ResolveEndpoints(
        TransitionViewModel transition,
        IReadOnlyList<NodeViewModel> nodes)
    {
        var source = transition.SourcePort.Anchor;
        var target = transition.TargetPort.Anchor;

        if (transition.SourceAnchor is { } srcSide)
        {
            var srcNode = nodes.FirstOrDefault(n =>
                string.Equals(n.Id, transition.SourcePort.NodeId, StringComparison.Ordinal));
            if (srcNode is not null)
                source = srcNode.GetAnchorPoint(srcSide);
        }

        if (transition.TargetAnchor is { } tgtSide)
        {
            var tgtNode = nodes.FirstOrDefault(n =>
                string.Equals(n.Id, transition.TargetPort.NodeId, StringComparison.Ordinal));
            if (tgtNode is not null)
                target = tgtNode.GetAnchorPoint(tgtSide);
        }

        return (source, target);
    }

    internal static IReadOnlyList<Point> ComputeWaypoints(
        TransitionViewModel transition,
        IReadOnlyList<NodeViewModel> nodes)
    {
        var (source, target) = ResolveEndpoints(transition, nodes);
        return ComputeWaypoints(transition, nodes, source, target);
    }

    internal static IReadOnlyList<Point> ComputeWaypoints(
        TransitionViewModel transition,
        IReadOnlyList<NodeViewModel> nodes,
        Point source,
        Point target)
    {
        if (transition.CurveStyle == ConnectionCurveStyle.Bezier)
        {
            var (c1, c2) = ResolveBezierControls(transition, source, target);
            return SampleCubicBezier(source, c1, c2, target, steps: 12);
        }

        if (transition.CurveStyle == ConnectionCurveStyle.Straight)
        {
            if (transition.Waypoints is { Count: > 0 } straightWaypoints)
            {
                var pts = new List<Point>(straightWaypoints.Count + 2) { source };
                foreach (var wp in straightWaypoints)
                    pts.Add(new Point(wp.X, wp.Y));
                pts.Add(target);
                return pts;
            }
            return [source, target];
        }

        if (transition.Waypoints is { Count: > 0 } manual)
            return OrthogonalizeManualWaypoints(source, target, manual, transition.SourceAnchor, transition.TargetAnchor);

        if (nodes.Count == 0)
            return FallbackPoints(source, target);

        var sourceId = transition.SourcePort.NodeId;
        var targetId = transition.TargetPort.NodeId;

        var allRects = new List<Rect>(nodes.Count);
        var rawNodeRects = new List<Rect>(nodes.Count);
        var intermediateObstacles = new List<Rect>(nodes.Count);
        var tightIntermediateObstacles = new List<Rect>(nodes.Count);
        Rect? sourceRect = null;
        Rect? targetRect = null;

        foreach (var node in nodes)
        {
            var r = new Rect(node.Location, new Size(node.NodeWidth, node.NodeHeight));
            rawNodeRects.Add(r);
            allRects.Add(r.Inflate(ObstaclePadding));
            if (string.Equals(node.Id, sourceId, StringComparison.Ordinal))
                sourceRect = r;
            else if (string.Equals(node.Id, targetId, StringComparison.Ordinal))
                targetRect = r;
            else
            {
                intermediateObstacles.Add(r.Inflate(ObstaclePadding));
                tightIntermediateObstacles.Add(r.Inflate(4.0));
            }
        }

        // When custom 8-point anchors are specified on either end, route with strict 90-degree
        // outward exit/entry stubs so arrows always approach outside-in and never clip into nodes.
        if (transition.SourceAnchor is not null || transition.TargetAnchor is not null)
        {
            return RouteWithAnchorStubs(
                source,
                target,
                transition.SourceAnchor ?? AnchorSide.Bottom,
                transition.TargetAnchor ?? AnchorSide.Top);
        }

        // Downward flow
        if (target.Y > source.Y + 4)
        {
            if (Math.Abs(target.X - source.X) < 4
                && !SegmentHitsAny(source, target, intermediateObstacles))
                return [source, target];

            var midY = (source.Y + target.Y) / 2;
            var p1 = new Point(source.X, midY);
            var p2 = new Point(target.X, midY);
            if (!PathHitsAny([source, p1, p2, target], intermediateObstacles))
                return [source, p1, p2, target];

            if (target.Y - source.Y <= ObstaclePadding * 2 + 2
                && !PathHitsAny([source, p1, p2, target], tightIntermediateObstacles))
                return [source, p1, p2, target];

            var exitY = source.Y + 20;
            var entryY = target.Y - 22;
            if (TryFindGutterX(source, target, exitY, entryY, sourceRect, targetRect, allRects, intermediateObstacles, rawNodeRects, preferOuter: false, out var gutterX))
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

        // Upward / loop-back flow
        var loopExitY = source.Y + 22;
        var loopEntryY = target.Y - 24;
        var preferOuter = Math.Abs(target.X - source.X) < 120;
        if (TryFindGutterX(source, target, loopExitY, loopEntryY, sourceRect, targetRect, allRects, allRects, rawNodeRects, preferOuter, out var loopGutterX))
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

    internal static (Point C1, Point C2) ResolveBezierControls(
        TransitionViewModel? transition,
        Point source,
        Point target)
    {
        if (transition?.Waypoints is { Count: >= 2 } manual)
            return (new Point(manual[0].X, manual[0].Y), new Point(manual[1].X, manual[1].Y));

        return ComputeBezierControls(
            source,
            target,
            transition?.SourceAnchor ?? AnchorSide.Bottom,
            transition?.TargetAnchor ?? AnchorSide.Top);
    }

    internal static (Point C1, Point C2) ComputeBezierControls(
        Point source,
        Point target,
        AnchorSide sourceSide,
        AnchorSide targetSide)
    {
        var dist = Vector.Distance(source, target);
        var offset = Math.Clamp(dist * 0.42, 36.0, 160.0);
        var srcDir = OutwardNormal(sourceSide);
        var tgtDir = OutwardNormal(targetSide);
        return (
            new Point(source.X + srcDir.X * offset, source.Y + srcDir.Y * offset),
            new Point(target.X + tgtDir.X * offset, target.Y + tgtDir.Y * offset));
    }

    internal static IReadOnlyList<Point> SampleCubicBezier(Point p0, Point p1, Point p2, Point p3, int steps)
    {
        var pts = new List<Point>(steps + 1);
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            var u = 1.0 - t;
            var x = u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X;
            var y = u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y;
            pts.Add(new Point(x, y));
        }
        return pts;
    }

    internal static IReadOnlyList<Point> RouteWithAnchorStubs(
        Point source,
        Point target,
        AnchorSide sourceSide,
        AnchorSide targetSide)
    {
        const double stub = 24.0;
        var srcDir = OutwardNormal(sourceSide);
        var tgtDir = OutwardNormal(targetSide);

        var pExit = new Point(source.X + srcDir.X * stub, source.Y + srcDir.Y * stub);
        var pEntry = new Point(target.X + tgtDir.X * stub, target.Y + tgtDir.Y * stub);

        var srcHorizontal = Math.Abs(srcDir.X) > 0.5;
        var tgtHorizontal = Math.Abs(tgtDir.X) > 0.5;

        var pts = new List<Point>(8) { source, pExit };

        if (srcHorizontal && tgtHorizontal)
        {
            // Both horizontal: connect via vertical middle segment at midX (or outside if facing same side)
            var midX = (srcDir.X > 0 && tgtDir.X > 0)
                ? Math.Max(pExit.X, pEntry.X)
                : (srcDir.X < 0 && tgtDir.X < 0)
                    ? Math.Min(pExit.X, pEntry.X)
                    : (pExit.X + pEntry.X) / 2;
            pts.Add(new Point(midX, pExit.Y));
            pts.Add(new Point(midX, pEntry.Y));
        }
        else if (!srcHorizontal && !tgtHorizontal)
        {
            // Both vertical: connect via horizontal middle segment at midY (or outside if facing same side)
            var midY = (srcDir.Y > 0 && tgtDir.Y > 0)
                ? Math.Max(pExit.Y, pEntry.Y)
                : (srcDir.Y < 0 && tgtDir.Y < 0)
                    ? Math.Min(pExit.Y, pEntry.Y)
                    : (pExit.Y + pEntry.Y) / 2;
            pts.Add(new Point(pExit.X, midY));
            pts.Add(new Point(pEntry.X, midY));
        }
        else if (srcHorizontal && !tgtHorizontal)
        {
            // Source horizontal, target vertical: single 90° corner only when ahead of BOTH stubs.
            var corner = new Point(pEntry.X, pExit.Y);
            if ((corner.X - pExit.X) * srcDir.X >= 0 && (corner.Y - pEntry.Y) * tgtDir.Y >= 0)
            {
                pts.Add(corner);
            }
            else
            {
                var midY = (pExit.Y + pEntry.Y) / 2;
                pts.Add(new Point(pExit.X, midY));
                pts.Add(new Point(pEntry.X, midY));
            }
        }
        else
        {
            // Source vertical, target horizontal: single 90° corner only when ahead of BOTH stubs.
            var corner = new Point(pExit.X, pEntry.Y);
            if ((corner.Y - pExit.Y) * srcDir.Y >= 0 && (corner.X - pEntry.X) * tgtDir.X >= 0)
            {
                pts.Add(corner);
            }
            else
            {
                pts.Add(new Point(pEntry.X, pExit.Y));
            }
        }

        pts.Add(pEntry);
        pts.Add(target);
        return SimplifyCollinear(pts);
    }

    private static Vector OutwardNormal(AnchorSide side) => side switch
    {
        AnchorSide.Top => new Vector(0, -1),
        AnchorSide.Bottom => new Vector(0, 1),
        AnchorSide.Left or AnchorSide.TopLeft or AnchorSide.BottomLeft => new Vector(-1, 0),
        AnchorSide.Right or AnchorSide.TopRight or AnchorSide.BottomRight => new Vector(1, 0),
        _ => new Vector(0, 1),
    };

    private static IReadOnlyList<Point> SimplifyCollinear(List<Point> pts)
    {
        var result = new List<Point>(pts.Count);
        foreach (var p in pts)
        {
            if (result.Count > 0 && Vector.Distance(result[^1], p) < 0.5)
                continue;
            if (result.Count >= 2)
            {
                var a = result[^2];
                var b = result[^1];
                var sameX = Math.Abs(a.X - b.X) < 0.5 && Math.Abs(b.X - p.X) < 0.5;
                var sameY = Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(b.Y - p.Y) < 0.5;
                if (sameX || sameY)
                {
                    result[^1] = p;
                    continue;
                }
            }
            result.Add(p);
        }
        return result;
    }

    internal static IReadOnlyList<Point> OrthogonalizeManualWaypoints(
        Point source,
        Point target,
        IReadOnlyList<RoutePoint> manual,
        AnchorSide? sourceAnchor = null,
        AnchorSide? targetAnchor = null)
    {
        var pts = new List<Point>(manual.Count + 4) { source };
        foreach (var wp in manual)
            pts.Add(new Point(wp.X, wp.Y));
        pts.Add(target);

        // Keep source -> pts[1] strictly orthogonal when source node has moved.
        var first = pts[1];
        if (Math.Abs(source.X - first.X) > 0.5 && Math.Abs(source.Y - first.Y) > 0.5)
        {
            if (pts.Count >= 4 && Math.Abs(pts[1].Y - pts[2].Y) <= 0.5)
                pts[1] = new Point(source.X, first.Y);
            else if (pts.Count >= 4 && Math.Abs(pts[1].X - pts[2].X) <= 0.5)
                pts[1] = new Point(first.X, source.Y);
            else
            {
                var horizontalExit = sourceAnchor is AnchorSide.Left or AnchorSide.Right;
                pts.Insert(1, horizontalExit ? new Point(first.X, source.Y) : new Point(source.X, first.Y));
            }
        }

        // Keep pts[^2] -> target strictly orthogonal when target node has moved.
        var lastIdx = pts.Count - 2;
        var last = pts[lastIdx];
        if (Math.Abs(target.X - last.X) > 0.5 && Math.Abs(target.Y - last.Y) > 0.5)
        {
            if (pts.Count >= 4 && Math.Abs(pts[lastIdx].Y - pts[lastIdx - 1].Y) <= 0.5)
                pts[lastIdx] = new Point(target.X, last.Y);
            else if (pts.Count >= 4 && Math.Abs(pts[lastIdx].X - pts[lastIdx - 1].X) <= 0.5)
                pts[lastIdx] = new Point(last.X, target.Y);
            else
            {
                var horizontalEntry = targetAnchor is AnchorSide.Left or AnchorSide.Right;
                pts.Insert(pts.Count - 1, horizontalEntry ? new Point(last.X, target.Y) : new Point(target.X, last.Y));
            }
        }

        return pts;
    }

    internal static double DistancePointToSegment(Point p, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-6)
            return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));

        var t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1);
        var projX = a.X + t * dx;
        var projY = a.Y + t * dy;
        return Math.Sqrt((p.X - projX) * (p.X - projX) + (p.Y - projY) * (p.Y - projY));
    }

    private static bool TryFindGutterX(
        Point source,
        Point target,
        double exitY,
        double entryY,
        Rect? sourceRect,
        Rect? targetRect,
        List<Rect> allRects,
        List<Rect> obstacles,
        List<Rect> rawNodeRects,
        bool preferOuter,
        out double gutterX)
    {
        var yTop = Math.Min(exitY, entryY);
        var yBot = Math.Max(exitY, entryY);

        var candidates = new List<double>();
        if (sourceRect is { } sr && targetRect is { } tr)
        {
            if (!preferOuter)
            {
                candidates.Add((sr.Right + tr.Left) / 2);
                candidates.Add((tr.Right + sr.Left) / 2);
                candidates.Add((source.X + target.X) / 2);
                if (sr.Right < tr.Left)
                {
                    candidates.Add(sr.Right + GutterOffset);
                    candidates.Add(tr.Left - GutterOffset);
                }
                else if (tr.Right < sr.Left)
                {
                    candidates.Add(tr.Right + GutterOffset);
                    candidates.Add(sr.Left - GutterOffset);
                }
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

        double? verticalOnlyMatch = null;
        foreach (var x in candidates)
        {
            if (SegmentHitsAny(new Point(x, yTop), new Point(x, yBot), obstacles))
                continue;

            var exitClear = !SegmentHitsAny(new Point(source.X, exitY), new Point(x, exitY), rawNodeRects);
            var entryClear = !SegmentHitsAny(new Point(x, entryY), new Point(target.X, entryY), rawNodeRects);
            if (exitClear && entryClear)
            {
                gutterX = x;
                return true;
            }

            verticalOnlyMatch ??= x;
        }

        if (verticalOnlyMatch is { } fallbackMatch)
        {
            gutterX = fallbackMatch;
            return true;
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
