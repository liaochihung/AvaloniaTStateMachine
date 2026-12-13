using Avalonia;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class RoutedStepConnectionTests
{
    private static bool AnySegmentEntersRect(IReadOnlyList<Point> points, Rect rect)
    {
        var interior = rect.Deflate(1.0);
        for (var i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            var seg = new Rect(
                Math.Min(a.X, b.X),
                Math.Min(a.Y, b.Y),
                Math.Max(1, Math.Abs(b.X - a.X)),
                Math.Max(1, Math.Abs(b.Y - a.Y)));
            if (seg.Intersects(interior))
                return true;
        }
        return false;
    }

    [Fact]
    public void ShallowDownwardCrossColumnRoute_StaysInHorizontalCorridor_WithoutCrossingSourceNode()
    {
        var doc = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "PizzaOrderSubset",
            Nodes =
            [
                new NodeDefinition { Id = "PromptPizza", Kind = NodeKind.Step, X = 180, Y = 418 },
                new NodeDefinition { Id = "MorePizza", Kind = NodeKind.Decision, X = 182, Y = 526 },
                new NodeDefinition { Id = "SaveOrder", Kind = NodeKind.Step, X = 450, Y = 400 },
                new NodeDefinition { Id = "ThanksGoodbye", Kind = NodeKind.Step, X = 450, Y = 506 },
                new NodeDefinition { Id = "CancelOrder", Kind = NodeKind.Step, X = 710, Y = 400 },
                new NodeDefinition { Id = "GoodbyeNoOrder", Kind = NodeKind.Step, X = 710, Y = 506 },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "PromptPizza", Target = "MorePizza" },
                new TransitionDefinition { Source = "PromptPizza", Port = "Timeout", Target = "GoodbyeNoOrder" },
            ],
        });

        var timeout = doc.Transitions.Single(t => t.PortName == "Timeout");
        var pts = RoutedStepConnection.ComputeWaypoints(timeout, doc.Nodes);

        Assert.Equal(4, pts.Count);
        Assert.Equal(500, pts[1].Y, 0.5);
        Assert.Equal(500, pts[2].Y, 0.5);

        foreach (var node in doc.Nodes)
        {
            var rect = new Rect(node.Location, new Size(node.NodeWidth, node.NodeHeight));
            Assert.False(AnySegmentEntersRect(pts, rect), $"Route crossed node {node.Id}");
        }
    }

    [Fact]
    public void CrossColumnUpwardRoute_PrefersRightGutter_InsteadOfSlicingThroughSourceNode()
    {
        var doc = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "CrossColumnUpward",
            Nodes =
            [
                new NodeDefinition { Id = "PromptPizza", Kind = NodeKind.Step, X = 180, Y = 418 },
                new NodeDefinition { Id = "SaveOrder", Kind = NodeKind.Step, X = 450, Y = 400 },
                new NodeDefinition { Id = "ThanksGoodbye", Kind = NodeKind.Step, X = 450, Y = 506 },
                new NodeDefinition { Id = "GoodbyeNoOrder", Kind = NodeKind.Step, X = 710, Y = 490 },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "PromptPizza", Port = "Timeout", Target = "GoodbyeNoOrder" },
            ],
        });

        var timeout = doc.Transitions.Single();
        var pts = RoutedStepConnection.ComputeWaypoints(timeout, doc.Nodes);

        var prompt = doc.Nodes.Single(n => n.Id == "PromptPizza");
        var promptRect = new Rect(prompt.Location, new Size(prompt.NodeWidth, prompt.NodeHeight));
        Assert.False(AnySegmentEntersRect(pts, promptRect), "Upward route must not slice through source node");
        Assert.True(pts[2].X > promptRect.Right, $"Expected gutter right of source ({promptRect.Right}), got {pts[2].X}");
    }
}
