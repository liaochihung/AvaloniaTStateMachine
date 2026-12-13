using System.IO;
using Avalonia;
using StateMachine.Avalonia.ViewModels;
using StateMachine.Core;
using Xunit;

namespace StateMachine.Avalonia.Tests;

public class GraphDocumentEditingTests : IDisposable
{
    private readonly List<string> _tempFiles = [];

    private static StateMachineDefinition BaseDefinition() => new()
    {
        Name = "EditFlow",
        Nodes =
        [
            new NodeDefinition { Id = "Go", Kind = NodeKind.Start, X = 40, Y = 120 },
            new NodeDefinition { Id = "Work", Kind = NodeKind.Step, TimeoutMs = 1000 },
            new NodeDefinition { Id = "Done", Kind = NodeKind.Stop },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "Go", Target = "Work" },
            new TransitionDefinition { Source = "Work", Target = "Done" },
        ],
    };

    private static GraphDocumentViewModel CreateDocument() =>
        GraphDocumentViewModel.FromDefinition(BaseDefinition());

    private static NodeViewModel Node(GraphDocumentViewModel document, string id) =>
        document.Nodes.Single(n => n.Id == id);

    [Fact]
    public void AddNode_GeneratesUniqueValidIdsAndAutoPorts()
    {
        var document = CreateDocument();

        var start = document.AddNode(NodeKind.Start);
        var step1 = document.AddNode(NodeKind.Step);
        var step2 = document.AddNode(NodeKind.Step);
        var decision = document.AddNode(NodeKind.Decision);
        var sub = document.AddNode(NodeKind.SubMachine);
        var link = document.AddNode(NodeKind.Link);
        var stop = document.AddNode(NodeKind.Stop);

        Assert.Equal("Start1", start.Id);
        Assert.Equal("Step1", step1.Id);
        Assert.Equal("Step2", step2.Id);
        Assert.Equal("Decision1", decision.Id);
        Assert.Equal("SubMachine1", sub.Id);
        Assert.Equal("Link1", link.Id);
        Assert.Equal("Stop1", stop.Id);

        Assert.All(
            [start, step1, step2, decision, sub, link, stop],
            n => Assert.True(GraphValidator.IsValidIdentifier(n.Id)));

        // Start 自動帶 Next 出口且無入口；其餘節點自動帶入口
        Assert.Equal("Next", Assert.Single(start.OutputPorts).Name);
        Assert.Null(start.InputPort);
        foreach (var node in new[] { step1, step2, decision, sub, link, stop })
            Assert.NotNull(node.InputPort);

        // 指定座標優先
        var placed = document.AddNode(NodeKind.Step, new Point(500, 300));
        Assert.Equal(new Point(500, 300), placed.Location);
    }

    [Fact]
    public void AddNode_NewNodes_CarryDefaultOutputPorts()
    {
        var document = CreateDocument();

        var step = document.AddNode(NodeKind.Step);
        Assert.Equal("Next", Assert.Single(step.OutputPorts).Name);

        var sub = document.AddNode(NodeKind.SubMachine);
        Assert.Equal("Next", Assert.Single(sub.OutputPorts).Name);

        var decision = document.AddNode(NodeKind.Decision);
        Assert.Equal(["True", "False"], decision.OutputPorts.Select(p => p.Name));

        // Stop / Link 無出口；Start 維持原本 "Next"
        Assert.Empty(document.AddNode(NodeKind.Stop).OutputPorts);
        Assert.Empty(document.AddNode(NodeKind.Link).OutputPorts);
    }

    [Fact]
    public void AddTransition_FromPrebuiltDefaultPort_ReusesPortAndStaysDefinitionCompatible()
    {
        var document = CreateDocument();
        var step = document.AddNode(NodeKind.Step);
        var target = document.AddNode(NodeKind.Step);

        Assert.True(document.AddTransition(step, target));

        // 預建的 "Next" 出口被直接重用，不會多出一條同名出口
        Assert.Equal("Next", Assert.Single(step.OutputPorts).Name);
        Assert.True(step.OutputPorts.Single().IsConnected);

        // ToDefinition 仍維持 "Next" 預設轉移相容（null/"Next" 皆視為預設出口）
        var definition = document.ToDefinition();
        var transition = Assert.Single(definition.Transitions,
            t => t.Source == step.Id);
        Assert.True(transition.Port is null or "Next");
        Assert.Equal("Next", document.Transitions.Single(
            t => t.SourcePort.NodeId == step.Id).DisplayPortName);
    }

    [Fact]
    public void AddNode_ConflictingId_KeepsIncrementing()
    {
        var document = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "Clash",
            Nodes = [new NodeDefinition { Id = "Step1", Kind = NodeKind.Start }],
            Transitions = [],
        });

        var added = document.AddNode(NodeKind.Step);
        Assert.Equal("Step2", added.Id);
    }

    [Fact]
    public void RemoveNode_CascadesIncomingAndOutgoingTransitions()
    {
        var document = CreateDocument();
        var mid = Node(document, "Work");

        Assert.True(document.RemoveNode(mid));

        Assert.Empty(document.Transitions);
        Assert.DoesNotContain(document.Nodes, n => n.Id == "Work");
        Assert.False(Node(document, "Done").InputPort!.IsConnected);
        Assert.Equal(2, document.Nodes.Count);
    }

    [Fact]
    public void AddTransition_CreatesPortsToneAndFlags()
    {
        var document = CreateDocument();
        var decision = document.AddNode(NodeKind.Decision);
        var target = document.AddNode(NodeKind.Step);

        Assert.True(document.AddTransition(decision, target, "True"));

        var port = decision.OutputPorts.Single(p => p.Name == "True");
        Assert.Equal("True", port.Name);
        Assert.True(port.IsConnected);
        Assert.True(port.ShowNameLabel);

        var transition = Assert.Single(document.Transitions, t => t.SourcePort.NodeId == decision.Id);
        Assert.Equal(SemanticTone.Positive, transition.SemanticTone);
        Assert.True(target.InputPort!.IsConnected);

        // 同出口重複連接會取代舊連線（一個出口一條線）
        var other = document.AddNode(NodeKind.Step);
        document.AddTransition(decision, other, "True");

        var replacements = document.Transitions.Count(t =>
            t.SourcePort.NodeId == decision.Id && t.SourcePort.Name == "True");
        Assert.Equal(1, replacements);
        Assert.Equal(other.Id, document.Transitions.Single(t =>
            t.SourcePort.NodeId == decision.Id && t.SourcePort.Name == "True").TargetPort.NodeId);
        Assert.False(target.InputPort!.IsConnected);
    }

    [Fact]
    public void RemoveTransition_CleansConnectionFlags()
    {
        var document = CreateDocument();
        var transition = document.Transitions.Single(t => t.SourcePort.NodeId == "Work");

        Assert.True(document.RemoveTransition(transition));

        Assert.False(transition.SourcePort.IsConnected);
        Assert.False(Node(document, "Done").InputPort!.IsConnected);
        Assert.Single(document.Transitions);
    }

    [Fact]
    public void UpdateNodeProperties_NotifiesAndApplies()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");
        var notified = false;
        work.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NodeViewModel.Title) or nameof(NodeViewModel.DisplayName))
                notified = true;
        };

        document.UpdateNodeProperties(work, title: "新標題", timeoutMs: 2500, stopOutcome: null, subMachineRef: null, linkTarget: null);

        Assert.True(notified);
        Assert.Equal("新標題", work.DisplayName);
        Assert.True(work.IsTimeoutEnabled);
        Assert.Equal(2500, work.TimeoutMs);

        // 全 null 不產生多餘的 Undo 記錄
        var undoBefore = document.CanUndo;
        document.UpdateNodeProperties(work, null, null, null, null, null);
        Assert.Equal("新標題", work.Title);
        Assert.True(undoBefore);
    }

    [Fact]
    public void UndoRedo_RestoresDefinitionExactly()
    {
        var document = CreateDocument();
        var baseline = document.ToJson();
        Assert.False(document.CanUndo);
        Assert.False(document.CanRedo);

        var extra = document.AddNode(NodeKind.Step);
        document.AddTransition(Node(document, "Work"), extra);
        var decision = document.AddNode(NodeKind.Decision);
        document.AddTransition(decision, extra, "Retry");
        document.UpdateNodeProperties(extra, title: "重試站", timeoutMs: 800, stopOutcome: null, subMachineRef: null, linkTarget: null);
        document.RemoveTransition(document.Transitions.Single(t => t.SourcePort.NodeId == decision.Id));
        document.RemoveNode(decision);

        var finalJson = document.ToJson();
        Assert.True(document.CanUndo);

        for (var i = 0; i < 10 && document.CanUndo; i++)
            document.Undo();

        Assert.Equal(baseline, document.ToJson());
        Assert.False(document.CanUndo);
        Assert.True(document.CanRedo);

        for (var i = 0; i < 10 && document.CanRedo; i++)
            document.Redo();

        Assert.Equal(finalJson, document.ToJson());
        Assert.False(document.CanRedo);
    }

    [Fact]
    public void Editing_OperationsRefreshDiagnosticsImmediately()
    {
        var document = CreateDocument();
        Assert.Empty(document.Diagnostics);

        var secondStart = document.AddNode(NodeKind.Start);
        Assert.Contains(document.Diagnostics, d => d.Issue == GraphIssue.DuplicateStart);

        document.RemoveNode(secondStart);
        Assert.Empty(document.Diagnostics);

        document.AddTransition(Node(document, "Done"), Node(document, "Work"), "Retry");
        Assert.Contains(document.Diagnostics, d => d.Issue == GraphIssue.StopHasOutgoing);

        document.Undo();
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void DeleteSelected_RemovesNodeOrTransition()
    {
        var document = CreateDocument();
        var transition = document.Transitions.First();
        document.SelectedTransition = transition;
        Assert.True(document.DeleteSelected());
        Assert.DoesNotContain(document.Transitions, t => ReferenceEquals(t, transition));

        var node = Node(document, "Done");
        document.SelectedNode = node;
        Assert.True(document.DeleteSelected());
        Assert.DoesNotContain(document.Nodes, n => n.Id == "Done");
    }

    [Fact]
    public void Json_RoundTripsThroughStringAndFile()
    {
        var document = CreateDocument();
        document.AddNode(NodeKind.Decision);
        var json = document.ToJson();

        var reloaded = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "EditFlow",
            Nodes = [],
            Transitions = [],
        });
        reloaded.LoadFromJson(json);

        Assert.Equal(document.ToJson(), reloaded.ToJson());
        Assert.Equal("EditFlow", reloaded.Name);

        var path = Path.Combine(Path.GetTempPath(), $"sm-edit-{Guid.NewGuid():N}.sm.json");
        _tempFiles.Add(path);
        document.SaveToFile(path);

        var fromFile = CreateDocument();
        fromFile.LoadFromFile(path);
        Assert.Equal(document.ToJson(), fromFile.ToJson());
    }

    [Fact]
    public void LoadFromJson_InvalidPayload_Throws()
    {
        var document = CreateDocument();
        Assert.Throws<InvalidDataException>(() => document.LoadFromJson("{ not json"));
        Assert.Equal(3, document.Nodes.Count);
    }

    [Fact]
    public void UndoCommands_ExposeCanExecuteState()
    {
        var document = CreateDocument();
        Assert.False(document.UndoCommand.CanExecute(null));
        Assert.False(document.RedoCommand.CanExecute(null));
        Assert.False(document.DeleteSelectedCommand.CanExecute(null));

        document.AddNode(NodeKind.Step);
        Assert.True(document.UndoCommand.CanExecute(null));

        document.Undo();
        Assert.False(document.UndoCommand.CanExecute(null));
        Assert.True(document.RedoCommand.CanExecute(null));
    }

    [Fact]
    public void SelectedNodeProxyProperties_RecordUndo_RefreshDiagnostics_AndIgnoreUnchanged()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");
        document.SelectedNode = work;

        document.SelectedNodeTitle = "階段一";
        Assert.Equal("階段一", work.Title);
        Assert.True(document.CanUndo);

        document.SelectedNodeTimeoutMs = -5;
        Assert.Contains(document.Diagnostics, d => d.Issue == GraphIssue.InvalidTimeout);

        // 重複設定相同值不應多塞一筆 Undo
        document.SelectedNodeTimeoutMs = -5;

        document.Undo();
        Assert.Equal(1000, Node(document, "Work").TimeoutMs);
        Assert.Equal("階段一", Node(document, "Work").Title);
        Assert.DoesNotContain(document.Diagnostics, d => d.Issue == GraphIssue.InvalidTimeout);

        document.Undo();
        Assert.Null(Node(document, "Work").Title);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void NodeDrag_BeginAndCommit_MergesIntoSingleUndoStep_AndIgnoresUnmovedDrag()
    {
        var document = CreateDocument();
        document.EditorMode = EditorMode.Design;
        var work = Node(document, "Work");
        var initial = work.Location;

        document.BeginNodeDrag();
        work.Location = new Point(100, 50);
        work.Location = new Point(220, 140);
        Assert.True(document.CommitNodeDrag());
        Assert.True(document.CanUndo);

        document.Undo();
        Assert.Equal(initial, Node(document, "Work").Location);
        Assert.False(document.CanUndo);

        document.Redo();
        Assert.Equal(new Point(220, 140), Node(document, "Work").Location);

        // 未移動的拖曳不應寫入 Undo
        document.Undo();
        Assert.False(document.CanUndo);
        document.BeginNodeDrag();
        Assert.False(document.CommitNodeDrag());
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void SelectedNodeContextFlags_TrackNodeKind_AndInlineTimeoutValidation()
    {
        var document = CreateDocument();
        Assert.False(document.HasSelectedNode);
        Assert.False(document.SelectedNodeSupportsTimeout);

        var work = Node(document, "Work");
        document.SelectedNode = work;
        Assert.True(document.HasSelectedNode);
        Assert.True(document.SelectedNodeSupportsTimeout);
        Assert.False(document.SelectedNodeIsStop);
        Assert.False(document.SelectedNodeIsSubMachine);
        Assert.False(document.SelectedNodeIsLink);
        Assert.False(document.HasInvalidSelectedTimeout);

        document.SelectedNodeTimeoutMs = 0;
        Assert.True(document.HasInvalidSelectedTimeout);
        document.Undo();
        Assert.False(document.HasInvalidSelectedTimeout);

        var stop = Node(document, "Done");
        document.SelectedNode = stop;
        Assert.True(document.SelectedNodeIsStop);
        Assert.False(document.SelectedNodeSupportsTimeout);

        var sub = document.AddNode(NodeKind.SubMachine);
        Assert.True(document.SelectedNodeIsSubMachine);
        Assert.True(document.SelectedNodeSupportsTimeout);

        var link = document.AddNode(NodeKind.Link);
        Assert.True(document.SelectedNodeIsLink);
        Assert.False(document.SelectedNodeSupportsTimeout);
    }

    [Fact]
    public void NudgeSelectedNode_MovesInDesignModeOnly_AndSupportsUndoRedo()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");
        document.SelectedNode = work;
        var origin = work.Location;

        Assert.False(document.NudgeSelectedNode(10, 0));
        Assert.Equal(origin, work.Location);

        document.EditorMode = EditorMode.Design;
        Assert.True(document.NudgeSelectedNode(10, -20));
        Assert.Equal(origin + new Vector(10, -20), work.Location);
        Assert.True(document.CanUndo);

        document.Undo();
        Assert.Equal(origin, Node(document, "Work").Location);

        document.Redo();
        Assert.Equal(origin + new Vector(10, -20), Node(document, "Work").Location);
    }

    public void Dispose()
    {
        foreach (var path in _tempFiles)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
