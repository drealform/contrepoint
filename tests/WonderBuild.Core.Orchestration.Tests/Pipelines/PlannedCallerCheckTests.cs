using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class PlannedCallerCheckTests
{
    private static readonly string[] Roots = { "c:/ws" };

    private static OutlineSymbol Type(string name, params OutlineSymbol[] members) => new(name, "class", 1, 50, members);
    private static OutlineSymbol Member(string name, string kind = "method") => new(name, kind, 2, 3);

    // The xlang-excerpt-total-cap workspace of 2026-12-09, reduced.
    private static readonly WorkspaceSymbolMapPayload Map = new(new[]
    {
        new FileSymbolOutline("c:/ws/src/Core/Ipc/IpcModels.cs", new[]
        {
            new OutlineSymbol("WonderBuild.Core.Ipc", "namespace", 1, 90, new[]
            {
                new OutlineSymbol("ReferenceExcerptsRequest", "record", 3, 8),
                Type("HandsBridgeClient", Member("GetReferenceExcerptsAsync(ReferenceExcerptsRequest, CancellationToken)"), Member("Format")),
            }),
        }),
        new FileSymbolOutline("c:/ws/src/Core/Text/Formatter.cs", new[] { Type("SourceCodeFormatter", Member("Format")) }),
        new FileSymbolOutline("c:/ws/src/Core/Generated.g.cs", new[] { Type("GeneratedThing") }, IsGenerated: true),
    });

    [Fact]
    public void PromptNamedSymbols_FindsTheTypesAndMembersAPromptNames_InPromptOrder()
    {
        const string prompt = "Add a MaxTotal field to ReferenceExcerptsRequest, pass 40 from HandsBridgeClient.GetReferenceExcerptsAsync " +
                              "and make GetReferenceExcerptsAsync stop early. Keep ReferenceExcerptsRequest's JSON names.";

        Assert.Equal(new[] { "ReferenceExcerptsRequest", "HandsBridgeClient.GetReferenceExcerptsAsync" },
            PromptNamedSymbols.Find(prompt, Map));
    }

    [Fact]
    public void PromptNamedSymbols_QualifiesAMemberOnlyOneTypeDeclares_AndSkipsVagueOrShortOrGeneratedNames()
    {
        Assert.Equal(new[] { "HandsBridgeClient.GetReferenceExcerptsAsync" },
            PromptNamedSymbols.Find("Make GetReferenceExcerptsAsync faster.", Map));
        Assert.Empty(PromptNamedSymbols.Find("Format the output and Add a test for GeneratedThing.", Map)); // Format: two types
        Assert.Empty(PromptNamedSymbols.Find("Nothing named here.", Map));
        Assert.Empty(PromptNamedSymbols.Find(null, Map));
    }

    [Fact]
    public void PromptNamedSymbols_FallsBackToTheTypeOfADottedNameWhoseMemberIsNew()
    {
        Assert.Equal(new[] { "ReferenceExcerptsRequest" }, PromptNamedSymbols.Find("Add ReferenceExcerptsRequest.MaxTotal.", Map));
    }

    private static TargetChangeItem Target(string id, string path, string symbol, MutationAction action) =>
        new(id, path, "desc", symbol, action, "anchor");

    private static ReferenceExcerpt Usage(string symbol, string path) => new(symbol, path, 10, 12, "Caller.Run", $"var x = new {symbol}(a, b);");

    private static readonly TargetChangeItem[] Plan =
    {
        Target("ipc", "src/Core/Ipc/IpcModels.cs", "ReferenceExcerptsRequest", MutationAction.ReplaceSymbol),
        Target("phase", "src/Core/Phases/ReferenceExcerptPhase.cs", "ReferenceExcerptPhase.FetchAsync", MutationAction.ReplaceSymbol),
        Target("old", "src/Core/Old.cs", "Old.Gone", MutationAction.DeleteSymbol),
        Target("new", "src/Core/New.cs", "New.cs", MutationAction.CreateFile),
        Target("insert", "src/Core/Other.cs", "Other", MutationAction.InsertBefore),
    };

    [Fact]
    public void SymbolsToLookUp_TakesWholeSymbolReplacesAndDeletes_NotAlreadyLookedUp()
    {
        Assert.Equal(new[] { "ReferenceExcerptPhase.FetchAsync", "Old.Gone" },
            PlannedCallerCheck.SymbolsToLookUp(Plan, new[] { "ReferenceExcerptsRequest" }));
    }

    [Fact]
    public void Evaluate_KeepsOnlyUsagesInFilesThePlanDoesNotEdit_AndWarnsTheirChanges()
    {
        var usages = new[]
        {
            Usage("ReferenceExcerptsRequest", "c:/ws/src/Core/Phases/ReferenceExcerptPhase.cs"), // planned: covered
            Usage("ReferenceExcerptsRequest", @"c:\ws\tests\Core.Tests\ReferenceExcerptPhaseTests.cs"),
            Usage("ReferenceExcerptsRequest", "c:/ws/tests/Core.Tests/FakePeripheral.cs"),
            Usage("Old.Gone", "c:/ws/src/Core/Old.cs"), // its own file: covered
        };

        var result = PlannedCallerCheck.Evaluate(usages, Plan, Roots);

        Assert.Equal(2, result.UncoveredCount);
        Assert.Equal("callers of ReferenceExcerptsRequest outside the plan: tests/Core.Tests/ReferenceExcerptPhaseTests.cs, tests/Core.Tests/FakePeripheral.cs",
            Assert.Single(result.Warnings, w => w.Key == "ipc").Value);
        Assert.Contains("[File: tests/Core.Tests/FakePeripheral.cs | lines 10-12 | in Caller.Run | uses ReferenceExcerptsRequest]", result.Callers);
        Assert.DoesNotContain("ReferenceExcerptPhase.cs |", result.Callers);
    }

    [Fact]
    public void Evaluate_CountsUsagesKnownOnlyByFile_OutsideThePlan()
    {
        var more = new[]
        {
            new MoreUsages("ReferenceExcerptsRequest", new[] { new UsageFile("c:/ws/src/Core/Ipc/IpcModels.cs", 4), new UsageFile("c:/ws/tests/Late.cs", 3) }),
            new MoreUsages("Not.Changed", new[] { new UsageFile("c:/ws/tests/Else.cs", 1) }),
        };

        var result = PlannedCallerCheck.Evaluate(Array.Empty<ReferenceExcerpt>(), Plan, Roots, more);

        Assert.Equal(3, result.UncoveredCount);
        Assert.Equal("callers of ReferenceExcerptsRequest outside the plan: tests/Late.cs", result.Warnings["ipc"]);
        Assert.Equal("ReferenceExcerptsRequest: 3 more usages, code not shown, in: tests/Late.cs (3)", result.Callers);
    }

    [Fact]
    public void Evaluate_IsEmptyWhenThePlanCoversEveryUsage_AndCountsCallersBeyondTheNamedOnes()
    {
        Assert.Null(PlannedCallerCheck.Evaluate(new[] { Usage("ReferenceExcerptsRequest", "c:/ws/src/Core/Ipc/IpcModels.cs") }, Plan, Roots).Callers);

        var many = Enumerable.Range(1, 5).Select(i => Usage("ReferenceExcerptsRequest", $"c:/ws/tests/T{i}.cs")).ToList();
        Assert.EndsWith("tests/T3.cs (+2 more)", PlannedCallerCheck.Evaluate(many, Plan, Roots).Warnings["ipc"]);
    }

    [Fact]
    public void PromptNamedSymbols_ReadsAFullyQualifiedNameFromItsEnd()
    {
        Assert.Equal(new[] { "HandsBridgeClient.GetReferenceExcerptsAsync", "ReferenceExcerptsRequest" },
            PromptNamedSymbols.Find("Change WonderBuild.Core.Ipc.HandsBridgeClient.GetReferenceExcerptsAsync and " +
                                    "WonderBuild.Core.Ipc.ReferenceExcerptsRequest.", Map));
        Assert.Equal(new[] { "ReferenceExcerptsRequest" },
            PromptNamedSymbols.Find("Add WonderBuild.Core.Ipc.ReferenceExcerptsRequest.MaxTotal.", Map)); // a new member
    }

    [Fact]
    public void SymbolsToLookUp_CountsABareAndAQualifiedNameAsTheSameSymbol()
    {
        var plan = new[] { Target("t", "src/Core/Ipc/IpcModels.cs", "HandsBridgeClient.GetReferenceExcerptsAsync", MutationAction.ReplaceSymbol) };

        Assert.Empty(PlannedCallerCheck.SymbolsToLookUp(plan, new[] { "GetReferenceExcerptsAsync" }));
        Assert.Equal(new[] { "HandsBridgeClient.GetReferenceExcerptsAsync" }, PlannedCallerCheck.SymbolsToLookUp(plan, new[] { "Other.GetReferenceExcerptsAsync" }));
    }

    [Fact]
    public void Evaluate_WarnsOfACallerPhase0Fetched_ThatThePlanLeftOut()
    {
        // Phase 0 looked up the prompt-named type (its test caller is outside a src/ scope); the plan then changed the
        // type without touching the test. Nothing is looked up again, and the caller is still shown and warned.
        var phase0 = new[]
        {
            Usage("ReferenceExcerptsRequest", "c:/ws/tests/Core.Tests/ReferenceExcerptPhaseTests.cs"),
            Usage("SomethingElse", "c:/ws/tests/Other.cs"), // asked by the model, not changed by the plan
        };
        var plan = new[] { Target("ipc", "src/Core/Ipc/IpcModels.cs", "ReferenceExcerptsRequest", MutationAction.ReplaceSymbol) };

        Assert.Empty(PlannedCallerCheck.SymbolsToLookUp(plan, new[] { "ReferenceExcerptsRequest", "SomethingElse" }));
        var result = PlannedCallerCheck.Evaluate(phase0, plan, Roots);

        Assert.Equal(1, result.UncoveredCount);
        Assert.Equal("callers of ReferenceExcerptsRequest outside the plan: tests/Core.Tests/ReferenceExcerptPhaseTests.cs", result.Warnings["ipc"]);
        Assert.DoesNotContain("Other.cs", result.Callers);
    }

    [Fact]
    public void Evaluate_CountsAUsageReturnedByTwoLookupsOnce()
    {
        var usage = Usage("ReferenceExcerptsRequest", "c:/ws/tests/A.cs");
        var again = usage with { FilePath = @"C:\ws\tests\A.cs" };

        Assert.Equal(1, PlannedCallerCheck.Evaluate(new[] { usage, again }, Plan, Roots).UncoveredCount);
    }

    [Fact]
    public void Merge_JoinsTwoWarningsOfOneChange()
    {
        var merged = PlannedCallerCheck.Merge(
            new Dictionary<string, string> { ["ipc"] = "consumes not found: X" },
            new Dictionary<string, string> { ["ipc"] = "callers outside the plan: a.cs", ["phase"] = "callers outside the plan: b.cs" });

        Assert.Equal("consumes not found: X; callers outside the plan: a.cs", merged["ipc"]);
        Assert.Equal("callers outside the plan: b.cs", merged["phase"]);
    }
    [Fact]
    public void NoneOutsideThePlan_SaysUsagesAreUnknown_WhenProjectsWereNotLoaded()
    {
        var changed = new[] { "SourceCodeFormatter.Normalize" };

        string clean = PlannedCallerCheck.NoneOutsideThePlan(changed, missingUsages: null, failed: null);
        string unknown = PlannedCallerCheck.NoneOutsideThePlan(changed, "the editor has not loaded 3 of 24 C# projects", failed: null);

        Assert.Equal("Usages of SourceCodeFormatter.Normalize: none outside the plan.", clean);
        Assert.DoesNotContain("none outside the plan", unknown);
        Assert.Contains("none found outside the plan, but the editor has not loaded 3 of 24 C# projects, so usages there are unknown", unknown);
    }
}
