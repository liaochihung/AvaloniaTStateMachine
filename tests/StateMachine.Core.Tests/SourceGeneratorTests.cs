using System.Collections.Immutable;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using StateMachine.Core;
using StateMachine.Generators;
using Xunit;

namespace StateMachine.Core.Tests;

internal sealed class InMemoryAdditionalFile(string path, string content) : AdditionalText
{
    public override string Path { get; } = path;

    public override SourceText GetText(CancellationToken cancellationToken) =>
        SourceText.From(content, Encoding.UTF8);
}

internal static class GeneratorTestHelper
{
    public const string AlphaJson = """
    {
      "name": "Alpha",
      "namespace": "TestMachines",
      "version": 1,
      "nodes": [
        { "id": "start", "kind": "Start", "x": 0, "y": 0 },
        { "id": "prepare", "kind": "Step", "x": 120, "y": 0, "timeoutMs": 5000 },
        { "id": "check", "kind": "Decision", "x": 240, "y": 0 },
        { "id": "gate", "kind": "Link", "x": 240, "y": 120, "linkTarget": "runChild" },
        { "id": "runChild", "kind": "SubMachine", "x": 360, "y": 0, "subMachineRef": "Beta" },
        { "id": "doneEnd", "kind": "Stop", "x": 480, "y": -60, "stopOutcome": "Done" },
        { "id": "failEnd", "kind": "Stop", "x": 480, "y": 60 }
      ],
      "transitions": [
        { "source": "start", "target": "prepare" },
        { "source": "prepare", "target": "check" },
        { "source": "check", "port": "Ok", "target": "gate" },
        { "source": "check", "port": "Fail", "target": "failEnd" },
        { "source": "runChild", "port": "Done", "target": "doneEnd" },
        { "source": "runChild", "port": "Fault", "target": "failEnd" }
      ]
    }
    """;

    public const string BetaJson = """
    {
      "name": "Beta",
      "namespace": "TestMachines",
      "nodes": [
        { "id": "bstart", "kind": "Start" },
        { "id": "bwork", "kind": "Step" },
        { "id": "bdone", "kind": "Stop", "stopOutcome": "Done" }
      ],
      "transitions": [
        { "source": "bstart", "target": "bwork" },
        { "source": "bwork", "target": "bdone" }
      ]
    }
    """;

    public const string FullImplementation = """
    using System.Collections.Generic;
    using StateMachine.Core;

    namespace TestMachines;

    public sealed class AlphaImpl : AlphaMachineBase
    {
        public AlphaImpl() { }

        public List<string> Lifecycle { get; } = new();

        protected override void OnprepareEnter(StepContext context) => Lifecycle.Add("prepare-enter");

        protected override void OnprepareExit(StepContext context) => Lifecycle.Add("prepare-exit");

        protected override StepOutcome OnprepareTick(StepContext context) => StepOutcome.Next;

        protected override string Evaluatecheck(DecisionContext context) => "Ok";

        protected override StateMachineInstance CreaterunChildSubMachine(NodeDefinition node) => new BetaImpl();
    }

    public sealed class BetaImpl : BetaMachineBase
    {
        protected override StepOutcome OnbworkTick(StepContext context) => StepOutcome.Next;
    }
    """;

    public const string MissingTickImplementation = """
    using StateMachine.Core;

    namespace TestMachines;

    public sealed class AlphaImpl : AlphaMachineBase
    {
        public AlphaImpl() { }

        protected override string Evaluatecheck(DecisionContext context) => "Ok";

        protected override StateMachineInstance CreaterunChildSubMachine(NodeDefinition node) => new BetaImpl();
    }

    public sealed class BetaImpl : BetaMachineBase
    {
        protected override StepOutcome OnbworkTick(StepContext context) => StepOutcome.Next;
    }
    """;

    private static IEnumerable<MetadataReference> RuntimeReferences()
    {
        var dir = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var trustedAssemblies = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        return trustedAssemblies
            .Where(path => string.Equals(System.IO.Path.GetDirectoryName(path), dir, StringComparison.OrdinalIgnoreCase))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
    }

    public static CSharpCompilation CreateBaseCompilation(params string[] userSources)
    {
        var references = RuntimeReferences().ToList();
        references.Add(MetadataReference.CreateFromFile(typeof(StateMachineInstance).Assembly.Location));

        return CSharpCompilation.Create(
            "GeneratorTestInput",
            userSources.Select(s => CSharpSyntaxTree.ParseText(s, new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: ["NET"]))).ToArray(),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    public static GeneratorDriverRunResult RunGenerator(
        CSharpCompilation compilation,
        params (string Path, string Content)[] additionalFiles)
    {
        var driver = CSharpGeneratorDriver
            .Create(new[] { (IIncrementalGenerator)new StateMachineSourceGenerator() })
            .AddAdditionalTexts(ImmutableArray.Create(
                additionalFiles
                    .Select(f => (AdditionalText)new InMemoryAdditionalFile(f.Path, f.Content))
                    .ToArray()));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _);
        return driver.GetRunResult();
    }
}

public class SourceGeneratorTests
{
    [Fact]
    public void ValidAllKindsMachine_Generates_Compilable_And_Executable_Code()
    {
        var compilation = GeneratorTestHelper.CreateBaseCompilation(GeneratorTestHelper.FullImplementation);
        var runResult = GeneratorTestHelper.RunGenerator(
            compilation,
            ("Alpha.sm.json", GeneratorTestHelper.AlphaJson),
            ("Beta.sm.json", GeneratorTestHelper.BetaJson));

        Assert.Empty(runResult.Diagnostics);
        Assert.Contains(runResult.GeneratedTrees, t => t.FilePath.EndsWith("Alpha.g.cs", StringComparison.Ordinal));
        Assert.Contains(runResult.GeneratedTrees, t => t.FilePath.EndsWith("Beta.g.cs", StringComparison.Ordinal));

        var updated = compilation.AddSyntaxTrees(runResult.GeneratedTrees);
        var emitDiagnostics = updated.GetDiagnostics();
        Assert.Empty(emitDiagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error));

        using var stream = new MemoryStream();
        var emitResult = updated.Emit(stream);
        Assert.True(emitResult.Success, string.Join("; ", emitResult.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error).Select(d => d.ToString())));

        stream.Position = 0;
        var assembly = AssemblyLoadContext.Default.LoadFromStream(stream);
        var baseType = assembly.GetType("TestMachines.AlphaMachineBase")!;
        Assert.NotNull(baseType);
        Assert.True(typeof(StateMachineInstance).IsAssignableFrom(baseType));

        var definition = (StateMachineDefinition)baseType.GetProperty("Definition")!.GetValue(null)!;
        Assert.Equal("Alpha", definition.Name);
        Assert.Equal("TestMachines", definition.Namespace);
        Assert.Equal(7, definition.Nodes.Count);
        Assert.Equal(6, definition.Transitions.Count);
        Assert.Equal(5000, definition.NodeById("prepare")!.TimeoutMs);
        Assert.Equal("runChild", definition.NodeById("gate")!.LinkTarget);

        var nodesType = baseType.GetNestedType("Nodes")!;
        Assert.Equal("prepare", nodesType.GetField("prepare")!.GetRawConstantValue());
        var portsType = baseType.GetNestedType("runChildPorts")!;
        Assert.Equal("Done", portsType.GetField("Done")!.GetRawConstantValue());
        Assert.Equal("Fault", portsType.GetField("Fault")!.GetRawConstantValue());

        var implType = assembly.GetType("TestMachines.AlphaImpl")!;
        var instance = (StateMachineInstance)Activator.CreateInstance(implType)!;

        Assert.True(instance.Start());
        Assert.Equal("prepare", instance.CurrentNodeId);

        for (var i = 0; i < 20 && instance.State == MachineRunState.Running; i++)
            Assert.True(instance.Tick());

        Assert.Equal(MachineRunState.Completed, instance.State);
        Assert.Equal("Done", instance.FinalOutcome);
        var snapshot = instance.CaptureSnapshot();
        Assert.Null(snapshot.ActiveSubMachine);
        Assert.Contains(snapshot.History, t => t.FromNodeId == "prepare" && t.ToNodeId == "check");
        Assert.Contains(snapshot.History, t => t.FromNodeId == "gate" && t.ToNodeId == "runChild");

        var lifecycle = (IEnumerable<string>)implType.GetProperty("Lifecycle")!.GetValue(instance)!;
        Assert.Equal(new[] { "prepare-enter", "prepare-exit" }, lifecycle);
    }

    [Fact]
    public void MissingStepTick_Implementation_Produces_CS0534()
    {
        var compilation = GeneratorTestHelper.CreateBaseCompilation(GeneratorTestHelper.MissingTickImplementation);
        var runResult = GeneratorTestHelper.RunGenerator(
            compilation,
            ("Alpha.sm.json", GeneratorTestHelper.AlphaJson),
            ("Beta.sm.json", GeneratorTestHelper.BetaJson));

        Assert.Empty(runResult.Diagnostics);

        var updated = compilation.AddSyntaxTrees(runResult.GeneratedTrees);
        var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Contains(errors, d => d.Id == "CS0534");
    }

    [Fact]
    public void MalformedJson_Reports_SMG001()
    {
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(
            compilation,
            ("Broken.sm.json", "{ this is not json"));

        Assert.Contains(runResult.Diagnostics, d => d.Id == "SMG001");
        Assert.Empty(runResult.GeneratedTrees);
    }

    [Fact]
    public void MissingStart_Reports_SMG004()
    {
        var json = """
        {
          "name": "NoStart",
          "nodes": [
            { "id": "work", "kind": "Step" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [ { "source": "work", "target": "end" } ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("NoStart.sm.json", json));

        Assert.Contains(runResult.Diagnostics, d => d.Id == "SMG004");
        Assert.Empty(runResult.GeneratedTrees);
    }

    [Fact]
    public void InvalidCSharpIdentifier_Reports_SMG002()
    {
        var json = """
        {
          "name": "BadId",
          "nodes": [
            { "id": "start", "kind": "Start" },
            { "id": "class", "kind": "Step" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "class" },
            { "source": "class", "target": "end" }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("BadId.sm.json", json));

        Assert.Contains(runResult.Diagnostics, d => d.Id == "SMG002");
        Assert.Empty(runResult.GeneratedTrees);
    }

    [Fact]
    public void CrossFileSubMachineCycle_Reports_SMG009()
    {
        var machA = """
        {
          "name": "MachA",
          "nodes": [
            { "id": "start", "kind": "Start" },
            { "id": "sub", "kind": "SubMachine", "subMachineRef": "MachB" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "sub" },
            { "source": "sub", "target": "end" }
          ]
        }
        """;
        var machB = """
        {
          "name": "MachB",
          "nodes": [
            { "id": "start", "kind": "Start" },
            { "id": "sub", "kind": "SubMachine", "subMachineRef": "MachA" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "sub" },
            { "source": "sub", "target": "end" }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(
            compilation,
            ("MachA.sm.json", machA),
            ("MachB.sm.json", machB));

        Assert.Equal(2, runResult.Diagnostics.Count(d => d.Id == "SMG009"));
        Assert.Empty(runResult.GeneratedTrees);
    }

    [Fact]
    public void DuplicateMachineName_Reports_SMG010()
    {
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(
            compilation,
            ("A/Dup.sm.json", GeneratorTestHelper.BetaJson),
            ("B/Dup.sm.json", GeneratorTestHelper.BetaJson));

        Assert.Contains(runResult.Diagnostics, d => d.Id == "SMG010");
        Assert.Empty(runResult.GeneratedTrees);
    }

    [Fact]
    public void MalformedJson_ReportsSMG001_WithAccurateLineLocation()
    {
        var json = """
        {
          "name": "Broken",
          "nodes": [
            { invalid }
          ],
          "transitions": []
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("Broken.sm.json", json));

        var diag = Assert.Single(runResult.Diagnostics, d => d.Id == "SMG001");
        var line = diag.Location.GetLineSpan().StartLinePosition.Line;
        Assert.True(line >= 3, $"Expected line >= 3, got {line}");
    }

    [Fact]
    public void InvalidNodeId_ReportsSMG002_WithAccurateLineLocation()
    {
        var json = """
        {
          "name": "BadId",
          "nodes": [
            { "id": "start", "kind": "Start" },
            { "id": "class", "kind": "Step" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "class" },
            { "source": "class", "target": "end" }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("BadId.sm.json", json));

        var diag = Assert.Single(runResult.Diagnostics, d => d.Id == "SMG002");
        Assert.Equal(4, diag.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public void UnresolvedSubMachine_ReportsSMG009Warning_AndStillEmitsCode()
    {
        var json = """
        {
          "name": "Host",
          "namespace": "TestMachines",
          "nodes": [
            { "id": "start", "kind": "Start" },
            { "id": "sub", "kind": "SubMachine", "subMachineRef": "ExternalCSharpMachine" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "sub" },
            { "source": "sub", "target": "end" }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("Host.sm.json", json));

        var diag = Assert.Single(runResult.Diagnostics, d => d.Id == "SMG009");
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains(runResult.GeneratedTrees, t => t.FilePath.EndsWith("Host.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void GeneratedConstructor_ForwardsLinkHopLimitAndHistoryCapacity()
    {
        var userSource = """
        using StateMachine.Core;

        namespace TestMachines;

        public sealed class BetaCustomImpl : BetaMachineBase
        {
            public BetaCustomImpl() : base(linkHopLimit: 32, historyCapacity: 1) { }

            protected override StepOutcome OnbworkTick(StepContext context) => StepOutcome.Next;
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation(userSource);
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("Beta.sm.json", GeneratorTestHelper.BetaJson));

        Assert.Empty(runResult.Diagnostics);
        var updated = compilation.AddSyntaxTrees(runResult.GeneratedTrees);
        using var stream = new MemoryStream();
        var emit = updated.Emit(stream);
        Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error).Select(d => d.ToString())));

        stream.Position = 0;
        var alc = new AssemblyLoadContext("BetaCustomTest", isCollectible: true);
        try
        {
            var assembly = alc.LoadFromStream(stream);
            var instance = (StateMachineInstance)Activator.CreateInstance(assembly.GetType("TestMachines.BetaCustomImpl")!)!;

            instance.Start();
            instance.Tick();
            Assert.Equal(MachineRunState.Completed, instance.State);
            var entry = Assert.Single(instance.CaptureSnapshot().History);
            Assert.Equal("bdone", entry.ToNodeId);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void JsonWithDollarSchema_GeneratesCodeWithoutDiagnostics()
    {
        var json = """
        {
          "$schema": "../../schemas/sm-schema.json",
          "name": "SchemaFlow",
          "namespace": "TestMachines",
          "version": 1,
          "nodes": [
            { "id": "start", "kind": "Start" },
            { "id": "work", "kind": "Step" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "work" },
            { "source": "work", "target": "end" }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("SchemaFlow.sm.json", json));

        Assert.Empty(runResult.Diagnostics);
        Assert.Contains(runResult.GeneratedTrees, t => t.FilePath.EndsWith("SchemaFlow.g.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void JsonWithVisualMetadata_PreservesNodeStyleAndTransitionRoutingInGeneratedDefinition()
    {
        var json = """
        {
          "name": "StyledFlow",
          "namespace": "TestMachines",
          "version": 1,
          "nodes": [
            { "id": "start", "kind": "Start", "x": 10, "y": 20 },
            {
              "id": "work",
              "kind": "Step",
              "x": 100,
              "y": 120,
              "fillColor": "#1E293B",
              "borderColor": "#38BDF8",
              "textColor": "#F8FAFC",
              "borderStyle": "Dashed",
              "fontSize": 15,
              "isBold": true,
              "isItalic": true
            },
            { "id": "end", "kind": "Stop", "x": 200, "y": 220 }
          ],
          "transitions": [
            { "source": "start", "target": "work" },
            {
              "source": "work",
              "target": "end",
              "waypoints": [ { "x": 150, "y": 210 }, { "x": 250, "y": 210 } ],
              "lineStyle": "Dotted",
              "curveStyle": "Bezier",
              "strokeColor": "#F59E0B",
              "strokeThickness": 3.5,
              "sourceAnchor": "Right",
              "targetAnchor": "Left"
            }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("StyledFlow.sm.json", json));

        Assert.Empty(runResult.Diagnostics);
        var updated = compilation.AddSyntaxTrees(runResult.GeneratedTrees);
        using var stream = new MemoryStream();
        var emit = updated.Emit(stream);
        Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error).Select(d => d.ToString())));

        stream.Position = 0;
        var alc = new AssemblyLoadContext("StyledFlowTest", isCollectible: true);
        try
        {
            var assembly = alc.LoadFromStream(stream);
            var baseType = assembly.GetType("TestMachines.StyledFlowMachineBase")!;
            var def = (StateMachineDefinition)baseType.GetProperty("Definition")!.GetValue(null)!;

            var work = def.NodeById("work")!;
            Assert.Equal("#1E293B", work.FillColor);
            Assert.Equal("#38BDF8", work.BorderColor);
            Assert.Equal("#F8FAFC", work.TextColor);
            Assert.Equal(LineStyle.Dashed, work.BorderStyle);
            Assert.Equal(15, work.FontSize);
            Assert.True(work.IsBold);
            Assert.True(work.IsItalic);

            var edge = def.Transitions.Single(t => t.Source == "work" && t.Target == "end");
            Assert.NotNull(edge.Waypoints);
            Assert.Equal(2, edge.Waypoints!.Count);
            Assert.Equal(new RoutePoint(150, 210), edge.Waypoints[0]);
            Assert.Equal(new RoutePoint(250, 210), edge.Waypoints[1]);
            Assert.Equal(LineStyle.Dotted, edge.LineStyle);
            Assert.Equal(ConnectionCurveStyle.Bezier, edge.CurveStyle);
            Assert.Equal("#F59E0B", edge.StrokeColor);
            Assert.Equal(3.5, edge.StrokeThickness);
            Assert.Equal(AnchorSide.Right, edge.SourceAnchor);
            Assert.Equal(AnchorSide.Left, edge.TargetAnchor);
        }
        finally
        {
            alc.Unload();
        }
    }

    [Fact]
    public void DeeplyNestedJson_ReportsSMG001_WithoutStackOverflow()
    {
        var deeplyNested = new string('[', 100) + new string(']', 100);
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("Deep.sm.json", deeplyNested));

        Assert.Contains(runResult.Diagnostics, d => d.Id == "SMG001");
        Assert.Empty(runResult.GeneratedTrees);
    }

    [Fact]
    public void LineSeparatorCharsAndOverflowNumber_EmitValidCompilableCSharp()
    {
        var json = """
        {
          "name": "SafeEmit",
          "namespace": "TestMachines",
          "nodes": [
            { "id": "start", "kind": "Start", "x": 1e309 },
            { "id": "work", "kind": "Step", "title": "Line1\u2028Line2\u2029End" },
            { "id": "end", "kind": "Stop" }
          ],
          "transitions": [
            { "source": "start", "target": "work" },
            { "source": "work", "target": "end" }
          ]
        }
        """;
        var compilation = GeneratorTestHelper.CreateBaseCompilation();
        var runResult = GeneratorTestHelper.RunGenerator(compilation, ("SafeEmit.sm.json", json));

        Assert.Empty(runResult.Diagnostics);
        var tree = Assert.Single(runResult.GeneratedTrees);
        var code = tree.GetText().ToString();
        Assert.DoesNotContain("\u2028", code, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2029", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", code, StringComparison.Ordinal);

        var updated = compilation.AddSyntaxTrees(runResult.GeneratedTrees);
        using var stream = new MemoryStream();
        var emit = updated.Emit(stream);
        Assert.True(emit.Success, string.Join("; ", emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Error).Select(d => d.ToString())));
    }
}