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
    public async Task FetchAsync_WhenTheEditorHasNotLoadedEveryProject_TellsTheModelAndTheLog_EvenWithoutExcerpts()
    {
        var index = new LanguageIndexStatusPayload("csharp", 24, new[] { "tests/WonderBuild.Core.Tests/WonderBuild.Core.Tests.csproj" });
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Array.Empty<ReferenceExcerpt>(), new[] { "SimulatedHandsServer" }, Array.Empty<string>(), index))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { "SimulatedHandsServer" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.StartsWith("=== USAGE EXCERPTS", result.Context);
        Assert.Contains("Note: the editor has not loaded 1 of 24 C# projects (tests/WonderBuild.Core.Tests/WonderBuild.Core.Tests.csproj)", result.Context);
        Assert.Contains("Do not conclude that a changed symbol has no callers or tests in those projects.", result.Context);
        Assert.Contains("the editor has not loaded 1 of 24 C# projects, their usages are missing", result.LogMessage);
    }

    [Fact]
    public async Task FetchAsync_WhenTheEditorRanOutOfTime_TellsTheModelAndTheLog_WithoutAGapQuestion()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Array.Empty<ReferenceExcerpt>(), Array.Empty<string>(), Array.Empty<string>(), NotCheckedSymbols: new[] { "Bridge.GetExcerpts" }))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { "Bridge.GetExcerpts" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.StartsWith("=== USAGE EXCERPTS", result.Context);
        Assert.Contains("Note: the editor could not look up all usages of Bridge.GetExcerpts", result.Context);
        Assert.Contains("Do not conclude that they have no other callers or tests.", result.Context);
        Assert.Contains("not looked up: Bridge.GetExcerpts", result.LogMessage);
        Assert.Null(result.Gap); // the deadline exists so the task does not wait: no question stops it
    }

    [Fact]
    public async Task FetchAsync_ASymbolNotLookedUpInTime_DoesNotCountAsLookedUp_SoTheCheckAfterThePlanAsksAgain()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Array.Empty<ReferenceExcerpt>(), Array.Empty<string>(), Array.Empty<string>(), NotCheckedSymbols: new[] { "Board.Load" }))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { "Board.Save", "Board.Load" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Equal(new[] { "Board.Save" }, result.Lookup!.Symbols);
    }

    [Fact]
    public async Task FetchAsync_WithACompleteIndexAndNoExcerpts_AddsNothingToThePrompt()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Array.Empty<ReferenceExcerpt>(), Array.Empty<string>(), Array.Empty<string>(), new LanguageIndexStatusPayload("csharp", 24, Array.Empty<string>())))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { "SourceCodeFormatter.Format" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Equal(string.Empty, result.Context);
        Assert.DoesNotContain("not loaded", result.LogMessage);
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
    public async Task FetchAsync_ReportsAGap_WhenProjectsAreNotLoaded_EvenWhenEverySymbolResolved()
    {
        var index = new LanguageIndexStatusPayload("csharp", 24, new[] { "tests/Core.Tests/Core.Tests.csproj" });
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                new[] { Excerpt("c:/ws/src/A.cs", "A.Run") }, Array.Empty<string>(), Array.Empty<string>(), index))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(new[] { "A.B" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.NotNull(result.Gap);
        Assert.Equal(new[] { "A.B" }, result.Gap!.Symbols);
        Assert.Equal(index.UnloadedProjects, result.Gap.UnloadedProjects);
        Assert.Equal("the editor has not loaded 1 of 24 C# projects", result.Gap.Reason);
    }

    [Fact]
    public async Task FetchAsync_ReportsAGap_WhenTheLookupFails()
    {
        var peripheral = new FakeEditorPeripheral { GetReferenceExcerptsHandler = (_, _) => throw new TimeoutException("no answer in 30 s") };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(new[] { "A.B" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.NotNull(result.Gap);
        Assert.Contains("no answer in 30 s", result.Gap!.Reason);
        Assert.Empty(result.Gap.UnloadedProjects);
    }

    [Fact]
    public async Task FetchAsync_ReportsNoGap_ForAnEditorWithoutTheLookup_ACompleteIndex_OrNothingAsked()
    {
        var unsupported = new FakeEditorPeripheral { GetReferenceExcerptsHandler = (_, _) => throw new NotSupportedException("no such request") };
        var complete = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Array.Empty<ReferenceExcerpt>(), new[] { "A.B" }, Array.Empty<string>(), new LanguageIndexStatusPayload("csharp", 24, Array.Empty<string>())))
        };

        var fromUnsupported = await new ReferenceExcerptPhase(unsupported).FetchAsync(new[] { "A.B" }, Array.Empty<string>(), null, Roots, CancellationToken.None);
        var fromComplete = await new ReferenceExcerptPhase(complete).FetchAsync(new[] { "A.B" }, Array.Empty<string>(), null, Roots, CancellationToken.None);
        var nothingAsked = await new ReferenceExcerptPhase(complete).FetchAsync(Array.Empty<string>(), Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Null(fromUnsupported.Gap);
        Assert.Contains("Skipped: no such request", fromUnsupported.LogMessage); // still reported, just not a gap
        Assert.Null(fromComplete.Gap);                                           // a symbol not found in a complete index
        Assert.Null(nothingAsked.Gap);
    }

    [Fact]
    public async Task FetchAsync_NamesTheFilesOfUsagesWithoutAnExcerpt_ScopeFirst_WithoutThoseReadInFull()
    {
        const string symbol = "SourceCodeFormatter.NormalizeMethodHeaderIndentation";
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (_, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Enumerable.Range(1, ReferenceExcerptPhase.MaxExcerpts + 1).Select(i => Excerpt($"c:/ws/src/Core/F{i}.cs", "F.Run")).ToList(),
                Array.Empty<string>(),
                MoreUsages: new[] { new MoreUsages(symbol, new[] { new UsageFile("c:/ws/tests/T.cs", 14), new UsageFile("c:/ws/src/Core/Read.cs", 9), new UsageFile("c:/ws/src/Core/G.cs", 2) }) }))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(
            new[] { symbol }, new[] { "c:/ws/src/Core/Read.cs" }, new[] { "src/Core/**" }, Roots, CancellationToken.None);

        // F21 is past the prompt's 20 excerpts; Read.cs is in the prompt in full.
        Assert.Contains($"{symbol}: at least 17 more usages, code not shown, in: src/Core/G.cs (2), src/Core/F21.cs (1), tests/T.cs (14)", result.Context);
        Assert.Contains("more by file only", result.LogMessage);
        Assert.Equal(25, result.Lookup!.More!.Single().Files.Sum(f => f.Count)); // the check after planning gets them all
    }

    [Fact]
    public void MoreLine_NamesFifteenFilesAndCountsTheOthers()
    {
        string line = ReferenceExcerptPhase.MoreLine(new MoreUsages("A.B", Enumerable.Range(1, 18).Select(i => new UsageFile($"c:/ws/F{i}.cs", 1)).ToList()), Roots);

        Assert.StartsWith("A.B: 18 more usages, code not shown, in: F1.cs (1), ", line);
        Assert.EndsWith("F15.cs (1) (+3 more files)", line);
    }

    [Fact]
    public async Task FetchAsync_WithUsagesOff_TellsTheModelNothingWasLookedUp_AndTheLogWhy()
    {
        var peripheral = new FakeEditorPeripheral
        {
            GetReferenceExcerptsHandler = (request, _) => Task.FromResult(new ReferenceExcerptsPayload(
                Array.Empty<ReferenceExcerpt>(), Array.Empty<string>(), NotCheckedSymbols: request.Symbols, UsagesOff: true))
        };

        var result = await new ReferenceExcerptPhase(peripheral).FetchAsync(new[] { "A.B" }, Array.Empty<string>(), null, Roots, CancellationToken.None);

        Assert.Contains("Do not conclude that they have no other callers", result.Context);
        Assert.Contains("usages are off for this solution", result.LogMessage);
        Assert.Null(result.Gap); // the task is not stopped to ask
        Assert.Empty(result.Lookup!.Symbols);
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
