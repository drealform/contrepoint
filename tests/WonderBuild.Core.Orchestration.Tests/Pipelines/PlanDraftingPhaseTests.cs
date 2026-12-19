using WonderBuild.Tests.Shared;
namespace WonderBuild.Core.Tests.Pipelines;

public sealed class PlanDraftingPhaseTests
{
    private const string TwoTasks = """
        {
          "level": "Moderate",
          "notes": "Add the cache in Core first, then use it from the coordinator.",
          "risks": [
            { "category": "EdgeCase", "description": "Eviction while a run reads.", "severity": "Major" },
            { "category": "Alternative", "description": "Use MemoryCache instead of a custom store.", "severity": "Minor" }
          ],
          "tasks": [
            { "id": "t1", "title": "Cache store", "prompt": "Add OutlineCache in Core.", "files": ["src/Core/OutlineCache.cs"], "needs": [], "parallel": false, "level": "Low" },
            { "id": "t2", "title": "Use the cache", "prompt": "Read outlines through OutlineCache in the coordinator.", "files": ["src/App/Coordinator.cs"], "needs": ["t1"], "parallel": false, "level": "Moderate" }
          ]
        }
        """;

    [Fact]
    public void Parse_ReadsRootAndTasks()
    {
        var outcome = PlanDraftingPhase.Parse(TwoTasks, knownFiles: null);

        Assert.True(outcome.Succeeded, outcome.Error);
        var draft = outcome.Draft!;
        Assert.Equal(PlanLevel.Moderate, draft.ChallengeLevel);
        Assert.Equal(PlanLevel.Low, draft.Tasks![0].ChallengeLevel);
        Assert.Equal(2, draft.Tasks!.Count);
        Assert.Equal(new[] { "t1" }, draft.Tasks[1].Needs);
        Assert.Equal(PlanChallengeCategory.Alternative, draft.Challenges![1].Category);
        Assert.Empty(outcome.Issues);
    }

    [Theory]
    [InlineData("\"level\": \"Moderate\"", "\"level\": \"Medium\"", false, null)]
    [InlineData("\"category\": \"EdgeCase\"", "\"category\": \"Edge\"", false, null)]
    [InlineData("\"level\": \"Moderate\"", "\"level\": 2", false, null)]
    [InlineData("\"level\": \"Moderate\"", "\"level\": \"moderate\"", true, null)]
    [InlineData("\"needs\": [], \"parallel\": false, \"level\": \"Low\"", "\"needs\": [\"t2\"], \"parallel\": false, \"level\": \"Low\"", false, "not an earlier task")]
    public void Parse_RejectsUnknownValuesAndForwardNeeds_ButIgnoresCase(string valid, string changed, bool succeeds, string? errorContains)
    {
        var outcome = PlanDraftingPhase.Parse(TwoTasks.Replace(valid, changed), knownFiles: null);

        Assert.Equal(succeeds, outcome.Succeeded);
        if (!succeeds)
        {
            Assert.NotNull(outcome.Error);
            if (errorContains is not null)
            {
                Assert.Contains(errorContains, outcome.Error);
            }
        }
    }

    [Fact]
    public void Validate_RejectsDuplicateIdsAndEmptyPrompts()
    {
        var draft = Draft(Task("t1"), Task("t1") with { Prompt = " " });

        var errors = PlanDraftValidator.Validate(draft, null).Where(i => i.IsError).Select(i => i.Message).ToList();

        Assert.Contains(errors, e => e.Contains("used twice"));
        Assert.Contains(errors, e => e.Contains("no prompt"));
    }

    [Fact]
    public void Validate_RejectsMoreThanEightTasks()
    {
        var draft = Draft(Enumerable.Range(1, 9).Select(i => Task($"t{i}")).ToArray());

        Assert.Contains(PlanDraftValidator.Validate(draft, null), i => i.IsError && i.Message.Contains("at most 8"));
    }

    [Fact]
    public void Validate_AcceptsAnEmptyPlanOnlyWithAClarification()
    {
        var refused = Draft() with { Challenges = new[] { new PlanChallengeItem(PlanChallengeCategory.Clarification, "Too big; split by module.") } };

        Assert.DoesNotContain(PlanDraftValidator.Validate(refused, null), i => i.IsError);
        Assert.Contains(PlanDraftValidator.Validate(Draft(), null), i => i.IsError);
    }

    [Fact]
    public void Validate_RejectsNullTasksAndNullOrBlankRisks_ButAllowsNullRisks()
    {
        var withNullTask = Draft(Task("t1"), null!);
        Assert.Contains(PlanDraftValidator.Validate(withNullTask, null), i => i.IsError && i.Message.Contains("task is null"));

        var badRisks = Draft(Task("t1")) with
        {
            Challenges = new PlanChallengeItem[] { null!, new(PlanChallengeCategory.EdgeCase, null!), new(PlanChallengeCategory.EdgeCase, " ") }
        };
        var errors = PlanDraftValidator.Validate(badRisks, null).Where(i => i.IsError).ToList();
        Assert.Equal(3, errors.Count);

        Assert.DoesNotContain(PlanDraftValidator.Validate(Draft(Task("t1")), null), i => i.IsError);
    }

    [Fact]
    public void Validate_DoesNotFlagAFileAnEarlierTaskCreates_ButStillFlagsAnUnknownOne()
    {
        var first = Task("t1") with { Creates = new[] { "src/New.cs" } };
        var second = Task("t2") with { Files = new[] { "src/New.cs", "src/Wrong.cs" }, Needs = new[] { "t1" } };

        var issues = PlanDraftValidator.Validate(Draft(first, second), new[] { "C:/Repo/src/A.cs" });

        Assert.DoesNotContain(issues, i => i.Message.Contains("src/New.cs"));
        Assert.Single(issues, i => i.TaskId == "t2" && i.Message.Contains("src/Wrong.cs"));
    }

    [Fact]
    public void Validate_FlagsLongFileListsAndUnknownPathsWithoutRejecting()
    {
        var task = Task("t1") with { Files = new[] { "a.cs", "b.cs", "c.cs", "d.cs", "e.cs", "f.cs", "src/New.cs" } };
        var known = new[] { "C:/Repo/a.cs", "C:/Repo/b.cs", "C:/Repo/c.cs", "C:/Repo/d.cs", "C:/Repo/e.cs", "C:/Repo/f.cs" };

        var issues = PlanDraftValidator.Validate(Draft(task), known);

        Assert.DoesNotContain(issues, i => i.IsError);
        Assert.Contains(issues, i => i.TaskId == "t1" && i.Message.Contains("at most 5"));
        Assert.Single(issues, i => i.Message.Contains("src/New.cs"));
    }

    [Theory]
    [InlineData("./src/A.cs", "src/A.cs")]
    [InlineData("././src/A.cs", "src/A.cs")]
    [InlineData("/src/A.cs", "src/A.cs")]
    [InlineData("src\\A.cs", "src/A.cs")]
    [InlineData(".github/workflows/ci.yml", ".github/workflows/ci.yml")]
    [InlineData("./.editorconfig", ".editorconfig")]
    [InlineData("../Other/B.cs", "../Other/B.cs")]
    public void NormalizePath_KeepsDotNamesAndParentSegments(string path, string expected)
    {
        Assert.Equal(expected, PlanDraftValidator.NormalizePath(path));
    }

    [Fact]
    public void Validate_MatchesDotFilesAndFlagsPathsOutsideTheWorkspace()
    {
        var task = Task("t1") with { Files = new[] { ".github/workflows/ci.yml", "../Other/B.cs" } };
        var known = new[] { "C:/Repo/.github/workflows/ci.yml" };

        var issues = PlanDraftValidator.Validate(Draft(task), known);

        Assert.DoesNotContain(issues, i => i.IsError);
        Assert.DoesNotContain(issues, i => i.Message.Contains("ci.yml"));
        Assert.Equal("'../Other/B.cs' is outside the workspace.", Assert.Single(issues).Message);
    }

    [Fact]
    public void Validate_AFileTheTaskCreatesIsNotFlaggedAsMissing()
    {
        var task = Task("t1") with
        {
            Files = new[] { "src/App/Existing.cs", "src/App/New.cs", "src/App/Typo.cs" },
            Creates = new[] { "./src/App/New.cs" }
        };
        var known = new[] { "C:/Repo/src/App/Existing.cs" };

        var issues = PlanDraftValidator.Validate(Draft(task), known);

        var warning = Assert.Single(issues);
        Assert.False(warning.IsError);
        Assert.Equal("'src/App/Typo.cs' is not in the workspace outline and is not listed as a new file (a wrong path?).", warning.Message);
    }

    [Fact]
    public void Validate_AFileOnDiskThatTheOutlineDoesNotShowIsNoWrongPath()
    {
        var task = Task("t1") with { Files = new[] { "src/App/Existing.cs", "Views/Main.axaml", "./docs/notes.md", "src/App/Typo.cs" } };
        var onDisk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Views/Main.axaml", "docs/notes.md" };

        var issues = PlanDraftValidator.Validate(Draft(task), new[] { "C:/Repo/src/App/Existing.cs" }, onDisk.Contains);

        Assert.Equal("'src/App/Typo.cs' is not in the workspace outline and is not listed as a new file (a wrong path?).", Assert.Single(issues).Message);
    }

    [Fact]
    public void Validate_AFileListedAsNewThatExistsIsFlagged()
    {
        var task = Task("t1") with { Files = new[] { "src/App/Existing.cs" }, Creates = new[] { "src/App/Existing.cs" } };

        var issues = PlanDraftValidator.Validate(Draft(task), new[] { "C:/Repo/src/App/Existing.cs" });

        Assert.Equal("'src/App/Existing.cs' is listed as a new file but already exists in the workspace.", Assert.Single(issues).Message);
    }

    [Fact]
    public void Validate_AFileOnlyNamedUnderCreatesCountsAsOneOfTheTasksFiles()
    {
        var task = Task("t1") with { Files = new[] { "src/A.cs" }, Creates = new[] { "src/B.cs" } };

        Assert.Equal(new[] { "src/A.cs", "src/B.cs" }, PlanDraftValidator.FilesOf(task));
        Assert.Empty(PlanDraftValidator.Validate(Draft(task), new[] { "C:/Repo/src/A.cs" }));
    }

    [Fact]
    public void Parse_ReadsCreatesAndTheSchemaAsksForIt()
    {
        Assert.Null(PlanDraftingPhase.Parse(TwoTasks, null).Draft!.Tasks![0].Creates); // an answer without 'creates' still reads

        string json = TwoTasks.Replace("\"files\": [\"src/Core/OutlineCache.cs\"],", "\"files\": [\"src/Core/OutlineCache.cs\"], \"creates\": [\"src/Core/OutlineCache.cs\"],", StringComparison.Ordinal);
        Assert.Equal(new[] { "src/Core/OutlineCache.cs" }, PlanDraftingPhase.Parse(json, null).Draft!.Tasks![0].Creates);
        var schema = System.Text.Json.Nodes.JsonNode.Parse(WonderBuild.Core.Llm.Schemas.ModelSchemaFactory.Create(typeof(PlanDraftSchema), TestPrompts.Catalog).GetRawText())!;
        Assert.Contains("do not exist yet", (string?)schema["properties"]!["tasks"]!["items"]!["properties"]!["creates"]!["description"]);
    }

    [Fact]
    public void Parse_ReadsCheckAndTheSchemaRequiresIt()
    {
        Assert.Null(PlanDraftingPhase.Parse(TwoTasks, null).Draft!.Tasks![0].Check); // an older answer without 'check' still reads

        string json = TwoTasks.Replace("\"level\": \"Low\" }", "\"level\": \"Low\", \"check\": \"Run the app: outlines load once.\" }", StringComparison.Ordinal);
        Assert.Equal("Run the app: outlines load once.", PlanDraftingPhase.Parse(json, null).Draft!.Tasks![0].Check);
        var schema = System.Text.Json.Nodes.JsonNode.Parse(WonderBuild.Core.Llm.Schemas.ModelSchemaFactory.Create(typeof(PlanDraftSchema), TestPrompts.Catalog).GetRawText())!;
        var task = schema["properties"]!["tasks"]!["items"]!;
        Assert.Contains("once this task is applied", (string?)task["properties"]!["check"]!["description"]);
        Assert.Contains("check", task["required"]!.AsArray().Select(v => (string?)v));
    }

    [Fact]
    public void ToolSchema_KeepsTypesAndEnums()
    {
        var schema = System.Text.Json.Nodes.JsonNode.Parse(WonderBuild.Core.Llm.Schemas.ModelSchemaFactory.Create(typeof(PlanDraftSchema), TestPrompts.Catalog).GetRawText())!;
        var task = schema["properties"]!["tasks"]!["items"]!["properties"]!;
        var risk = schema["properties"]!["risks"]!["items"]!["properties"]!;

        Assert.Equal("string", (string?)schema["properties"]!["level"]!["type"]);
        Assert.Contains("Complex", schema["properties"]!["level"]!["enum"]!.AsArray().Select(v => (string?)v));
        Assert.Contains("Alternative", risk["category"]!["enum"]!.AsArray().Select(v => (string?)v));
        Assert.Equal("string", (string?)risk["description"]!["type"]);
        Assert.Equal("string", (string?)schema["properties"]!["notes"]!["type"]);
        Assert.Equal("string", (string?)task["prompt"]!["type"]);
        Assert.Equal("string", (string?)task["level"]!["type"]);
    }

    [Fact]
    public void BuildDirective_AddsQuickDeltaOnlyInQuickMode()
    {
        Assert.DoesNotContain("MODE: QUICK", PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: false));
        Assert.Contains("MODE: QUICK", PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: true));
    }

    [Fact]
    public void BuildDirective_WritesTaskPromptsAsDirection_UnlessExactIsChosen()
    {
        string direction = PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: false);
        string exact = PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: false, taskPromptStyle: WonderBuild.Core.Configuration.PlanTaskPromptStyle.Exact);

        Assert.Contains("4. ROOT:", direction);
        Assert.Contains("5. DESIGN, NOT IMPLEMENTATION:", direction);
        Assert.DoesNotContain("SELF-CONTAINED PROMPTS", direction);
        Assert.Contains("5. SELF-CONTAINED PROMPTS:", exact);
        Assert.DoesNotContain("DESIGN, NOT IMPLEMENTATION", exact);
        // The rule follows the numbered rules, before the Craft radar.
        string crafted = PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: false, enableCraftMode: true);
        int rule5 = crafted.IndexOf("5. DESIGN", StringComparison.Ordinal);
        Assert.True(rule5 >= 0 && rule5 < crafted.IndexOf("CRAFT RADAR", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildDirective_AddsCraftRadarOnlyWhenCraftModeEnabled()
    {
        Assert.DoesNotContain("CRAFT RADAR", PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: false, enableCraftMode: false));
        Assert.Contains("CRAFT RADAR", PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: false, enableCraftMode: true));
        Assert.Contains("CRAFT RADAR", PlanDraftingPhase.BuildDirective(TestPrompts.Catalog, isQuickMode: true, enableCraftMode: true));
    }

    [Fact]
    public void TaskPromptSet_AppliesCraftPromptsOnlyToTaskRuns()
    {
        var craft = WonderBuild.Core.Prompts.TaskPromptSet.For(WonderBuild.Core.Llm.PromptType.Task, listsProblems: true, useCraftStub: true);
        Assert.Equal(WonderBuild.Core.Prompts.PromptIds.TaskCraftPlanning, craft.DesignExtraId);
        Assert.Equal(WonderBuild.Core.Prompts.PromptIds.TaskCraftSynthesis, craft.SynthesisExtraId);
        Assert.Equal(WonderBuild.Core.Prompts.PromptIds.TaskCraftCorrection, craft.CorrectionExtraId);
        Assert.Equal(WonderBuild.Core.Prompts.PromptIds.TaskDiscoveryProblems, craft.DiscoveryProblemsId);

        var bug = WonderBuild.Core.Prompts.TaskPromptSet.For(WonderBuild.Core.Llm.PromptType.Bug, useCraftStub: true);
        Assert.Equal(WonderBuild.Core.Prompts.PromptIds.BugPlanning, bug.DesignExtraId);

        var plain = WonderBuild.Core.Prompts.TaskPromptSet.For(WonderBuild.Core.Llm.PromptType.Task, useCraftStub: false);
        Assert.Null(plain.DesignExtraId);
        Assert.Null(plain.SynthesisExtraId);
    }

    // A retry or alternative regenerates changes outside their run: the marked change keeps the Craft synthesis rules.
    [Fact]
    public void TaskPromptSet_ForChanges_IsCraftOnlyWhenAChangeCarriesTheStubMarker()
    {
        Assert.Same(WonderBuild.Core.Prompts.TaskPromptSet.Craft,
            WonderBuild.Core.Prompts.TaskPromptSet.ForChanges(new[] { "Add types.", "  CRAFTSMAN STUB: Filter.Evaluate. Contract..." }));
        Assert.Null(WonderBuild.Core.Prompts.TaskPromptSet.ForChanges(new[] { "Add types.", null, "Mentions a CRAFTSMAN STUB: later." }));
    }

    // The marker is what the shipped Craft prompts tell the planner to write and the generator to look for.
    [Fact]
    public void CraftStubMarker_MatchesTheShippedCraftPrompts()
    {
        string marker = WonderBuild.Core.Prompts.TaskPromptSet.CraftStubMarker.TrimEnd(':');
        Assert.Contains(marker, TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.TaskCraftPlanning));
        Assert.Contains(marker, TestPrompts.Catalog.Get(WonderBuild.Core.Prompts.PromptIds.TaskCraftSynthesis));
    }

    [Fact]
    public void Parse_RejectsTruncatedDraftInsteadOfAcceptingPartialTasks()
    {
        const string truncated = """
        {
          "level": "Moderate",
          "notes": "Split into two tasks.",
          "tasks": [
            { "id": "t1", "title": "First", "prompt": "Do first.", "level": "Low" },
        """;

        var outcome = PlanDraftingPhase.Parse(truncated, knownFiles: null);

        Assert.Null(outcome.Draft);
        Assert.Contains("truncated", outcome.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_RejectsADraftStoppedAtTheOutputLimitEvenWhenTheJsonLooksWhole()
    {
        Assert.True(PlanDraftingPhase.Parse(TwoTasks, knownFiles: null).Succeeded);

        var outcome = PlanDraftingPhase.Parse(TwoTasks, knownFiles: null, cutAtOutputLimit: true);

        Assert.Null(outcome.Draft);
        Assert.Equal("The plan could not be read: response was truncated before completing the JSON plan.", outcome.Error);
    }

    private static PlanDraftTask Task(string id) =>
        new(id, $"Task {id}", $"Do {id}.", Files: null, Needs: null, PlanLevel.Low, Check: null);

    private static PlanDraftSchema Draft(params PlanDraftTask[] tasks) =>
        new(PlanLevel.Moderate, "Approach.", Challenges: null, tasks);
}
