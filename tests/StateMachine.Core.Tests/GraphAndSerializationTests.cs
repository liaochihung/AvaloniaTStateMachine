using StateMachine.Core;
using Xunit;

namespace StateMachine.Core.Tests;

internal static class Fixture
{
    public static StateMachineDefinition AllKindsMachine() => new()
    {
        Name = "Demo",
        Namespace = "Demo.Space",
        Nodes =
        [
            new NodeDefinition { Id = "start", Kind = NodeKind.Start, X = 0, Y = 0 },
            new NodeDefinition { Id = "work", Kind = NodeKind.Step, X = 120, Y = 40, Title = "工作站", TimeoutMs = 5000 },
            new NodeDefinition { Id = "judge", Kind = NodeKind.Decision, X = 240, Y = 40 },
            new NodeDefinition { Id = "child", Kind = NodeKind.SubMachine, X = 360, Y = 0, SubMachineRef = "Child" },
            new NodeDefinition { Id = "loop", Kind = NodeKind.Link, X = 360, Y = 120, LinkTarget = "work" },
            new NodeDefinition { Id = "done", Kind = NodeKind.Stop, X = 480, Y = 40, StopOutcome = "Done" },
        ],
        Transitions =
        [
            new TransitionDefinition { Source = "start", Target = "work" },
            new TransitionDefinition { Source = "work", Target = "judge" },
            new TransitionDefinition { Source = "judge", Port = "True", Target = "child" },
            new TransitionDefinition { Source = "judge", Port = "False", Target = "done" },
            new TransitionDefinition { Source = "child", Port = "Pass", Target = "loop" },
            new TransitionDefinition { Source = "child", Target = "done" },
        ],
    };

    public static StateMachineDefinition MinimalMachine() => new()
    {
        Name = "Minimal",
        Nodes =
        [
            new NodeDefinition { Id = "start", Kind = NodeKind.Start },
            new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
        ],
        Transitions = [new TransitionDefinition { Source = "start", Target = "stop" }],
    };

    public static StateMachineDefinition With(string id, NodeKind kind, string? subRef = null, string? linkTarget = null, int? timeoutMs = null)
    {
        var minimal = MinimalMachine();
        return minimal with
        {
            Nodes = [.. minimal.Nodes, new NodeDefinition { Id = id, Kind = kind, SubMachineRef = subRef, LinkTarget = linkTarget, TimeoutMs = timeoutMs }],
        };
    }
}

public class JsonSerializerTests
{
    [Fact]
    public void RoundTrip_Preserves_All_Fields()
    {
        var original = Fixture.AllKindsMachine();

        var json = StateMachineJsonSerializer.Serialize(original);
        var result = StateMachineJsonSerializer.Deserialize(json);

        Assert.True(result.Success);
        Assert.Equal(json, StateMachineJsonSerializer.Serialize(result.Definition!));
    }

    [Fact]
    public void RoundTrip_Preserves_Nullable_Fields_As_Absent()
    {
        var original = Fixture.MinimalMachine();

        var json = StateMachineJsonSerializer.Serialize(original);
        Assert.DoesNotContain("timeoutMs", json, StringComparison.Ordinal);

        var result = StateMachineJsonSerializer.Deserialize(json);

        Assert.True(result.Success);
        Assert.Null(result.Definition!.Nodes[0].TimeoutMs);
        Assert.Null(result.Definition.Nodes[0].SubMachineRef);
        Assert.Null(result.Definition.Transitions[0].Port);
        Assert.Equal(1, result.Definition.Version);
    }

    [Fact]
    public void RoundTrip_Preserves_Title_StopOutcome_Namespace()
    {
        var json = StateMachineJsonSerializer.Serialize(Fixture.AllKindsMachine());
        var result = StateMachineJsonSerializer.Deserialize(json);

        Assert.True(result.Success);
        var def = result.Definition!;
        Assert.Equal("Demo.Space", def.Namespace);
        Assert.Equal("工作站", def.Nodes.Single(n => n.Id == "work").Title);
        Assert.Equal("Done", def.Nodes.Single(n => n.Id == "done").StopOutcome);
    }

    [Fact]
    public void Deserialize_MalformedJson_ReturnsDiagnostic_WithoutThrowing()
    {
        var result = StateMachineJsonSerializer.Deserialize("{ not valid json !!");

        Assert.False(result.Success);
        Assert.Null(result.Definition);
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidJson);
    }

    [Fact]
    public void Deserialize_EmptyString_ReturnsDiagnostic()
    {
        var result = StateMachineJsonSerializer.Deserialize("");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidJson);
    }

    [Fact]
    public void Deserialize_MissingRequiredFields_ReturnsDiagnostic()
    {
        var result = StateMachineJsonSerializer.Deserialize("""{"name":"x"}""");

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidJson);
    }
}

public class GraphValidatorTests
{
    [Fact]
    public void ValidGraph_HasNoDiagnostics()
    {
        var result = GraphValidator.Validate(Fixture.AllKindsMachine());

        Assert.True(result.IsValid);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void MissingStart_ReportsMissingStart()
    {
        var def = Fixture.MinimalMachine() with
        {
            Nodes = [new NodeDefinition { Id = "stop", Kind = NodeKind.Stop }],
            Transitions = [],
        };

        var result = GraphValidator.Validate(def);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.MissingStart);
    }

    [Fact]
    public void TwoStarts_ReportsDuplicateStart()
    {
        var def = Fixture.MinimalMachine() with
        {
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "start2", Kind = NodeKind.Start },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions = [new TransitionDefinition { Source = "start", Target = "stop" }],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.DuplicateStart);
    }

    [Fact]
    public void MissingStop_ReportsMissingStop()
    {
        var def = Fixture.MinimalMachine() with
        {
            Nodes = [new NodeDefinition { Id = "start", Kind = NodeKind.Start }],
            Transitions = [],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.MissingStop);
    }

    [Fact]
    public void UnknownTransitionTarget_ReportsDiagnostic()
    {
        var def = Fixture.MinimalMachine() with
        {
            Transitions = [new TransitionDefinition { Source = "start", Target = "ghost" }],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.UnknownTransitionTarget);
    }

    [Fact]
    public void OrphanLink_ReportsOrphanAndMissingTarget()
    {
        var def = Fixture.With("loop", NodeKind.Link);

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.OrphanLink && d.NodeId == "loop");
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.LinkMissingTarget && d.NodeId == "loop");
    }

    [Fact]
    public void LinkWithUnknownTarget_ReportsDiagnostic()
    {
        var def = Fixture.MinimalMachine() with
        {
            Nodes =
            [
                .. Fixture.MinimalMachine().Nodes,
                new NodeDefinition { Id = "mid", Kind = NodeKind.Step },
                new NodeDefinition { Id = "loop", Kind = NodeKind.Link, LinkTarget = "ghost" },
            ],
            Transitions =
            [
                .. Fixture.MinimalMachine().Transitions,
                new TransitionDefinition { Source = "mid", Target = "loop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.LinkUnknownTarget);
    }

    [Fact]
    public void DecisionWithOneExit_ReportsInsufficientExits()
    {
        var def = Fixture.With("judge", NodeKind.Decision) with
        {
            Transitions =
            [
                .. Fixture.With("judge", NodeKind.Decision).Transitions,
                new TransitionDefinition { Source = "judge", Port = "Only", Target = "stop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.DecisionInsufficientExits);
    }

    [Fact]
    public void DuplicatePorts_ReportsDiagnostic()
    {
        var def = Fixture.MinimalMachine() with
        {
            Nodes = [.. Fixture.MinimalMachine().Nodes, new NodeDefinition { Id = "judge", Kind = NodeKind.Decision }],
            Transitions =
            [
                .. Fixture.MinimalMachine().Transitions,
                new TransitionDefinition { Source = "judge", Port = "A", Target = "stop" },
                new TransitionDefinition { Source = "judge", Port = "A", Target = "stop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.DuplicatePort);
    }

    [Fact]
    public void DuplicatePorts_NullPortNormalizedToNext_ConflictsWithExplicitNext()
    {
        var def = Fixture.MinimalMachine() with
        {
            Nodes = [.. Fixture.MinimalMachine().Nodes, new NodeDefinition { Id = "judge", Kind = NodeKind.Decision }],
            Transitions =
            [
                new TransitionDefinition { Source = "judge", Port = null, Target = "stop" },
                new TransitionDefinition { Source = "judge", Port = "Next", Target = "stop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.DuplicatePort);
    }

    [Fact]
    public void InvalidIdentifier_NodeIdAndName_ReportsDiagnostics()
    {
        var def = Fixture.MinimalMachine() with
        {
            Name = "bad-name",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "1bad", Kind = NodeKind.Step },
                new NodeDefinition { Id = "class", Kind = NodeKind.Step },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions = [new TransitionDefinition { Source = "start", Target = "stop" }],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidNodeId && d.NodeId == "1bad");
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidNodeId && d.NodeId == "class");
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidNodeId && d.NodeId is null);
    }

    [Fact]
    public void StartWithZeroExits_ReportsStartMissingExit()
    {
        var def = Fixture.MinimalMachine() with { Transitions = [] };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.StartMissingExit);
    }

    [Fact]
    public void StartWithTwoExits_ReportsStartMultipleExits()
    {
        var def = Fixture.MinimalMachine() with
        {
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "stop" },
                new TransitionDefinition { Source = "start", Target = "stop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.StartMultipleExits);
    }

    [Fact]
    public void LinkWithOutgoingTransition_ReportsLinkHasOutgoing()
    {
        var minimal = Fixture.MinimalMachine();
        var def = minimal with
        {
            Nodes = [.. minimal.Nodes, new NodeDefinition { Id = "loop", Kind = NodeKind.Link, LinkTarget = "stop" }],
            Transitions =
            [
                .. minimal.Transitions,
                new TransitionDefinition { Source = "start", Target = "loop" },
                new TransitionDefinition { Source = "loop", Target = "stop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.LinkHasOutgoing);
    }

    [Fact]
    public void NonPositiveTimeout_ReportsInvalidTimeout()
    {
        var minimal = Fixture.MinimalMachine();
        var def = minimal with
        {
            Nodes = [.. minimal.Nodes, new NodeDefinition { Id = "work", Kind = NodeKind.Step, TimeoutMs = 0 }],
            Transitions =
            [
                .. minimal.Transitions,
                new TransitionDefinition { Source = "work", Target = "stop" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidTimeout);
    }

    [Fact]
    public void SelfReferencingSubMachine_WithoutResolver_ReportsCycle()
    {
        var def = Fixture.With("child", NodeKind.SubMachine, subRef: "Minimal");

        var result = GraphValidator.Validate(def);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.SubMachineCycle);
    }

    [Fact]
    public void SelfReferencingSubMachine_ReportsCycle()
    {
        var registry = new Dictionary<string, StateMachineDefinition>
        {
            ["A"] = Fixture.With("child", NodeKind.SubMachine, subRef: "A"),
        };
        var resolver = new DictResolver(registry);

        var result = GraphValidator.Validate(registry["A"], resolver);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.SubMachineCycle);
    }

    [Fact]
    public void IndirectSubMachineCycle_ReportsCycle()
    {
        var registry = new Dictionary<string, StateMachineDefinition>
        {
            ["A"] = Fixture.With("child", NodeKind.SubMachine, subRef: "B"),
            ["B"] = Fixture.With("child", NodeKind.SubMachine, subRef: "A"),
        };
        var resolver = new DictResolver(registry);

        var result = GraphValidator.Validate(registry["A"], resolver);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.SubMachineCycle);
    }

    [Fact]
    public void NonCyclicSubMachineChain_IsValid()
    {
        var registry = new Dictionary<string, StateMachineDefinition>
        {
            ["A"] = Fixture.With("child", NodeKind.SubMachine, subRef: "B"),
            ["B"] = Fixture.MinimalMachine(),
        };
        var resolver = new DictResolver(registry);

        var result = GraphValidator.Validate(registry["A"], resolver);

        Assert.True(result.IsValid, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void UnresolvedSubMachineRef_ReportsUnresolved()
    {
        var def = Fixture.With("child", NodeKind.SubMachine, subRef: "Ghost");
        var resolver = new DictResolver(new Dictionary<string, StateMachineDefinition>());

        var result = GraphValidator.Validate(def, resolver);

        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.UnresolvedSubMachine);
    }

    [Fact]
    public void UnreachableNode_ReportsWarning_AndKeepsIsValidTrue()
    {
        var minimal = Fixture.MinimalMachine();
        var def = minimal with
        {
            Nodes = [.. minimal.Nodes, new NodeDefinition { Id = "orphan", Kind = NodeKind.Step }],
            Transitions = [.. minimal.Transitions, new TransitionDefinition { Source = "orphan", Target = "stop" }],
        };

        var result = GraphValidator.Validate(def);

        Assert.True(result.IsValid);
        Assert.True(result.HasWarnings);
        Assert.Contains(result.Diagnostics, d =>
            d.Issue == GraphIssue.UnreachableNode
            && d.Severity == GraphDiagnosticSeverity.Warning
            && d.NodeId == "orphan");
    }

    [Fact]
    public void DeadEndStep_ReportsWarning_AndKeepsIsValidTrue()
    {
        var def = new StateMachineDefinition
        {
            Name = "DeadEndFlow",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "branch", Kind = NodeKind.Decision },
                new NodeDefinition { Id = "deadEnd", Kind = NodeKind.Step },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "branch" },
                new TransitionDefinition { Source = "branch", Port = "A", Target = "stop" },
                new TransitionDefinition { Source = "branch", Port = "B", Target = "deadEnd" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.True(result.IsValid);
        Assert.True(result.HasWarnings);
        Assert.Contains(result.Diagnostics, d =>
            d.Issue == GraphIssue.DeadEndNode
            && d.Severity == GraphDiagnosticSeverity.Warning
            && d.NodeId == "deadEnd");
    }

    [Fact]
    public void LinkCycle_ReportsWarning_AndKeepsIsValidTrue()
    {
        var def = new StateMachineDefinition
        {
            Name = "LinkCycleFlow",
            Nodes =
            [
                new NodeDefinition { Id = "start", Kind = NodeKind.Start },
                new NodeDefinition { Id = "linkA", Kind = NodeKind.Link, LinkTarget = "linkB" },
                new NodeDefinition { Id = "linkB", Kind = NodeKind.Link, LinkTarget = "linkA" },
                new NodeDefinition { Id = "stop", Kind = NodeKind.Stop },
            ],
            Transitions =
            [
                new TransitionDefinition { Source = "start", Target = "linkA" },
            ],
        };

        var result = GraphValidator.Validate(def);

        Assert.True(result.IsValid);
        Assert.True(result.HasWarnings);
        Assert.Contains(result.Diagnostics, d =>
            d.Issue == GraphIssue.LinkCycle
            && d.Severity == GraphDiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("""{"name":null,"nodes":[],"transitions":[]}""")]
    [InlineData("""{"name":"M","nodes":null,"transitions":[]}""")]
    [InlineData("""{"name":"M","nodes":[],"transitions":null}""")]
    [InlineData("""{"name":"M","nodes":[null],"transitions":[]}""")]
    [InlineData("""{"name":"M","nodes":[],"transitions":[null]}""")]
    public void Deserialize_NullRequiredCollectionsOrElements_ReturnsInvalidJson(string json)
    {
        var result = StateMachineJsonSerializer.Deserialize(json);

        Assert.False(result.Success);
        Assert.Null(result.Definition);
        Assert.Contains(result.Diagnostics, d => d.Issue == GraphIssue.InvalidJson);
    }

    private sealed class DictResolver(Dictionary<string, StateMachineDefinition> map) : ISubMachineResolver
    {
        public StateMachineDefinition? Resolve(string name) =>
            map.TryGetValue(name, out var def) ? def : null;
    }
}

public class SmSchemaTests
{
    [Fact]
    public void Schema_Covers_All_NodeKinds_And_Serialized_Properties()
    {
        var repoRoot = FindRepoRoot();
        var schemaJson = File.ReadAllText(Path.Combine(repoRoot, "schemas", "sm-schema.json"));
        using var schemaDoc = System.Text.Json.JsonDocument.Parse(schemaJson);
        var root = schemaDoc.RootElement;

        var defs = root.GetProperty("$defs");
        var nodeDef = defs.GetProperty("node");
        var transitionDef = defs.GetProperty("transition");

        var schemaKinds = nodeDef
            .GetProperty("properties")
            .GetProperty("kind")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToArray();
        Assert.Equal(Enum.GetNames<NodeKind>(), schemaKinds);

        var rootProps = root.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var nodeProps = nodeDef.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var transitionProps = transitionDef.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("$schema", rootProps);

        var sampleJson = StateMachineJsonSerializer.Serialize(Fixture.AllKindsMachine());
        using var sampleDoc = System.Text.Json.JsonDocument.Parse(sampleJson);
        foreach (var prop in sampleDoc.RootElement.EnumerateObject())
            Assert.Contains(prop.Name, rootProps);

        foreach (var node in sampleDoc.RootElement.GetProperty("nodes").EnumerateArray())
        {
            foreach (var prop in node.EnumerateObject())
                Assert.Contains(prop.Name, nodeProps);
        }

        foreach (var transition in sampleDoc.RootElement.GetProperty("transitions").EnumerateArray())
        {
            foreach (var prop in transition.EnumerateObject())
                Assert.Contains(prop.Name, transitionProps);
        }
    }

    [Fact]
    public void SampleMachineFiles_Deserialize_And_Validate_Cleanly()
    {
        var repoRoot = FindRepoRoot();
        var samplesDir = Path.Combine(repoRoot, "samples");
        Assert.True(Directory.Exists(samplesDir), $"找不到 samples 目錄：{samplesDir}");

        // 掃描 samples/*/Machines，自動涵蓋所有範例應用。
        var machinesDirs = Directory
            .GetDirectories(samplesDir)
            .Select(d => Path.Combine(d, "Machines"))
            .Where(Directory.Exists)
            .ToArray();
        Assert.NotEmpty(machinesDirs);

        foreach (var machinesDir in machinesDirs)
        {
            var files = Directory.GetFiles(machinesDir, "*.sm.json");
            Assert.NotEmpty(files);

            // 每個 sample 各自建立獨立 Resolver，避免未來跨 sample 的機台名稱衝突。
            var definitions = new Dictionary<string, StateMachineDefinition>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                var result = StateMachineJsonSerializer.Deserialize(File.ReadAllText(file));
                Assert.True(result.Success, $"Failed to deserialize {file}: {string.Join("; ", result.Diagnostics.Select(d => d.Message))}");
                definitions[result.Definition!.Name] = result.Definition;
            }

            var resolver = new Resolver(definitions);
            foreach (var def in definitions.Values)
            {
                var validation = GraphValidator.Validate(def, resolver);
                Assert.True(validation.IsValid, $"Validation failed for {def.Name}: {string.Join("; ", validation.Diagnostics.Select(d => d.Message))}");
            }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AvaloniaTStateMachine.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("無法定位 AvaloniaTStateMachine.slnx 所在根目錄。");
    }

    private sealed class Resolver(Dictionary<string, StateMachineDefinition> map) : ISubMachineResolver
    {
        public StateMachineDefinition? Resolve(string name) =>
            map.TryGetValue(name, out var def) ? def : null;
    }
}