using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class PortMarkerLayoutTests(HeadlessSessionFixture fixture) : IClassFixture<HeadlessSessionFixture>
{
    private static GraphDocumentViewModel CreateDocument() =>
        GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "MarkerLayout",
            Nodes =
            [
                new NodeDefinition { Id = "Go", Kind = NodeKind.Start },
                new NodeDefinition { Id = "Work", Kind = NodeKind.Step },
                new NodeDefinition { Id = "Done", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "Go", Target = "Work" },
                new TransitionDefinition { Source = "Work", Target = "Done" },
            ],
        });

    private static Control FindConnectorByPort(Control scope, PortViewModel port) =>
        (Control)scope.GetVisualDescendants()
            .Single(v => v.GetType().Name == "Connector" && ReferenceEquals(v.DataContext, port));

    private static Point PositionInPortCanvas(Control connector)
    {
        var portCanvas = connector.GetVisualAncestors().OfType<Canvas>().First();
        return connector.TranslatePoint(default, portCanvas)!.Value;
    }

    [Fact]
    public async Task PortMarkers_LayOutAtComputedPositions_InsteadOfNodeTopLeft()
    {
        await fixture.Session.Dispatch(() =>
        {
            var document = CreateDocument();
            var canvas = new StateMachineCanvas { GraphDocument = document };
            var window = new Window { Width = 800, Height = 450, Content = canvas };
            try
            {
                window.Show();
                window.UpdateLayout();

                var work = document.Nodes.Single(n => n.Id == "Work");
                var input = FindConnectorByPort(canvas, work.InputPort!);
                var output = FindConnectorByPort(canvas, work.OutputPorts.Single());

                var inputPos = PositionInPortCanvas(input);
                var outputPos = PositionInPortCanvas(output);

                Assert.Equal(work.NodeWidth / 2 - 6, inputPos.X, 0.5);
                Assert.Equal(-6, inputPos.Y, 0.5);
                Assert.Equal(work.NodeWidth / 2 - 6, outputPos.X, 0.5);
                Assert.Equal(work.NodeHeight - 6, outputPos.Y, 0.5);

                Assert.True(Math.Abs(inputPos.X) > 1);
                Assert.True(Math.Abs(outputPos.Y) > 1);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task PortMarkers_ReflowWhenOutputPortIsAdded()
    {
        await fixture.Session.Dispatch(() =>
        {
            var document = CreateDocument();
            var canvas = new StateMachineCanvas { GraphDocument = document };
            var window = new Window { Width = 800, Height = 450, Content = canvas };
            try
            {
                window.Show();
                window.UpdateLayout();

                var work = document.Nodes.Single(n => n.Id == "Work");
                var done = document.Nodes.Single(n => n.Id == "Done");
                var firstOutput = work.OutputPorts.Single();
                var beforePos = PositionInPortCanvas(FindConnectorByPort(canvas, firstOutput));

                Assert.True(document.AddTransition(work, done, "Timeout"));
                window.UpdateLayout();

                var secondOutput = work.OutputPorts.Single(p => p.Name == "Timeout");
                var afterFirstPos = PositionInPortCanvas(FindConnectorByPort(canvas, firstOutput));
                var secondPos = PositionInPortCanvas(FindConnectorByPort(canvas, secondOutput));

                Assert.Equal(firstOutput.MarkerLeft, afterFirstPos.X, 0.5);
                Assert.Equal(firstOutput.MarkerTop, afterFirstPos.Y, 0.5);
                Assert.Equal(secondOutput.MarkerLeft, secondPos.X, 0.5);
                Assert.Equal(secondOutput.MarkerTop, secondPos.Y, 0.5);
                Assert.True(afterFirstPos.X < beforePos.X);
                Assert.True(secondPos.X > beforePos.X);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task PortMarkers_AreNotClippedByNodeAncestors()
    {
        await fixture.Session.Dispatch(() =>
        {
            var document = CreateDocument();
            var canvas = new StateMachineCanvas { GraphDocument = document };
            var window = new Window { Width = 800, Height = 450, Content = canvas };
            try
            {
                window.Show();
                window.UpdateLayout();

                var work = document.Nodes.Single(n => n.Id == "Work");
                var input = FindConnectorByPort(canvas, work.InputPort!);
                var output = FindConnectorByPort(canvas, work.OutputPorts.Single());

                var clippingAncestors = input.GetVisualAncestors()
                    .TakeWhile(v => v.GetType().Name != "NodifyEditor")
                    .Where(v => v.ClipToBounds)
                    .Select(v => $"{v.GetType().Name}(Name={v.Name}, Bounds={v.Bounds})")
                    .ToList();

                Assert.Empty(clippingAncestors);

                var nodeRoot = input.GetVisualAncestors()
                    .OfType<Panel>()
                    .First(p => p.Width == work.NodeWidth && p.Height == work.NodeHeight);
                var inputInNode = input.TranslatePoint(default, nodeRoot)!.Value;
                var outputInNode = output.TranslatePoint(default, nodeRoot)!.Value;

                Assert.Equal(work.NodeWidth / 2 - 6, inputInNode.X, 0.5);
                Assert.Equal(-6, inputInNode.Y, 0.5);
                Assert.Equal(work.NodeWidth / 2 - 6, outputInNode.X, 0.5);
                Assert.Equal(work.NodeHeight - 6, outputInNode.Y, 0.5);
            }
            finally
            {
                window.Close();
            }
        }, CancellationToken.None);
    }
}
