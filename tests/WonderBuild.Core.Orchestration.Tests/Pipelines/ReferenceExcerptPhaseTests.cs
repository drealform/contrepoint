using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class ReferenceExcerptPhaseTests
{
    private static readonly string[] Roots = { "c:/ws" };

    [Fact]
    public async Task FetchAsync_DropsHydratedFiles_AndKeepsOutOfScopeOnesMarkedAfterTheOthers()
    {
        ReferenceExcerptsRequest? sent = null;
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (request, _) =>
            {
                sent = request;
                return Task.FromResult(new ReferenceExcerptsPayload(
                    new[]
                    {
                        Excerpt("c:/ws/src/Godot/View.cs", "View.Render"),
                        Excerpt("c:/ws/src/Staging/Coordinator.cs", "Coordinator.Stage"),
                        Excerpt("c:/ws/src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter")
                    },
                    new[] { "Missing.Member" }));
            }
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { "SourceCodeFormatter.NormalizeMethodHeaderIndentation", " ", "SourceCodeFormatter.NormalizeMethodHeaderIndentation" },
            new[] { @"c:\ws\src\Core\SourceCodeFormatter.cs" },
            new[] { "src/Staging/**", "src/Core/**" },
            Roots,
            CancellationToken.None);

        Assert.Equal(new[] { "SourceCodeFormatter.NormalizeMethodHeaderIndentation" }, sent!.Symbols);
        Assert.Equal(ReferenceExcerptPhase.ContextLines, sent.ContextLines);
        Assert.Contains("=== USAGE EXCERPTS", result.Context);
        Assert.Contains("[File: src/Staging/Coordinator.cs | lines 10-16 | in Coordinator.Stage | uses SourceCodeFormatter.NormalizeMethodHeaderIndentation]", result.Context);
        Assert.DoesNotContain("SourceCodeFormatter.cs |", result.Context); // hydrated already
        // A caller outside the scope still breaks the build: kept, marked, after the in-scope ones.
        Assert.Contains("[File: src/Godot/View.cs | lines 10-16 | in View.Render | uses SourceCodeFormatter.NormalizeMethodHeaderIndentation | outside the scope]", result.Context);
        Assert.True(result.Context.IndexOf("Coordinator.cs", StringComparison.Ordinal) < result.Context.IndexOf("View.cs", StringComparison.Ordinal));
        Assert.Contains("2 excerpt(s) (1 outside the scope, marked)", result.LogMessage);
        Assert.Contains("Missing.Member", result.LogMessage); // unresolved symbols are reported
    }

    [Fact]
    public async Task FetchAsync_ReportsFilesTheEditorSkipped_InTheLogOnly()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                new[] { Excerpt("c:/ws/src/Staging/Coordinator.cs", "Coordinator.Stage") },
                Array.Empty<string>(),
                new[] { "c:/ws/src/Old/Deleted.cs" }))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { "SourceCodeFormatter.Format" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Contains("skipped (no longer exist): src/Old/Deleted.cs", result.LogMessage);
        Assert.DoesNotContain("Deleted.cs", result.Context); // a deleted file holds nothing to update: not in the prompt
        Assert.Contains("Coordinator.cs", result.Context);
    }

    [Fact]
    public async Task FetchAsync_ReturnsEveryUsageOfASuccessfulLookup_AndNoLookupWhenItFailed()
    {
        var all = new[]
        {
            Excerpt("c:/ws/src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter"), // hydrated: out of the prompt, still a usage
            Excerpt("c:/ws/tests/FormatterTests.cs", "FormatterTests.Run"),
        };
        var ok = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(all, Array.Empty<string>()))
        };

        var result = await new ReferenceExcerptPhase(ok).FetchAsync(
            new[] { "SourceCodeFormatter.Format" }, new[] { "c:/ws/src/Core/SourceCodeFormatter.cs" }, null, Roots, CancellationToken.None);

        Assert.Equal(new[] { "SourceCodeFormatter.Format" }, result.Lookup!.Symbols);
        Assert.Equal(all, result.Lookup.Excerpts);

        var failing = new FakeEditorPeripheral { GetReferenceExcerptsHandler = (_, _) => throw new IOException("pipe closed") };
        var failed = await new ReferenceExcerptPhase(failing).FetchAsync(
            new[] { "SourceCodeFormatter.Format" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Null(failed.Lookup); // the symbol counts as not looked up, so the check after the plan asks again
        Assert.Contains("Skipped: pipe closed", failed.LogMessage);
    }

    [Fact]
    public async Task FetchAsync_SkipsTheLookup_WhenNoUsageSymbolsWereRequested()
    {
        bool called = false;
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => { called = true; throw new InvalidOperationException("unexpected"); }
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(Array.Empty<string>(), Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.False(called);
        Assert.Equal(string.Empty, result.Context);
        Assert.Null(result.LogMessage);
    }

    [Fact]
    public async Task FetchAsync_ContinuesWithoutExcerpts_AndReportsWhy_WhenTheEditorFails()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => throw new InvalidOperationException("Hands could not resolve references: timeout.")
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(new[] { "A.B" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Equal(string.Empty, result.Context);
        Assert.Contains("Hands could not resolve references: timeout.", result.LogMessage); // the editor's reason is reported
    }

    [Fact]
    public void FileRequisitionSchema_ReadsOptionalUsageSymbols()
    {
        var withUsages = JsonSerializer.Deserialize(
            """{"intent":"rename","required_files":["src/A.cs"],"usage_symbols":["A.Run"]}""",
            OrchestrationJsonContext.Default.FileRequisitionSchema);
        var without = JsonSerializer.Deserialize(
            """{"intent":"add","required_files":["src/A.cs"]}""",
            OrchestrationJsonContext.Default.FileRequisitionSchema);

        Assert.Equal(new[] { "A.Run" }, withUsages!.UsageSymbols);
        Assert.Null(without!.UsageSymbols);
    }

    private static ReferenceExcerpt Excerpt(string path, string enclosing) =>
        new("SourceCodeFormatter.NormalizeMethodHeaderIndentation", path, 10, 16, enclosing, "var code = SourceCodeFormatter.NormalizeMethodHeaderIndentation(raw);");
}
