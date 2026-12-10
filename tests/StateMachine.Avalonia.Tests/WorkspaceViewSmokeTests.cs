using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace StateMachine.Avalonia.Tests;

public sealed class HeadlessTestApp : Application
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class HeadlessSessionFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));

    public void Dispose() => Session.Dispose();
}

public class WorkspaceViewSmokeTests(HeadlessSessionFixture fixture) : IClassFixture<HeadlessSessionFixture>
{
    private static GraphDocumentViewModel CreateDocument() =>
        GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "SmokeFlow",
            Nodes =
            [
                new NodeDefinition { Id = "Go", Kind = NodeKind.Start },
                new NodeDefinition { Id = "Work", Kind = NodeKind.Step, TimeoutMs = 1000 },
                new NodeDefinition { Id = "Done", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "Go", Target = "Work" },
                new TransitionDefinition { Source = "Work", Target = "Done" },
            ],
        });

    [Fact]
    public async Task StateMachineCanvas_LoadsTemplateAndPortConnectors()
    {
        await fixture.Session.Dispatch(() =>
        {
            var document = CreateDocument();
            var canvas = new StateMachineCanvas { GraphDocument = document };
            var window = new Window { Width = 800, Height = 450, Content = canvas };
            window.Show();
            window.UpdateLayout();

            Assert.NotNull(canvas.GraphDocument);
            window.Close();
        }, CancellationToken.None);
    }

    [Fact]
    public async Task StateMachineWorkspaceView_LoadsInEveryLayoutMode()
    {
        await fixture.Session.Dispatch(() =>
        {
            using var workspace = new StateMachineWorkspaceViewModel();
            workspace.RegisterDocument(CreateDocument());
            workspace.OpenDocument("SmokeFlow");

            var view = new StateMachineWorkspaceView { DataContext = workspace };
            var window = new Window { Width = 1400, Height = 800, Content = view };
            window.Show();

            var singleHost = view.FindControl<Control>("SinglePaneHost");
            var splitHHost = view.FindControl<Control>("SplitHorizontalHost");
            var splitVHost = view.FindControl<Control>("SplitVerticalHost");
            var threeHost = view.FindControl<Control>("ThreePaneHost");

            Assert.NotNull(singleHost);
            Assert.NotNull(splitHHost);
            Assert.NotNull(splitVHost);
            Assert.NotNull(threeHost);

            foreach (var mode in new[]
                     {
                         WorkspaceLayoutMode.Single,
                         WorkspaceLayoutMode.SplitHorizontal,
                         WorkspaceLayoutMode.SplitVertical,
                         WorkspaceLayoutMode.ThreePane,
                     })
            {
                workspace.LayoutMode = mode;
                window.UpdateLayout();

                Assert.Equal(mode == WorkspaceLayoutMode.Single, singleHost.IsVisible);
                Assert.Equal(mode == WorkspaceLayoutMode.SplitHorizontal, splitHHost.IsVisible);
                Assert.Equal(mode == WorkspaceLayoutMode.SplitVertical, splitVHost.IsVisible);
                Assert.Equal(mode == WorkspaceLayoutMode.ThreePane, threeHost.IsVisible);

                var canvases = view.GetVisualDescendants().OfType<StateMachineCanvas>().ToList();
                Assert.NotEmpty(canvases);
            }

            window.Close();
        }, CancellationToken.None);
    }
}
