using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Tralys.Tasks.Tests;

public class LoopThreadBansTests
{
    [Test]
    public async Task Every_wait_of_a_task_is_banned_and_every_ban_names_something()
    {
        var bans = File.ReadLines(
                Path.Combine(AppContext.BaseDirectory, "BannedSymbols.LoopThread.txt")
            )
            .Select(static line => line.Split(';')[0])
            .ToList();
        var loaded = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
        var runtime = CSharpCompilation.Create(
            "Runtime",
            references: loaded
                .Split(Path.PathSeparator)
                .Select(static path => MetadataReference.CreateFromFile(path))
        );

        var waits = (
            runtime.GetTypeByMetadataName("System.Threading.Tasks.Task")?.GetMembers() ?? []
        )
            .Where(static member =>
                member.DeclaredAccessibility == Accessibility.Public
                && member.Name is nameof(Task.Wait) or nameof(Task.WaitAll) or nameof(Task.WaitAny)
            )
            .Select(static member => member.GetDocumentationCommentId());
        var named = bans.Where(ban =>
            DocumentationCommentId.GetFirstSymbolForDeclarationId(ban, runtime) is not null
        );

        await Assert.That(waits.Except(bans)).IsEmpty();
        await Assert.That(bans.Except(named)).IsEmpty();
    }
}
