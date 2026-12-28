using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Tralys.Tasks.Analyzers;

namespace Tralys.Tasks.Tests;

public class PooledAsyncAnalyzerTests
{
    [Test]
    public async Task An_unmarked_async_ValueTask_method_is_reported()
    {
        var reported = await Analyze(
            """
            public static async ValueTask Run() => await Task.Yield();

            [NotPooled]
            public static async ValueTask Cold() => await Task.Yield();
            """
        );

        await Assert.That(reported).IsEquivalentTo(["TTSK0001"]);
    }

    [Test]
    public async Task An_unmarked_async_ValueTask_lambda_is_reported()
    {
        var reported = await Analyze(
            "public static Func<ValueTask> Make() => async ValueTask () => await Task.Yield();"
        );

        await Assert.That(reported).IsEquivalentTo(["TTSK0002"]);
    }

    private static async Task<IEnumerable<string>> Analyze(string members)
    {
        var loaded = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
        var compilation = CSharpCompilation.Create(
            "Sample",
            [
                CSharpSyntaxTree.ParseText(
                    $$"""
                    using System;
                    using System.Threading.Tasks;
                    using Tralys.Tasks;

                    public static class Calls
                    {
                        {{members}}
                    }
                    """
                ),
            ],
            loaded
                .Split(Path.PathSeparator)
                .Select(static path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        var diagnostics = await compilation
            .WithAnalyzers([new PooledAsyncAnalyzer()])
            .GetAllDiagnosticsAsync();
        return diagnostics
            .Where(static each => each.Severity == DiagnosticSeverity.Error)
            .Select(static each => each.Id);
    }
}
