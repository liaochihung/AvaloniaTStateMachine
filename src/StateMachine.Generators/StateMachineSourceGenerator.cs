using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace StateMachine.Generators;

internal sealed record SmFile(
    string Path,
    SourceText SourceText,
    SmMachine? Machine,
    IReadOnlyList<SmParseError> ParseErrors)
{
    public static SmFile Load(AdditionalText file, CancellationToken cancellationToken)
    {
        var sourceText = file.GetText(cancellationToken) ?? SourceText.From(string.Empty, Encoding.UTF8);
        var parsed = SmDocumentParser.Parse(sourceText.ToString());
        return new SmFile(file.Path, sourceText, parsed.Machine, parsed.Errors);
    }
}

[Generator(LanguageNames.CSharp)]
public sealed class StateMachineSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.AdditionalTextsProvider
            .Where(f => f.Path.EndsWith(".sm.json", StringComparison.OrdinalIgnoreCase))
            .Select((f, ct) => SmFile.Load(f, ct));

        var allFiles = candidates.Collect();

        context.RegisterSourceOutput(allFiles, ProduceSources);
    }

    private static void ProduceSources(SourceProductionContext context, ImmutableArray<SmFile> files)
    {
        if (files.IsDefaultOrEmpty)
            return;

        var byName = new Dictionary<string, SmFile>(StringComparer.Ordinal);
        var duplicateNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.Machine is null)
            {
                foreach (var error in file.ParseErrors)
                    Report(context, file, DiagnosticCodes.InvalidJson, error.Message, DiagnosticSeverity.Error, error.Span);
                continue;
            }

            if (byName.ContainsKey(file.Machine.Name))
            {
                duplicateNames.Add(file.Machine.Name);
                Report(context, file, DiagnosticCodes.DuplicateMachineName,
                    $"狀態機名稱 '{file.Machine.Name}' 重複，同一編譯中不可產生兩個同名 MachineBase。",
                    DiagnosticSeverity.Error,
                    file.Machine.NameSpan ?? file.Machine.Span);
                continue;
            }

            byName[file.Machine.Name] = file;
        }

        foreach (var file in files)
        {
            if (file.Machine is null || duplicateNames.Contains(file.Machine.Name))
                continue;

            var resolver = new Func<string, SmMachine?>(name =>
                byName.TryGetValue(name, out var target) ? target.Machine : null);

            var validation = SmValidator.Validate(file.Machine, resolver);
            foreach (var diagnostic in validation.Diagnostics)
            {
                var severity = diagnostic.Severity == SmDiagnosticSeverity.Warning
                    ? DiagnosticSeverity.Warning
                    : DiagnosticSeverity.Error;
                var span = ResolveDiagnosticSpan(file.Machine, diagnostic);
                Report(context, file, diagnostic.Code, diagnostic.Message, severity, span);
            }

            if (!validation.IsValid)
                continue;

            context.AddSource(
                $"{file.Machine.Name}.g.cs",
                SourceText.From(GeneratedCodeEmitter.Emit(file.Machine), Encoding.UTF8));
        }
    }

    private static TextRange ResolveDiagnosticSpan(SmMachine machine, SmDiagnostic diagnostic)
    {
        if (diagnostic.TransitionIndex is int idx && idx >= 0 && idx < machine.Transitions.Count)
            return machine.Transitions[idx].Span;

        if (diagnostic.NodeId is { } nodeId)
        {
            var node = machine.Nodes.FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
            if (node is not null)
                return diagnostic.IsIdentifierError && node.IdSpan is { } idSpan ? idSpan : node.Span;
        }

        if (diagnostic.IsNamespaceError && machine.NamespaceSpan is { } nsSpan)
            return nsSpan;

        if (diagnostic.IsIdentifierError && machine.NameSpan is { } nameSpan)
            return nameSpan;

        return machine.Span;
    }

    private static void Report(
        SourceProductionContext context,
        SmFile file,
        string code,
        string message,
        DiagnosticSeverity severity,
        TextRange span)
    {
        var length = file.SourceText.Length;
        var start = Math.Max(0, Math.Min(span.Start, length));
        var spanLength = Math.Max(0, Math.Min(span.Length, length - start));
        var textSpan = new TextSpan(start, spanLength);
        var lineSpan = file.SourceText.Lines.GetLinePositionSpan(textSpan);

        context.ReportDiagnostic(Diagnostic.Create(
            new DiagnosticDescriptor(code, "StateMachine .sm.json 圖表驗證", message, "StateMachine Generator", severity, isEnabledByDefault: true),
            Location.Create(file.Path, textSpan, lineSpan)));
    }
}