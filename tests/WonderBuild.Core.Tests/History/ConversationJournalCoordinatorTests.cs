using WonderBuild.Core.History;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.Tests.History;

public sealed class ConversationJournalCoordinatorTests
{
    private static TaskRecord CodeTask(Guid sessionId, int sequence, string prompt, string code) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        Sequence = sequence,
        Title = prompt,
        UserPrompt = prompt,
        StartedAtUtc = DateTime.UtcNow,
        CompletedAtUtc = DateTime.UtcNow,
        Status = TaskRunStatus.Completed,
        PromptType = "Task",
        GraphJson = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with
        {
            ChangeSet = new ChangeSet("Low", "Add a guard.", false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), new[]
            {
                new MutationTarget("c1", @"src\Core\Title.cs", "Throw on invalid maxWords", "Generate", MutationAction.ReplaceBlock, "public string Generate("),
                new MutationTarget("c2", "src/Core/TitleTests.cs", "Cover the guard", "TitleTests", MutationAction.InsertBefore, "}")
            }),
            Mutations = new[]
            {
                new MutationOverlay("s", "c1", MutationState.Applied, MutationAction.ReplaceBlock, "public string Generate(", code, false, null),
                new MutationOverlay("s", "c2", MutationState.Conflict, MutationAction.InsertBefore, "}", "[Fact] public void T() {}", false, "anchor not found")
            }
        })
    };

    private static Task<string> JournalOf(params Func<Guid, TaskRecord>[] tasks) =>
        JournalWithLogsOf(Array.Empty<TaskLogDocument>(), tasks);

    private static async Task<string> JournalWithLogsOf(IReadOnlyList<TaskLogDocument> logs, params Func<Guid, TaskRecord>[] tasks)
    {
        var repo = new EphemeralInMemorySessionRepository();
        var coordinator = new ConversationJournalCoordinator(repo, new SessionHistoryService(repo), maxTurns: 5);
        var sessionId = Guid.NewGuid();
        await repo.SaveSessionAsync(new SessionRecord { Id = sessionId, Title = "s", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
        foreach (var log in logs) await repo.SaveTaskLogAsync(log);
        foreach (var make in tasks) await repo.SaveTaskAsync(make(sessionId));
        return await coordinator.BuildJournalAsync(sessionId);
    }

    [Fact]
    public async Task EachChange_IsListedWithPathSymbolActionStateAndIntent()
    {
        string journal = await JournalOf(id => CodeTask(id, 1, "Guard maxWords", "public string Generate(int maxWords) { }"));

        string applied = LineContaining(journal, "src/Core/Title.cs :: Generate [ReplaceBlock]");
        string conflicted = LineContaining(journal, "src/Core/TitleTests.cs :: TitleTests [InsertBefore]");
        Assert.Contains("Throw on invalid maxWords", applied);
        Assert.Contains("Cover the guard", conflicted);
        Assert.NotEqual(StateWord(applied), StateWord(conflicted));
    }

    [Fact]
    public async Task A_change_of_an_alternative_is_described_from_that_alternative_when_ids_repeat()
    {
        string journal = await JournalOf(sessionId => CodeTask(sessionId, 1, "Guard maxWords", "x") with
        {
            GraphJson = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with
            {
                ChangeSet = new ChangeSet("Low", "Pick one.", true, "None", Array.Empty<PlanChallenge>(), new[]
                {
                    new PlanAlternative("alt-a", "Guard", "d", true, new[]
                    {
                        new MutationTarget("c1", "src/Core/Title.cs", "Guard in the generator", "Generate", MutationAction.ReplaceBlock, "public string Generate(")
                    }),
                    new PlanAlternative("alt-b", "Validate", "d", false, new[]
                    {
                        new MutationTarget("c1", "src/Core/Options.cs", "Validate the options", "Validate", MutationAction.ReplaceBlock, "public void Validate(")
                    })
                }, Array.Empty<MutationTarget>()),
                Mutations = new[]
                {
                    new MutationOverlay("alt-b", "c1", MutationState.Applied, MutationAction.ReplaceBlock, "public void Validate(", "code", false, null)
                }
            })
        });

        Assert.Contains("Validate the options", LineContaining(journal, "src/Core/Options.cs :: Validate [ReplaceBlock]"));
        Assert.DoesNotContain("src/Core/Title.cs", journal);
    }

    [Fact]
    public async Task The_changes_of_an_alternative_not_chosen_are_left_out_unless_they_were_applied()
    {
        static MutationTarget Target(string id, string file) => new(id, file, "d", "Run", MutationAction.ReplaceBlock, "void Run()");
        static MutationOverlay Overlay(string scope, string id, MutationState state) => new(scope, id, state, MutationAction.ReplaceBlock, "void Run()", $"code of {scope} {id}", false, null);
        var snapshot = new TaskGraphSnapshot() with
        {
            ChangeSet = new ChangeSet("Low", "Pick one.", true, "None", Array.Empty<PlanChallenge>(), new[]
            {
                new PlanAlternative("alt-a", "A", "d", true, new[] { Target("c1", "src/A1.cs"), Target("c2", "src/A2.cs") }),
                new PlanAlternative("alt-b", "B", "d", false, new[] { Target("c1", "src/B1.cs") })
            }, Array.Empty<MutationTarget>()),
            SelectedAlternativeId = "alt-b",
            Mutations = new[]
            {
                Overlay("alt-a", "c1", MutationState.Applied), // applied before the user changed their mind: it is in the file
                Overlay("alt-a", "c2", MutationState.Pending),
                Overlay("alt-b", "c1", MutationState.Applied)
            },
            ActiveQueue = new[] { new ScopedMutationId("alt-b", "c1") }
        };

        string journal = await JournalOf(id => CodeTask(id, 1, "Pick", "x") with { GraphJson = TaskSnapshotSerializer.Serialize(snapshot) });

        Assert.Contains("src/A1.cs", journal);
        Assert.Contains("src/B1.cs", journal);
        Assert.DoesNotContain("src/A2.cs", journal);
        Assert.DoesNotContain("code of alt-a c2", journal);
        Assert.Equal(new TaskMutationSummary(2, 2, 0, 0), SessionHistoryService.CalculateMutationSummary(snapshot));
    }

    [Fact]
    public async Task A_change_marked_done_says_so_and_does_not_claim_its_generated_code()
    {
        string journal = await JournalOf(id =>
        {
            var task = CodeTask(id, 1, "Guard maxWords", "public string Generate(int maxWords) { guard(); }");
            var snapshot = TaskSnapshotSerializer.Deserialize(task.GraphJson!)!;
            var marked = snapshot.Mutations.Select(m => m.MutationId == "c1" ? m with { IsMarkedDone = true } : m).ToList();
            return task with { GraphJson = TaskSnapshotSerializer.Serialize(snapshot with { Mutations = marked }) };
        });

        Assert.Contains("marked done by the user", LineContaining(journal, "src/Core/Title.cs :: Generate [ReplaceBlock]"));
        Assert.DoesNotContain("guard();", journal);
    }

    [Theory]
    [InlineData(MutationState.Applied, "done by the user by hand")]
    [InlineData(MutationState.Pending, "not done by the user yet")]
    public async Task A_Manual_change_says_whether_it_is_done_and_its_steps_are_not_offered_as_code(MutationState state, string expected)
    {
        string journal = await JournalOf(id => CodeTask(id, 1, "Add the panel", "x") with
        {
            GraphJson = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with
            {
                ChangeSet = new ChangeSet("Low", "n", false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), new[]
                {
                    new MutationTarget("h1", "", "Start the database", "Docker", MutationAction.Manual, "")
                }),
                Mutations = new[] { new MutationOverlay("s", "h1", state, MutationAction.Manual, "", "1. Run STEP-MARKER.", false, null) }
            })
        });

        Assert.Contains(expected, LineContaining(journal, "Docker [Manual]"));
        Assert.DoesNotContain(" :: Docker", journal);
        Assert.DoesNotContain("STEP-MARKER", journal);
    }

    private static string LineContaining(string text, string marker) =>
        Assert.Single(text.Split('\n'), l => l.Contains(marker, StringComparison.Ordinal));

    /// <summary>The state text between the "[Action]" marker and the " - intent" suffix.</summary>
    private static string StateWord(string line)
    {
        string afterAction = line[(line.IndexOf(']') + 1)..];
        return afterAction[..afterAction.LastIndexOf(" - ", StringComparison.Ordinal)].Trim();
    }

    private static TaskRecord Question(Guid sessionId, int sequence, string answer, string prompt = "Why?") => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        Sequence = sequence,
        Title = "Ask",
        UserPrompt = prompt,
        StartedAtUtc = DateTime.UtcNow,
        CompletedAtUtc = DateTime.UtcNow,
        Status = TaskRunStatus.Completed,
        PromptType = "Ask",
        GraphJson = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with { RawAgentResponse = answer })
    };

    [Fact]
    public async Task TheLatestAnswer_KeepsMoreThanItsFirstLine_OlderAnswersDoNot()
    {
        string journal = await JournalOf(
            id => Question(id, 1, "Old first line.\nOld detail that is dropped."),
            id => Question(id, 2, "New first line.\nNew detail that is kept."));

        Assert.DoesNotContain("Old detail that is dropped.", journal);
        Assert.Contains("New first line. New detail that is kept.", journal);
    }

    [Fact]
    public async Task OnlyTheLatestCodeTask_CarriesItsGeneratedCode_Capped()
    {
        string longCode = string.Join("\n", Enumerable.Range(1, 60).Select(i => $"line {i};"));
        string journal = await JournalOf(
            id => CodeTask(id, 1, "Older change", "public string Generate() { old(); }"),
            id => CodeTask(id, 2, "Latest change", longCode));

        Assert.DoesNotContain("old();", journal);
        Assert.Contains("line 40;", journal);
        Assert.DoesNotContain("line 41;", journal);
        Assert.Contains("... (20 more lines)", journal);
    }

    [Fact]
    public async Task ConsultationTask_RawAgentResponse_ReachesTheJournalWithItsPrompt()
    {
        string journal = await JournalOf(id => Question(id, 1,
            "The architecture requires splitting the coordinator into smaller services to avoid memory leaks.",
            "How should we design the coordinator?"));

        Assert.Contains("=== PRIOR SESSION CONVERSATION HISTORY ===", journal);
        Assert.Contains("How should we design the coordinator?", journal);
        Assert.Contains("The architecture requires splitting the coordinator into smaller services", journal);
    }

    [Fact]
    public async Task ConsultationTask_WithLogFallback_ExtractsFromResponseDelimiter()
    {
        var logId = Guid.NewGuid();
        var log = new TaskLogDocument(
            Id: logId,
            TaskId: Guid.NewGuid(),
            Lines: new List<string>
            {
                "[21:30:00] [LLM] Dispatched to https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                "[21:30:01] === API COMPLETED ===",
                "Elapsed: 1.2s | Chunks: 10",
                "--- RESPONSE ---",
                "Use dependency injection and decouple UI from domain state.",
                "========================",
                "=== PROMPT EXECUTION COMPLETED (1200 ms) ==="
            },
            Truncated: false,
            CompositionRecords: Array.Empty<PromptCompositionRecord>());

        string journal = await JournalWithLogsOf(new[] { log },
            id => Question(id, 1, "", "What is the best approach for coupling?") with { GraphJson = null, LogId = logId });

        Assert.Contains("What is the best approach for coupling?", journal);
        Assert.Contains("Use dependency injection and decouple UI from domain state.", journal);
        Assert.DoesNotContain("[LLM] Dispatched to", journal);
    }

    [Fact]
    public async Task PlanTaskPrompt_LeavesOutTheEarlierTasksChanges()
    {
        // As sent: the task, then the earlier task's changes (always last, so the journal can cut them).
        string prompt = "Add tests for TextSlug.\n\n" + WonderBuild.Core.Plans.PredecessorDeltaPrompt.Heading
                        + ": this task needs the tasks below, which generated these changes. ...\n```\npublic static class TextSlug { }\n```";

        string journal = await JournalOf(id => Question(id, 1, "", prompt) with { Title = "Tests", PromptType = "Task", GraphJson = null });

        Assert.Contains("User Prompt: Add tests for TextSlug.", journal);
        Assert.DoesNotContain(WonderBuild.Core.Plans.PredecessorDeltaPrompt.Heading, journal);
        Assert.DoesNotContain("public static class TextSlug", journal);
    }

    // A prompt that quotes the heading was cut there, and lost the rest of what the user asked.
    [Fact]
    public async Task PlanTaskPrompt_ThatQuotesTheHeading_IsKeptWhole()
    {
        string prompt = "Rename the \"" + WonderBuild.Core.Plans.PredecessorDeltaPrompt.Heading + "\" heading, then update its tests.";

        string journal = await JournalOf(id => Question(id, 1, "", prompt) with { Title = "Rename", PromptType = "Task", GraphJson = null });

        Assert.Contains("User Prompt: " + prompt, journal);
    }

    // Code holding a fence closed the journal's fixed ``` fence early.
    [Fact]
    public async Task TheLatestCode_IsFencedLongerThanAnyFenceInIt()
    {
        string code = "/// <example>\n/// ```\n/// Slug(\"a\");\n/// ```\n/// </example>\n/// ````md\npublic void Slug() { }";

        string journal = await JournalOf(id => CodeTask(id, 1, "Document the slug", code));

        Assert.Contains("\n`````\n" + code + "\n`````", journal.Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task A_stale_plan_task_is_marked_stale_not_only_staged()
    {
        var sessionId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var plan = SlugPlan(sessionId, planId);
        plan = plan with
        {
            Tasks = new[]
            {
                plan.Tasks[0],
                plan.Tasks[1] with { Status = PlanTaskStatus.Staged, StaleReason = "Task 1 changed src/Slug.cs after it ran." }
            }
        };
        var (_, journal, _) = await SessionWith(5, plan, id => PlanningCall(id, 1, planId));

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.Contains($"- 2. Slug tests [Staged, {ConversationJournalCoordinator.StaleMark}]", text);
        Assert.Contains("- 1. Slug helper [Applied]", text);
    }

    private const string PlanJson = "{\"tasks\":[{\"id\":\"t1\",\"prompt\":\"Add the slug helper\"}]}";

    private static TaskRecord PlanningCall(Guid sessionId, int sequence, Guid planId) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        Sequence = sequence,
        Title = "Plan: slugs",
        UserPrompt = "Plan slug support for titles",
        StartedAtUtc = DateTime.UtcNow,
        CompletedAtUtc = DateTime.UtcNow,
        Status = TaskRunStatus.Completed,
        PromptType = "Plan",
        PlanId = planId,
        GraphJson = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with { RawAgentResponse = PlanJson })
    };

    private static PlanRecord SlugPlan(Guid sessionId, Guid planId) => new PlanRecord() with
    {
        Id = planId,
        SessionId = sessionId,
        Goal = "Slug support",
        State = PlanState.Approved,
        Approach = "Helper first, then its tests.",
        Tasks = new[]
        {
            new PlannedTask(Guid.NewGuid(), 1, "Add the slug helper", null, null, null, false, null, null, PlanTaskStatus.Applied, null, Title: "Slug helper"),
            new PlannedTask(Guid.NewGuid(), 2, "Test the slug helper", null, null, null, false, null, null, PlanTaskStatus.Pending, null, Title: "Slug tests")
        }
    };

    private static async Task<(EphemeralInMemorySessionRepository Repo, ConversationJournalCoordinator Journal, Guid SessionId)> SessionWith(
        int maxTurns, PlanRecord? plan, params Func<Guid, TaskRecord>[] tasks)
    {
        var repo = new EphemeralInMemorySessionRepository();
        var sessionId = plan?.SessionId ?? Guid.NewGuid();
        await repo.SaveSessionAsync(new SessionRecord { Id = sessionId, Title = "s", CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow });
        if (plan != null) await repo.SavePlanAsync(plan);
        foreach (var make in tasks) await repo.SaveTaskAsync(make(sessionId));
        return (repo, new ConversationJournalCoordinator(repo, new SessionHistoryService(repo), maxTurns), sessionId);
    }

    [Fact]
    public async Task A_plan_reads_as_its_request_approach_and_tasks_not_its_json()
    {
        var sessionId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var (_, journal, _) = await SessionWith(5, SlugPlan(sessionId, planId),
            id => PlanningCall(id, 1, planId),
            id => CodeTask(id, 2, "Add the slug helper", "class Slug {}") with { PlanId = planId });

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.Contains("[Plan - Approved - 1/2 tasks applied]", text);
        Assert.Contains("User Request: Plan slug support for titles", text);
        Assert.Contains("Approach: Helper first, then its tests.", text);
        Assert.Contains("- 1. Slug helper [Applied]", text);
        Assert.Contains("- 2. Slug tests [Pending]", text);
        Assert.Contains("User Prompt: Add the slug helper", text);
        Assert.DoesNotContain("\"tasks\"", text);
    }

    [Fact]
    public async Task Plan_tasks_are_numbered_from_one_whatever_their_order_values()
    {
        var sessionId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        // Real plans store Order from 0 (PlanDraftMapper); the journal numbers them as the app does.
        var plan = SlugPlan(sessionId, planId) with
        {
            Tasks = new[]
            {
                new PlannedTask(Guid.NewGuid(), 0, "Add the slug helper", null, null, null, false, null, null, PlanTaskStatus.Applied, null, Title: "Slug helper"),
                new PlannedTask(Guid.NewGuid(), 1, "Test the slug helper", null, null, null, false, null, null, PlanTaskStatus.Pending, null, Title: "Slug tests")
            }
        };
        var (_, journal, _) = await SessionWith(5, plan, id => PlanningCall(id, 1, planId));

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.Contains("- 1. Slug helper [Applied]", text);
        Assert.Contains("- 2. Slug tests [Pending]", text);
        Assert.DoesNotContain("- 0. ", text);
    }

    [Theory]
    [InlineData(PlanState.Draft, ConversationJournalCoordinator.DraftNotApprovedLine)]
    [InlineData(PlanState.Discarded, ConversationJournalCoordinator.DiscardedLine)]
    public async Task A_plan_never_approved_is_its_request_alone(PlanState state, string line)
    {
        var sessionId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var (_, journal, _) = await SessionWith(5, SlugPlan(sessionId, planId) with { State = state }, id => PlanningCall(id, 1, planId));

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.Contains("User Request: Plan slug support for titles", text);
        Assert.Contains(line, text);
        Assert.DoesNotContain("Approach:", text);
        Assert.DoesNotContain("Planned tasks:", text);
        Assert.DoesNotContain("Slug helper", text);
    }

    [Fact]
    public async Task A_plan_takes_one_slot_however_many_tasks_ran()
    {
        var sessionId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var (_, journal, _) = await SessionWith(2, SlugPlan(sessionId, planId),
            id => CodeTask(id, 1, "Oldest standalone", "x"),
            id => PlanningCall(id, 2, planId),
            id => CodeTask(id, 3, "Plan task one", "a") with { PlanId = planId },
            id => CodeTask(id, 4, "Plan task two", "b") with { PlanId = planId },
            id => CodeTask(id, 5, "Latest standalone", "c"));

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.DoesNotContain("Oldest standalone", text);
        Assert.Contains("Plan task one", text);
        Assert.Contains("Plan task two", text);
        Assert.Contains("Latest standalone", text);
    }

    [Fact]
    public async Task A_planning_call_whose_plan_is_gone_does_not_show_its_json()
    {
        var (_, journal, sessionId) = await SessionWith(5, null, id => PlanningCall(id, 1, Guid.NewGuid()));

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.Contains("Plan: slugs (plan no longer in history)", text);
        Assert.DoesNotContain("\"tasks\"", text);
    }

    [Fact]
    public async Task A_compaction_summary_comes_first_and_its_runs_are_left_out()
    {
        var older = Guid.NewGuid();
        var (repo, journal, sessionId) = await SessionWith(5, null,
            id => CodeTask(id, 1, "Compacted run", "x") with { Id = older },
            id => CodeTask(id, 2, "Kept run", "y"));
        var session = await repo.GetSessionAsync(sessionId);
        await repo.SaveSessionAsync(session! with { JournalCompaction = new JournalCompaction("Earlier: added a guard.", new[] { older }, DateTime.UtcNow) });

        string text = await journal.BuildJournalAsync(sessionId);

        Assert.Contains("Earlier: added a guard.", text);
        Assert.True(text.IndexOf("Earlier: added a guard.", StringComparison.Ordinal) < text.IndexOf("Kept run", StringComparison.Ordinal));
        Assert.DoesNotContain("Compacted run", text);
    }

    [Fact]
    public async Task The_compaction_source_covers_every_slot_but_the_latest()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var (_, journal, sessionId) = await SessionWith(5, null,
            id => CodeTask(id, 1, "First run", "x") with { Id = first },
            id => Question(id, 2, "Because.", "Why first?") with { Id = second },
            id => CodeTask(id, 3, "Latest run", "z"));

        var source = await journal.BuildCompactionSourceAsync(sessionId);

        Assert.NotNull(source);
        Assert.Equal(new[] { first, second }, source!.TaskIds);
        Assert.Contains("First run", source.Text);
        Assert.DoesNotContain("Latest run", source.Text);
    }

    [Fact]
    public async Task There_is_nothing_to_compact_with_one_slot()
    {
        var (_, journal, sessionId) = await SessionWith(5, null, id => CodeTask(id, 1, "Only run", "x"));

        Assert.Null(await journal.BuildCompactionSourceAsync(sessionId));
    }
}
