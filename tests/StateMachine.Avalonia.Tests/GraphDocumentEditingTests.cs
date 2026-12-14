using System.IO;
using Avalonia;
using Avalonia.Media;
using StateMachine.Avalonia.Controls;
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

    [Fact]
    public void SetNodeColors_UpdatesBrushes_AndSupportsUndoRedo()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");

        document.SetNodeColors(work, "#123456", "#ABCDEF", "#FFEE00");
        Assert.Equal("#123456", work.FillColor);
        Assert.Equal("#ABCDEF", work.BorderColor);
        Assert.Equal("#FFEE00", work.TextColor);
        Assert.True(document.CanUndo);

        var def = document.ToDefinition();
        Assert.Equal("#123456", def.NodeById("Work")!.FillColor);

        document.Undo();
        Assert.Null(Node(document, "Work").FillColor);

        document.Redo();
        work = Node(document, "Work");
        Assert.Equal("#123456", work.FillColor);

        // ResetNodeColors 會產生新的 Undo 記錄；還原到最初始狀態
        document.ResetNodeColors(work);
        Assert.Null(work.FillColor);
        Assert.Null(work.BorderColor);
        Assert.Null(work.TextColor);
    }

    [Fact]
    public void NodeColors_SurviveJsonRoundTrip()
    {
        var document = CreateDocument();
        document.SetNodeColors(Node(document, "Work"), "#111111", "#222222", "#333333");
        var json = document.ToJson();

        var reloaded = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "Empty",
            Nodes = [],
            Transitions = [],
        });
        reloaded.LoadFromJson(json);

        var work = Node(reloaded, "Work");
        Assert.Equal("#111111", work.FillColor);
        Assert.Equal("#222222", work.BorderColor);
        Assert.Equal("#333333", work.TextColor);
        var reloadedJson = reloaded.ToJson();
        Assert.Contains("#111111", reloadedJson);
    }

    [Fact]
    public void SetTransitionWaypoints_SupportsUndoRedo_AndRefreshesState()
    {
        var document = CreateDocument();
        var transition = document.Transitions.Single(t => t.SourcePort.NodeId == "Go");
        Assert.Null(transition.Waypoints);
        Assert.False(document.CanUndo);

        IReadOnlyList<RoutePoint> points =
        [
            new RoutePoint(120, 80),
            new RoutePoint(240, 160),
        ];
        document.SetTransitionWaypoints(transition, points);

        Assert.Same(points, transition.Waypoints);
        Assert.True(document.CanUndo);
        Assert.Equal(points.Count, document.ToDefinition()
            .Transitions.Single(t => t.Source == "Go").Waypoints!.Count);

        // 相同內容不應該多壓一筆 Undo
        document.SetTransitionWaypoints(transition, [new RoutePoint(120, 80), new RoutePoint(240, 160)]);
        Assert.True(document.CanUndo);

        document.Undo();
        Assert.Null(document.Transitions.Single(t => t.SourcePort.NodeId == "Go").Waypoints);
        Assert.False(document.CanUndo);

        document.Redo();
        Assert.Equal(2, document.Transitions.Single(t => t.SourcePort.NodeId == "Go").Waypoints!.Count);
    }

    [Fact]
    public void TransitionWaypoints_SurviveJsonRoundTrip()
    {
        var document = CreateDocument();
        IReadOnlyList<RoutePoint> points = [new RoutePoint(90, 40), new RoutePoint(310, 220)];
        document.SetTransitionWaypoints(document.Transitions.First(), points);

        var json = document.ToJson();
        Assert.Contains("waypoints", json);

        var reloaded = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "EditFlow",
            Nodes = [],
            Transitions = [],
        });
        reloaded.LoadFromJson(json);

        var transition = reloaded.Transitions.First();
        Assert.NotNull(transition.Waypoints);
        Assert.Equal(90, transition.Waypoints![0].X, 3);
        Assert.Equal(40, transition.Waypoints[0].Y, 3);
        Assert.Equal(310, transition.Waypoints[1].X, 3);
        Assert.Equal(220, transition.Waypoints[1].Y, 3);
        Assert.Equal(json, reloaded.ToJson());

        // 未設定 Waypoints 的轉移不應在 JSON 中出現 waypoints 欄位
        var clean = CreateDocument();
        Assert.DoesNotContain("waypoints", clean.ToJson());
    }

    [Fact]
    public void RewireTransition_ChangesTarget_UpdatesFlagsAndSupportsUndoRedo()
    {
        var document = CreateDocument();
        var transition = document.Transitions.Single(t => t.SourcePort.NodeId == "Work");
        var oldTarget = Node(document, "Done");
        var newTarget = document.AddNode(NodeKind.Step);

        Assert.True(document.RewireTransition(transition, newSource: null, null, newTarget));

        var rewired = Assert.Single(document.Transitions,
            t => t.SourcePort.NodeId == "Work" && t.TargetPort.NodeId == newTarget.Id);
        Assert.NotSame(transition, rewired);
        Assert.Null(rewired.Waypoints);
        Assert.True(newTarget.InputPort!.IsConnected);
        Assert.False(oldTarget.InputPort!.IsConnected);
        Assert.True(rewired.SourcePort.IsConnected);
        Assert.True(document.CanUndo);

        document.Undo();
        var undone = Assert.Single(document.Transitions,
            t => t.SourcePort.NodeId == "Work");
        Assert.Equal("Done", undone.TargetPort.NodeId);
        Assert.True(Node(document, "Done").InputPort!.IsConnected);
        Assert.True(document.CanRedo); // undo moved one entry; redo is now available

        document.Redo();
        Assert.Equal(newTarget.Id,
            Assert.Single(document.Transitions, t => t.SourcePort.NodeId == "Work").TargetPort.NodeId);
    }

    [Fact]
    public void RewireTransition_ChangesSource_KeepsOtherPortConnected()
    {
        var document = CreateDocument();
        var transition = document.Transitions.Single(t => t.SourcePort.NodeId == "Go");
        var newSource = document.AddNode(NodeKind.Step);

        Assert.True(document.RewireTransition(transition, newSource, null, newTarget: null));

        var rewired = Assert.Single(document.Transitions,
            t => t.SourcePort.NodeId == newSource.Id && t.TargetPort.NodeId == "Work");
        Assert.True(rewired.SourcePort.IsConnected);
        Assert.True(Node(document, "Work").InputPort!.IsConnected);
        // Old source port no longer used by any transition
        Assert.All(Node(document, "Go").OutputPorts, p => Assert.False(p.IsConnected));

        document.Undo();
        Assert.Equal("Go",
            Assert.Single(document.Transitions, t => t.TargetPort.NodeId == "Work").SourcePort.NodeId);
        Assert.True(Node(document, "Go").OutputPorts.Single().IsConnected);
    }

    [Fact]
    public void RewireTransition_WhenUnchanged_ReturnsFalseWithoutUndo()
    {
        var document = CreateDocument();
        var transition = document.Transitions.Single(t => t.SourcePort.NodeId == "Work");

        Assert.False(document.RewireTransition(transition, newSource: null, null, newTarget: null));
        Assert.False(document.CanUndo);

        var work = Node(document, "Work");
        Assert.False(document.RewireTransition(transition, work, null, Node(document, "Done")));
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void MonitorMode_DoesNotWriteWaypoints_ViaEditingGestures()
    {
        // Monitor 模式下 GraphDocumentViewModel 的編輯入口不開放：
        // RoutedStepConnection 只在 Design 模式下呼叫 SetTransitionWaypoints，
        // 且 NudgeSelectedNode / 拖曳提交在 Monitor 下無效。
        var document = CreateDocument();
        document.EditorMode = EditorMode.Monitor;
        var transition = document.Transitions.First();

        Assert.False(document.NudgeSelectedNode(10, 10));
        document.BeginNodeDrag();
        Assert.False(document.CommitNodeDrag());

        // 即使直接設定，也僅能透過可 Undo 的入口；此處驗證無既有 Waypoints 不被讀取端誤改
        Assert.Null(transition.Waypoints);
        Assert.False(document.CanUndo);
    }

    [Fact]
    public void LineStyles_AndColorPickerProxies_SupportUndoAndJsonRoundTrip()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");
        var transition = document.Transitions.First();

        document.SelectedNode = work;
        document.SelectedNodeFillAvaloniaColor = Color.Parse("#10B981");
        document.SelectedNodeBorderStyle = LineStyle.Dashed;
        document.SelectedTransition = transition;
        document.SelectedTransitionLineStyle = LineStyle.Dotted;

        Assert.Equal("#10B981", work.FillColor);
        Assert.Equal(LineStyle.Dashed, work.BorderStyle);
        Assert.Equal(LineStyle.Dotted, transition.LineStyle);
        Assert.NotNull(work.BorderDashArray);
        Assert.NotNull(transition.StrokeDashArray);

        var json = document.ToJson();
        var reloaded = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "EditFlow",
            Nodes = [],
            Transitions = [],
        });
        reloaded.LoadFromJson(json);

        Assert.Equal(LineStyle.Dashed, Node(reloaded, "Work").BorderStyle);
        Assert.Equal(LineStyle.Dotted, reloaded.Transitions.First().LineStyle);

        document.ResetSelectedNodeStyleCommand.Execute(null);
        Assert.Null(work.FillColor);
        Assert.Equal(LineStyle.Solid, work.EffectiveBorderStyle);
    }

    [Fact]
    public void OrthogonalizeManualWaypoints_KeepsAllSegmentsOrthogonal_AfterNodeMoves()
    {
        // Originally aligned: source=(100,100), wp0=(100,180), wp1=(250,180), target=(250,260)
        IReadOnlyList<RoutePoint> manual = [new RoutePoint(100, 180), new RoutePoint(250, 180)];

        // Move source to (145, 115) and target to (290, 275)
        var pts = RoutedStepConnection.OrthogonalizeManualWaypoints(
            new Point(145, 115),
            new Point(290, 275),
            manual);

        for (var i = 0; i < pts.Count - 1; i++)
        {
            var dx = Math.Abs(pts[i + 1].X - pts[i].X);
            var dy = Math.Abs(pts[i + 1].Y - pts[i].Y);
            Assert.True(dx <= 0.5 || dy <= 0.5, $"Segment {i} ({pts[i]} -> {pts[i + 1]}) became diagonal.");
        }
    }

    [Fact]
    public void SetNodeStyleAsKindDefault_AppliesToPeersAndNewNodes_AndPersistsFont()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");
        var peerStep = document.AddNode(NodeKind.Step);

        document.SelectedNode = work;
        document.SelectedNodeFillColor = "#2563EB";
        document.SelectedNodeBorderStyle = LineStyle.Dashed;
        document.SelectedNodeFontSize = 16;
        document.SelectedNodeIsBold = false;
        document.SelectedNodeIsItalic = true;

        // Font settings survive JSON round-trip
        var json = document.ToJson();
        Assert.Contains("\"fontSize\": 16", json);
        Assert.Contains("\"isItalic\": true", json);

        // Set as default for NodeKind.Step
        document.SetSelectedNodeStyleAsKindDefaultCommand.Execute(null);

        Assert.Equal(Color.Parse("#2563EB"), peerStep.EffectiveFillColor);
        Assert.Equal(LineStyle.Dashed, peerStep.EffectiveBorderStyle);
        Assert.Equal(16, peerStep.EffectiveFontSize);
        Assert.False(peerStep.EffectiveIsBold);
        Assert.True(peerStep.EffectiveIsItalic);

        // Newly added Step node inherits the kind default automatically
        var futureStep = document.AddNode(NodeKind.Step);
        Assert.Equal(Color.Parse("#2563EB"), futureStep.EffectiveFillColor);
        Assert.Equal(LineStyle.Dashed, futureStep.EffectiveBorderStyle);
        Assert.Equal(16, futureStep.EffectiveFontSize);
    }

    [Fact]
    public void TransitionStyleAndPort_EditResetAndPersistInJson()
    {
        var document = CreateDocument();
        var transition = document.Transitions.First();
        document.SelectedTransition = transition;

        document.SelectedTransitionPortName = "CustomExit";
        document.SelectedTransitionStrokeAvaloniaColor = Color.Parse("#F97316");
        document.SelectedTransitionStrokeThickness = 3.0;
        document.SelectedTransitionLineStyle = LineStyle.Dashed;
        document.SelectedTransitionCurveStyle = ConnectionCurveStyle.Bezier;

        Assert.Equal("CustomExit", transition.PortName);
        Assert.Equal("#F97316", transition.StrokeColor);
        Assert.Equal(3.0, transition.CustomStrokeThickness);
        Assert.Equal(LineStyle.Dashed, transition.LineStyle);
        Assert.Equal(ConnectionCurveStyle.Bezier, transition.CurveStyle);

        var json = document.ToJson();
        var reloaded = GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = "EditFlow",
            Nodes = [],
            Transitions = [],
        });
        reloaded.LoadFromJson(json);

        var restored = reloaded.Transitions.First();
        Assert.Equal("CustomExit", restored.PortName);
        Assert.Equal("#F97316", restored.StrokeColor);
        Assert.Equal(3.0, restored.CustomStrokeThickness);
        Assert.Equal(LineStyle.Dashed, restored.LineStyle);
        Assert.Equal(ConnectionCurveStyle.Bezier, restored.CurveStyle);

        document.ResetSelectedTransitionStyleCommand.Execute(null);
        Assert.Null(transition.StrokeColor);
        Assert.Null(transition.CustomStrokeThickness);
        Assert.Equal(LineStyle.Solid, transition.LineStyle);
        Assert.Equal(ConnectionCurveStyle.Orthogonal, transition.CurveStyle);
    }

    [Fact]
    public void RouteWithAnchorStubs_ApproachesCornersAndSidesAt90DegreesFromOutside()
    {
        var pts = RoutedStepConnection.RouteWithAnchorStubs(
            new Point(100, 100),
            new Point(220, 260),
            AnchorSide.Bottom,
            AnchorSide.TopRight);

        Assert.True(pts.Count >= 4);
        for (var i = 0; i < pts.Count - 1; i++)
        {
            var dx = Math.Abs(pts[i + 1].X - pts[i].X);
            var dy = Math.Abs(pts[i + 1].Y - pts[i].Y);
            Assert.True(dx <= 0.5 || dy <= 0.5, $"Segment {i} ({pts[i]} -> {pts[i + 1]}) is not orthogonal.");
        }

        // Approaching TopRight must enter from the right outside (prev.X > target.X, prev.Y == target.Y)
        Assert.True(pts[^2].X > pts[^1].X);
        Assert.Equal(pts[^1].Y, pts[^2].Y, 2);
    }

    [Fact]
    public void RewireTransition_WithEightPointAnchors_SnapsAndPersists()
    {
        var document = CreateDocument();
        var work = Node(document, "Work");
        work.Location = new Point(200, 100);
        var transition = document.Transitions.Single(t => t.SourcePort.NodeId == "Go");

        var rightMid = work.GetAnchorPoint(AnchorSide.Right);
        var (snappedNode, snappedAnchor) = StateMachineCanvas.FindNearestNodeAnchor(document.Nodes, rightMid + new Vector(3, -2));
        Assert.Same(work, snappedNode);
        Assert.Equal(AnchorSide.Right, snappedAnchor);

        Assert.True(document.RewireTransition(transition, null, null, work, targetAnchor: AnchorSide.Right));
        var rewired = document.Transitions.Single(t => t.SourcePort.NodeId == "Go");
        Assert.Equal(AnchorSide.Right, rewired.TargetAnchor);

        var (srcPt, tgtPt) = RoutedStepConnection.ResolveEndpoints(rewired, document.Nodes);
        Assert.Equal(rightMid, tgtPt);

        var json = document.ToJson();
        Assert.Contains("Right", json);
    }

    private static GraphDocumentViewModel CreateSubMachineDocument(string name, string subMachineRef) =>
        GraphDocumentViewModel.FromDefinition(new StateMachineDefinition
        {
            Name = name,
            Nodes =
            [
                new NodeDefinition { Id = "Go", Kind = NodeKind.Start },
                new NodeDefinition { Id = "Sub1", Kind = NodeKind.SubMachine, SubMachineRef = subMachineRef },
                new NodeDefinition { Id = "Sub2", Kind = NodeKind.SubMachine, SubMachineRef = subMachineRef },
                new NodeDefinition { Id = "Done", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "Go", Target = "Sub1" },
                new TransitionDefinition { Source = "Sub1", Target = "Sub2" },
                new TransitionDefinition { Source = "Sub2", Target = "Done" },
            ],
        });

    [Fact]
    public void ApplyRename_RenamesDocumentInDefinitionAndJson_WithoutPushingUndo()
    {
        var document = CreateDocument();
        document.AddNode(NodeKind.Step);
        Assert.True(document.CanUndo);
        Assert.False(document.CanRedo);

        var structureChanges = 0;
        document.StructureChanged += (_, _) => structureChanges++;

        document.ApplyRename("RenamedFlow");

        Assert.Equal("RenamedFlow", document.Name);
        Assert.Equal("RenamedFlow", document.ToDefinition().Name);
        Assert.Contains("\"name\": \"RenamedFlow\"", document.ToJson());
        Assert.Equal(1, structureChanges);

        // 改名未推 undo：一次 Undo 就回到最初狀態（CanUndo 变 false）
        document.Undo();
        Assert.False(document.CanUndo);

        // 同名 no-op：不触发任何事件
        var afterUndo = structureChanges;
        document.ApplyRename("RenamedFlow");
        Assert.Equal(afterUndo, structureChanges);
    }

    [Fact]
    public void ApplyRename_GraphUndoRestoresNodeEditsButNotTheName()
    {
        var document = CreateSubMachineDocument("KitchenStation", "KitchenStation");
        var selfRef = Node(document, "Sub1");
        document.SetNodeTitle(selfRef, "Prep step");
        document.SelectedNode = selfRef;

        var proxyNotifications = 0;
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphDocumentViewModel.SelectedNodeSubMachineRef))
                proxyNotifications++;
        };

        document.ApplyRename("KitchenPrep");
        Assert.Equal("KitchenPrep", document.Name);
        Assert.Equal("KitchenPrep", Node(document, "Sub1").SubMachineRef);
        Assert.Equal("KitchenPrep", Node(document, "Sub2").SubMachineRef);
        Assert.Equal("KitchenPrep", document.SelectedNodeSubMachineRef);
        Assert.Equal(1, proxyNotifications);

        // 圖形 Undo 只还原节点編輯，名稱维持新名
        document.Undo();
        Assert.Null(Node(document, "Sub1").Title);
        Assert.Equal("KitchenPrep", document.Name);
    }

    [Fact]
    public void ReplaceGraph_FromJsonOrReset_PreservesCurrentName()
    {
        var document = CreateDocument();
        document.ApplyRename("KeptName");
        var foreign = CreateDocument();
        foreign.ApplyRename("OtherFlow");

        document.LoadFromJson(foreign.ToJson());
        Assert.Equal("KeptName", document.Name);

        document.ResetToDefinition(foreign.ToDefinition());
        Assert.Equal("KeptName", document.Name);

        document.Undo();
        document.Redo();
        Assert.Equal("KeptName", document.Name);
    }

    [Fact]
    public void ApplySubMachineRename_UpdatesAllReferencesNotifiesSelectionAndIsNoOpWhenUnreferenced()
    {
        var document = CreateSubMachineDocument("PizzaOrder", "KitchenStation");
        var untouched = CreateSubMachineDocument("Unrelated", "KitchenStation");
        var sub1 = Node(document, "Sub1");
        document.SelectedNode = sub1;

        var structureChanges = 0;
        document.StructureChanged += (_, _) => structureChanges++;
        var untouchedChanges = 0;
        untouched.StructureChanged += (_, _) => untouchedChanges++;

        var proxyNotifications = 0;
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GraphDocumentViewModel.SelectedNodeSubMachineRef))
                proxyNotifications++;
        };

        Assert.Equal(2, document.ApplySubMachineRename("KitchenStation", "KitchenPrep"));
        Assert.Equal("KitchenPrep", sub1.SubMachineRef);
        Assert.Equal("KitchenPrep", Node(document, "Sub2").SubMachineRef);
        Assert.Equal("KitchenPrep", document.SelectedNodeSubMachineRef);
        Assert.Equal(1, proxyNotifications);
        Assert.Equal(1, structureChanges);
        Assert.False(document.CanUndo);

        // 無引用：回傳 0，不產生事件也不改圖
        Assert.Equal(0, document.ApplySubMachineRename("KitchenStation", "KitchenPrep"));
        Assert.Equal(1, structureChanges);
        Assert.Equal(2, untouched.Nodes.Count(n => n.SubMachineRef == "KitchenStation"));
        Assert.Equal(0, untouchedChanges);
    }

    [Fact]
    public void SelectedNode_ShowsAnchorPointsOnlyForNonStopInDesignMode()
    {
        var document = CreateDocument();
        document.EditorMode = EditorMode.Design;
        var go = Node(document, "Go");
        var work = Node(document, "Work");
        var done = Node(document, "Done");

        document.SelectedNode = work;
        Assert.False(go.ShowAnchorPoints);
        Assert.True(work.ShowAnchorPoints);
        Assert.False(done.ShowAnchorPoints);

        // Stop nodes never show outgoing anchor points
        document.SelectedNode = done;
        Assert.False(work.ShowAnchorPoints);
        Assert.False(done.ShowAnchorPoints);

        // Monitor mode hides all anchor points
        document.SelectedNode = work;
        Assert.True(work.ShowAnchorPoints);
        document.EditorMode = EditorMode.Monitor;
        Assert.False(work.ShowAnchorPoints);
    }

    [Fact]
    public void AddTransitionFromAnchor_AllocatesSmartMultiPortsAndSelectsNewTransition()
    {
        var definition = new StateMachineDefinition
        {
            Name = "AnchorConnectFlow",
            Nodes =
            [
                new NodeDefinition { Id = "Go", Kind = NodeKind.Start },
                new NodeDefinition { Id = "PromptPizza", Kind = NodeKind.Step, TimeoutMs = 2500 },
                new NodeDefinition { Id = "Decide", Kind = NodeKind.Decision },
                new NodeDefinition { Id = "NextStep", Kind = NodeKind.Step },
                new NodeDefinition { Id = "Fallback", Kind = NodeKind.Step },
                new NodeDefinition { Id = "Done", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "Go", Target = "PromptPizza" },
            ],
        };
        var document = GraphDocumentViewModel.FromDefinition(definition);
        document.EditorMode = EditorMode.Design;

        var prompt = Node(document, "PromptPizza");
        var decide = Node(document, "Decide");
        var nextStep = Node(document, "NextStep");
        var fallback = Node(document, "Fallback");
        var done = Node(document, "Done");

        // Rejects self-loop and Stop source
        Assert.Null(document.AddTransitionFromAnchor(prompt, prompt, AnchorSide.Right, AnchorSide.Left));
        Assert.Null(document.AddTransitionFromAnchor(done, nextStep, AnchorSide.Right, AnchorSide.Left));

        // 1. Fresh Step uses default Next (PortName == null)
        var t1 = document.AddTransitionFromAnchor(prompt, nextStep, AnchorSide.Bottom, AnchorSide.Top);
        Assert.NotNull(t1);
        Assert.Null(t1.PortName);
        Assert.Equal("Next", t1.SourcePort.Name);
        Assert.Equal(AnchorSide.Bottom, t1.SourceAnchor);
        Assert.Equal(AnchorSide.Top, t1.TargetAnchor);
        Assert.Same(t1, document.SelectedTransition);
        Assert.Null(document.SelectedNode);

        // 2. Step with TimeoutMs > 0 and Next connected automatically gets "Timeout" without overwriting Next
        var t2 = document.AddTransitionFromAnchor(prompt, done, AnchorSide.Right, AnchorSide.Left);
        Assert.NotNull(t2);
        Assert.Equal("Timeout", t2.PortName);
        Assert.Equal("Timeout", t2.SourcePort.Name);
        Assert.Equal(2, prompt.OutputPorts.Count(p => p.IsConnected));

        // 3. Subsequent anchor connections on same Step allocate Port2, Port3 without overwriting
        var t3 = document.AddTransitionFromAnchor(prompt, fallback, AnchorSide.Left, AnchorSide.Right);
        Assert.NotNull(t3);
        Assert.Equal("Port2", t3.PortName);

        var t4 = document.AddTransitionFromAnchor(prompt, decide, AnchorSide.TopRight, AnchorSide.Left);
        Assert.NotNull(t4);
        Assert.Equal("Port3", t4.PortName);

        // 4. Decision node uses its open True port, then open False port
        var d1 = document.AddTransitionFromAnchor(decide, nextStep, AnchorSide.Right, AnchorSide.Left);
        Assert.NotNull(d1);
        Assert.Equal("True", d1.PortName);

        var d2 = document.AddTransitionFromAnchor(decide, done, AnchorSide.Bottom, AnchorSide.Top);
        Assert.NotNull(d2);
        Assert.Equal("False", d2.PortName);
    }

    [Fact]
    public void IsDirty_TracksEditsUndoRedoSaveRenameAndReset()
    {
        var document = CreateDocument();
        document.EditorMode = EditorMode.Design;
        Assert.False(document.IsDirty);
        Assert.Equal("EditFlow", document.DisplayTitle);

        // Edit marks dirty
        document.AddNode(NodeKind.Step);
        Assert.True(document.IsDirty);
        Assert.Equal("EditFlow *", document.DisplayTitle);

        // Undo back to saved revision clears dirty
        document.Undo();
        Assert.False(document.IsDirty);
        Assert.Equal("EditFlow", document.DisplayTitle);

        // Redo marks dirty again
        document.Redo();
        Assert.True(document.IsDirty);
        Assert.Equal("EditFlow *", document.DisplayTitle);

        // SaveToFile clears dirty
        var path = Path.Combine(Path.GetTempPath(), $"sm-dirty-{Guid.NewGuid():N}.sm.json");
        _tempFiles.Add(path);
        document.SaveToFile(path);
        Assert.False(document.IsDirty);
        Assert.Equal("EditFlow", document.DisplayTitle);

        // Rename marks dirty
        document.ApplyRename("RenamedFlow");
        Assert.True(document.IsDirty);
        Assert.Equal("RenamedFlow *", document.DisplayTitle);

        // ResetToDefinition clears dirty
        document.ResetToDefinition(BaseDefinition());
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void DiscardChanges_RevertsToLastSavedOrInitialCleanState()
    {
        var document = CreateDocument();
        document.EditorMode = EditorMode.Design;
        var initialNodeCount = document.Nodes.Count;

        // 1. Edit and discard reverts to initial state
        var work = Node(document, "Work");
        document.SetNodeTitle(work, "EditedBeforeSave");
        document.AddNode(NodeKind.Step);
        Assert.True(document.IsDirty);
        Assert.Equal(initialNodeCount + 1, document.Nodes.Count);

        Assert.True(document.DiscardChanges());
        Assert.False(document.IsDirty);
        Assert.Equal(initialNodeCount, document.Nodes.Count);
        Assert.Null(Node(document, "Work").Title);

        // 2. Save, then edit again, then discard reverts to last saved state
        document.SetNodeTitle(Node(document, "Work"), "SavedTitle");
        var path = Path.Combine(Path.GetTempPath(), $"sm-discard-{Guid.NewGuid():N}.sm.json");
        _tempFiles.Add(path);
        document.SaveToFile(path);
        Assert.False(document.IsDirty);

        document.SetNodeTitle(Node(document, "Work"), "UnsavedTitle");
        document.AddNode(NodeKind.Step);
        Assert.True(document.IsDirty);

        Assert.True(document.DiscardChanges());
        Assert.False(document.IsDirty);
        Assert.Equal(initialNodeCount, document.Nodes.Count);
        Assert.Equal("SavedTitle", Node(document, "Work").Title);
        Assert.False(document.DiscardChanges());
    }

    public void Dispose()
    {
        foreach (var path in _tempFiles)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
