using System.Reflection;
using Avalonia;
using StateMachine.Avalonia.Controls;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class GraphDocumentViewModelTests
{
    private static readonly HashSet<Type> visited = [];

    private static StateMachineDefinition CreateDefinition() => new()
    {
        Name = "FlowA",
        Namespace = "Tests.Flow",
        Version = 3,
        Nodes =
        [
            new NodeDefinition { Id = "Go", Kind = NodeKind.Start, Title = "啟動", X = 40, Y = 120 },
            new NodeDefinition { Id = "ReadInput", Kind = NodeKind.Step, Title = "讀取感測", X = 220, Y = 100, TimeoutMs = 2000 },
            new NodeDefinition { Id = "CheckOk", Kind = NodeKind.Decision, Title = "結果判定", X = 460, Y = 90 },
            new NodeDefinition { Id = "RunChild", Kind = NodeKind.SubMachine, SubMachineRef = "ChildFlow", X = 700, Y = 60 },
            new NodeDefinition { Id = "JumpAhead", Kind = NodeKind.Link, LinkTarget = "Done", X = 700, Y = 220 },
            new NodeDefinition { Id = "Done", Kind = NodeKind.Stop, Title = "完成", StopOutcome = "Ok", X = 940, Y = 110 },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "Go", Target = "ReadInput" },
            new TransitionDefinition { Source = "ReadInput", Port = "Next", Target = "CheckOk" },
            new TransitionDefinition { Source = "CheckOk", Port = "True", Target = "RunChild" },
            new TransitionDefinition { Source = "CheckOk", Port = "False", Target = "JumpAhead" },
            new TransitionDefinition { Source = "RunChild", Port = "Done", Target = "Done" },
        ],
    };

    private static GraphDocumentViewModel CreateDocument() =>
        GraphDocumentViewModel.FromDefinition(CreateDefinition());

    private static MachineRuntimeSnapshot Snapshot(
        MachineRunState state,
        string? currentNodeId,
        TimeSpan? stepElapsed = null,
        IReadOnlyList<TransitionRecord>? history = null,
        MachineRuntimeSnapshot? activeSub = null) =>
        new("FlowA", state, currentNodeId, stepElapsed, null, null, null, null, history ?? [], activeSub);

    [Fact]
    public void FromDefinition_ToDefinition_RoundTripsLosslessly()
    {
        var definition = CreateDefinition();
        var document = GraphDocumentViewModel.FromDefinition(definition);
        var roundTripped = document.ToDefinition();

        Assert.Equal(definition.Name, roundTripped.Name);
        Assert.Equal(definition.Namespace, roundTripped.Namespace);
        Assert.Equal(definition.Version, roundTripped.Version);
        Assert.Equal(definition.Nodes, roundTripped.Nodes);
        Assert.Equal(definition.Transitions, roundTripped.Transitions);
        Assert.Equal("FlowA", document.Name);
        Assert.Equal("Tests.Flow", document.GraphNamespace);
        Assert.Equal(3, document.Version);
        Assert.True(document.Validate().IsValid);
    }

    [Fact]
    public void ApplySnapshot_MarksActivePausedFaultedNodes()
    {
        var document = CreateDocument();

        document.ApplySnapshot(Snapshot(MachineRunState.Running, "ReadInput"));
        var step = document.Nodes.Single(n => n.Id == "ReadInput");
        Assert.True(step.IsActive);
        Assert.False(step.IsPaused);
        Assert.False(step.IsFaulted);

        document.ApplySnapshot(Snapshot(MachineRunState.Paused, "ReadInput"));
        Assert.True(step.IsActive);
        Assert.True(step.IsPaused);

        document.ApplySnapshot(Snapshot(MachineRunState.Faulted, "CheckOk"));
        Assert.False(step.IsActive);
        Assert.False(step.IsPaused);
        var decision = document.Nodes.Single(n => n.Id == "CheckOk");
        Assert.True(decision.IsFaulted);

        document.ApplySnapshot(Snapshot(MachineRunState.Idle, null));
        Assert.All(document.Nodes, n =>
        {
            Assert.False(n.IsActive);
            Assert.False(n.IsPaused);
            Assert.False(n.IsFaulted);
        });
    }

    [Fact]
    public void ApplySnapshot_ClampsTimeoutProgressToUnitRange()
    {
        var document = CreateDocument();

        document.ApplySnapshot(Snapshot(MachineRunState.Running, "ReadInput", TimeSpan.FromMilliseconds(500)));
        Assert.Equal(0.25, document.Nodes.Single(n => n.Id == "ReadInput").TimeoutProgress, precision: 6);

        document.ApplySnapshot(Snapshot(MachineRunState.Running, "ReadInput", TimeSpan.FromMilliseconds(20_000)));
        Assert.Equal(1.0, document.Nodes.Single(n => n.Id == "ReadInput").TimeoutProgress, precision: 6);

        document.ApplySnapshot(Snapshot(MachineRunState.Running, "Go"));
        Assert.Equal(0, document.Nodes.Single(n => n.Id == "Go").TimeoutProgress);
    }

    [Fact]
    public void ApplySnapshot_ShowsSubMachineActiveStepBadge()
    {
        var child = new StateMachineDefinition
        {
            Name = "ChildFlow",
            Nodes =
            [
                new NodeDefinition { Id = "C1", Kind = NodeKind.Start },
                new NodeDefinition { Id = "Polish", Kind = NodeKind.Step, Title = "打磨站" },
                new NodeDefinition { Id = "C2", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "C1", Target = "Polish" },
                new TransitionDefinition { Source = "Polish", Target = "C2" },
            ],
        };
        var resolver = new SingleResolver(child);
        var document = GraphDocumentViewModel.FromDefinition(CreateDefinition(), resolver);

        document.ApplySnapshot(Snapshot(
            MachineRunState.Running,
            "RunChild",
            activeSub: new MachineRuntimeSnapshot("ChildFlow", MachineRunState.Running, "Polish", null, null, null, null, null, [])));

        var sub = document.Nodes.Single(n => n.Id == "RunChild");
        Assert.Equal("打磨站", sub.SubMachineActiveNodeTitle);
        Assert.True(sub.HasSubActiveStep);
    }

    [Fact]
    public void ApplySnapshot_MarksOnlyTheLatestTransitionAsRecentlyTaken()
    {
        var document = CreateDocument();
        var history = new[]
        {
            new TransitionRecord("Go", null, "ReadInput", DateTimeOffset.UnixEpoch),
            new TransitionRecord("RunChild", "Done", "Done", DateTimeOffset.UnixEpoch.AddSeconds(1)),
        };

        document.ApplySnapshot(Snapshot(MachineRunState.Running, "Done", history: history));

        var taken = document.Transitions.Where(t => t.IsRecentlyTaken).ToList();
        Assert.Single(taken);
        Assert.Equal("Done", taken[0].TargetPort.NodeId);
        Assert.Equal("RunChild", taken[0].SourcePort.NodeId);

        document.ApplySnapshot(Snapshot(MachineRunState.Idle, null));
        Assert.All(document.Transitions, t => Assert.False(t.IsRecentlyTaken));
    }

    [Fact]
    public void Ports_AndLocationStaySynchronized()
    {
        var document = CreateDocument();
        var go = document.Nodes.Single(n => n.Id == "Go");

        go.X = 500;
        go.Y = 260;

        Assert.Equal(new Point(500, 260), go.Location);
        var output = go.OutputPorts.Single();
        Assert.Equal(new Point(500 + go.NodeWidth, 260 + go.NodeHeight / 2), output.Anchor);

        var readInput = document.Nodes.Single(n => n.Id == "ReadInput");
        Assert.NotNull(readInput.InputPort);
        Assert.True(readInput.InputPort!.IsConnected);
        Assert.True(output.IsConnected);
    }

    [Fact]
    public void EditorMode_TogglesNodeDraggability()
    {
        var document = CreateDocument();
        Assert.Equal(EditorMode.Monitor, document.EditorMode);
        Assert.All(document.Nodes, n => Assert.False(n.IsDraggable));

        document.EditorMode = EditorMode.Design;
        Assert.All(document.Nodes, n => Assert.True(n.IsDraggable));
    }

    [Fact]
    public void SemanticTone_MapsOutcomePortNames()
    {
        var document = CreateDocument();

        Assert.Equal(SemanticTone.Normal, document.Transitions.Single(t => t.SourcePort.NodeId == "Go").SemanticTone);
        Assert.Equal(SemanticTone.Positive, document.Transitions.Single(t => t.SourcePort.NodeId == "CheckOk" && t.PortName == "True").SemanticTone);
        Assert.Equal(SemanticTone.Positive, document.Transitions.Single(t => t.SourcePort.NodeId == "RunChild").SemanticTone);
        Assert.Equal(SemanticTone.Negative, document.Transitions.Single(t => t.SourcePort.NodeId == "CheckOk" && t.PortName == "False").SemanticTone);
        Assert.Equal(SemanticTone.Positive, document.Transitions.Single(t => t.SourcePort.NodeId == "RunChild" && t.PortName == "Done").SemanticTone);
    }

    [Fact]
    public void PublicApi_DoesNotLeakNodifyTypes()
    {
        var assembly = typeof(GraphDocumentViewModel).Assembly;
        var leaked = new List<string>();
        visited.Clear();

        foreach (var type in assembly.GetExportedTypes())
            Collect(type, leaked);

        Assert.Empty(leaked);

        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.GraphDocumentViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.NodeViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.PortViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.ViewModels.TransitionViewModel"));
        Assert.NotNull(assembly.GetType("StateMachine.Avalonia.Controls.StateMachineCanvas"));
    }

    private static void Collect(Type type, List<string> leaked)
    {
        if (!visited.Add(type))
            return;

        if (type.Namespace?.StartsWith("Nodify", StringComparison.Ordinal) == true)
            leaked.Add(type.FullName ?? type.Name);

        if (type.BaseType is not null && type.BaseType != typeof(object))
            Collect(type.BaseType, leaked);

        foreach (var iface in type.GetInterfaces())
            Collect(iface, leaked);

        foreach (var arg in type.GetGenericArguments())
            Collect(arg, leaked);

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Collect(property.PropertyType, leaked);
            foreach (var arg in property.PropertyType.GetGenericArguments())
                Collect(arg, leaked);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Collect(field.FieldType, leaked);

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Collect(method.ReturnType, leaked);
            foreach (var parameter in method.GetParameters())
                Collect(parameter.ParameterType, leaked);
        }

        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            foreach (var parameter in constructor.GetParameters())
                Collect(parameter.ParameterType, leaked);

        foreach (var eventInfo in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            Collect(eventInfo.EventHandlerType ?? typeof(object), leaked);
    }

    private sealed class SingleResolver(StateMachineDefinition child) : ISubMachineResolver
    {
        public StateMachineDefinition? Resolve(string name) =>
            string.Equals(name, child.Name, StringComparison.Ordinal) ? child : null;
    }
}