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
    SmMachine? Machine,
    IReadOnlyList<string> ParseErrors)
{
    public static SmFile Load(AdditionalText file, CancellationToken cancellationToken)
    {
        var text = file.GetText(cancellationToken)?.ToString() ?? string.Empty;
        var parsed = SmDocumentParser.Parse(text);
        return new SmFile(file.Path, parsed.Machine, parsed.Errors);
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
                    Report(context, file.Path, DiagnosticCodes.InvalidJson, error);
                continue;
            }

            if (byName.ContainsKey(file.Machine.Name))
            {
                duplicateNames.Add(file.Machine.Name);
                Report(context, file.Path, DiagnosticCodes.DuplicateMachineName,
                    $"狀態機名稱 '{file.Machine.Name}' 重複，同一編譯中不可產生兩個同名 MachineBase。");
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
            if (!validation.IsValid)
            {
                foreach (var diagnostic in validation.Diagnostics)
                    Report(context, file.Path, diagnostic.Code, diagnostic.Message);
                continue;
            }

            context.AddSource(
                $"{file.Machine.Name}.g.cs",
                SourceText.From(GeneratedCodeEmitter.Emit(file.Machine), Encoding.UTF8));
        }
    }

    private static void Report(SourceProductionContext context, string path, string code, string message) =>
        context.ReportDiagnostic(Diagnostic.Create(
            new DiagnosticDescriptor(code, "StateMachine .sm.json 圖表驗證失敗", message, "StateMachine Generator", DiagnosticSeverity.Error, isEnabledByDefault: true),
            Location.Create(path, TextSpan.FromBounds(0, 0), default)));
}