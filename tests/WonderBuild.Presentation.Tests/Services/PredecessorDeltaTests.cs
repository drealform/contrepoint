using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PredecessorDeltaTests : IAsyncDisposable
{
    private const string Intro =
        "CHANGES OF EARLIER PLAN TASKS NOT ON DISK YET: this task needs the tasks below, which generated these changes (each with the approach it took). "
        + "A change tagged NOT APPLIED YET is not in the files you read; one tagged ALREADY APPLIED is, as the user saved it: where the file differs from the code here, the file is right. Write this task's "
        + "changes against the code as it will be once all of them are applied, and match its anchors to that code. "
        + "Do not make these changes again.";

    private readonly EphemeralInMemorySessionRepository _repository = new("test");
    private readonly SessionHistoryService _history;
    private readonly FakeSnapshots _snapshots = new();
    private readonly FakeLiveSessions _live = new();
    private readonly PredecessorDelta _delta;

    public PredecessorDeltaTests()
    {
        _history = new SessionHistoryService(_repository);
        _delta = new PredecessorDelta(_snapshots, _history, _live);
    }

    public ValueTask DisposeAsync() => _history.DisposeAsync();

    private static string Lines(params string[] lines) => string.Join("\n", lines);

    private static PlannedTask Task(int order, string title, PlanTaskStatus status, params PlannedTask[] needs) =>
        PlanTestData.Task(order, $"Prompt of {title}", status, needs, status is PlanTaskStatus.Pending ? null : Guid.NewGuid(), title);

    private static PlanRecord Plan(params PlannedTask[] tasks) => PlanTestData.Plan(tasks, state: PlanState.Approved);

    private static MutationTarget Target(string id, string file, string symbol, MutationAction action, string anchor) =>
        new(id, file, $"Description of {id}", symbol, action, anchor);

    private static MutationOverlay Change(string id, MutationAction action, string anchor, string? code,
        MutationState state = MutationState.Pending, bool rejected = false, bool markedDone = false, string scope = ScopedMutationId.DirectScope) =>
        new(scope, id, state, action, anchor, code, rejected, null) { IsMarkedDone = markedDone };

    private static TaskGraphSnapshot Snapshot(IReadOnlyList<MutationTarget> targets, params MutationOverlay[] changes) =>
        Snapshot("", targets, changes);

    private static TaskGraphSnapshot Snapshot(string notes, IReadOnlyList<MutationTarget> targets, params MutationOverlay[] changes) =>
        new(new ChangeSet("Moderate", notes, false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), targets),
            "raw", null, Array.Empty<string>(), true, changes, Array.Empty<ScopedMutationId>());

    /// <summary>Saves <paramref name="snapshot"/> as the history record of <paramref name="task"/>'s run.</summary>
    private TaskGraphSnapshot Stage(PlannedTask task, TaskGraphSnapshot snapshot)
    {
        _snapshots.Saved[task.TaskRecordId!.Value] = snapshot;
        return snapshot;
    }

    private TaskGraphSnapshot OneChange(PlannedTask task, string symbol) =>
        Stage(task, Snapshot(
            new[] { Target("m1", "src/A.cs", symbol, MutationAction.ReplaceSymbol, $"void {symbol}()") },
            Change("m1", MutationAction.ReplaceSymbol, $"void {symbol}()", $"void {symbol}() {{ }}")));

    [Fact]
    public async Task Each_needed_task_says_the_approach_it_took_on_one_line_before_its_changes()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        Stage(store, Snapshot(
            "Keeps the store in memory:\r\n  the file format is not settled yet.",
            new[] { Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "public void Foo()") },
            Change("m1", MutationAction.ReplaceSymbol, "public void Foo()", "public void Foo() { }")));

        string section = (await _delta.ComposeAsync(Plan(store, next), next)).Section!;

        Assert.Contains("Task 1: Add the store\nApproach: Keeps the store in memory: the file format is not settled yet.\n- [NOT APPLIED YET]", section.Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_long_approach_is_cut_and_none_is_left_out() 
    {
        Assert.Null(PredecessorDeltaPrompt.Approach("  "));
        string cut = PredecessorDeltaPrompt.Approach(new string('a', PredecessorDeltaPrompt.MaxApproachLength + 50))!;
        Assert.Equal(PredecessorDeltaPrompt.MaxApproachLength + 1, cut.Length);
        Assert.EndsWith("…", cut);
    }

    [Fact]
    public async Task A_Manual_change_is_given_as_steps_and_says_whether_the_user_has_done_them()
    {
        var scene = Task(0, "Add the panel", PlanTaskStatus.Staged);
        var next = Task(1, "Use the panel", PlanTaskStatus.Pending, scene);
        Stage(scene, Snapshot(
            new[]
            {
                Target("h1", "scenes\\combat.tscn", "combat.tscn", MutationAction.Manual, ""),
                Target("h2", "", "Docker", MutationAction.Manual, "")
            },
            Change("h1", MutationAction.Manual, "", "1. Add a Panel.", MutationState.Applied, markedDone: true),
            Change("h2", MutationAction.Manual, "", "1. Start it.")));

        var result = await _delta.ComposeAsync(Plan(scene, next), next);
        string section = result.Section!.Replace("\r\n", "\n");

        Assert.Contains("- [DONE BY THE USER BY HAND] Manual combat.tscn (scenes/combat.tscn)\nSteps:\n", section);
        Assert.Contains("- [THE USER STILL HAS TO DO THIS BY HAND] Manual Docker\nSteps:\n", section);
        Assert.Contains("A Manual change is work the user does by hand", section);
        Assert.DoesNotContain("Code:", section);
        Assert.DoesNotContain("Docker", result.ProvidedSymbols ?? Array.Empty<string>()); // a place, not a declared symbol
    }

    [Fact]
    public async Task Each_change_is_given_whole_with_its_file_action_anchor_and_code()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        Stage(store, Snapshot(
            new[]
            {
                Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "public void Foo()"),
                Target("m2", "src\\A.cs", "_count", MutationAction.InsertBefore, "public void Foo()"),
                Target("m3", "src/B.cs", "Old", MutationAction.DeleteSymbol, "public void Old()")
            },
            Change("m1", MutationAction.ReplaceSymbol, "public void Foo()", "public void Foo()\r\n{\r\n    Bar();\r\n}\r\n"),
            Change("m2", MutationAction.InsertBefore, "public void Foo()", "private int _count;"),
            Change("m3", MutationAction.DeleteSymbol, "public void Old()", null)));

        string? section = (await _delta.ComposeAsync(Plan(store, next), next)).Section;

        Assert.Equal(Lines(
            Intro,
            "",
            "Task 1: Add the store",
            "- [NOT APPLIED YET] ReplaceSymbol Foo in src/A.cs",
            "Anchor:",
            "```",
            "public void Foo()",
            "```",
            "Code:",
            "```",
            "public void Foo()",
            "{",
            "    Bar();",
            "}",
            "```",
            "- [NOT APPLIED YET] InsertBefore _count in src/A.cs",
            "Anchor:",
            "```",
            "public void Foo()",
            "```",
            "Code:",
            "```",
            "private int _count;",
            "```",
            "- [NOT APPLIED YET] DeleteSymbol Old in src/B.cs",
            "Anchor:",
            "```",
            "public void Old()",
            "```"), section);
    }

    // Code holding a fence (Markdown, XML docs) closed a fixed ``` fence early.
    [Fact]
    public async Task Code_holding_fences_gets_a_longer_fence_and_the_same_fingerprint()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        string code = Lines("/// ```", "/// Foo();", "/// ```", "/// ````md", "public void Foo() { }");
        Stage(store, Snapshot(
            new[] { Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "public void Foo()") },
            Change("m1", MutationAction.ReplaceSymbol, "public void Foo()", code)));
        var withFences = await _delta.ComposeAsync(Plan(store, next), next);

        Assert.Contains(Lines("Anchor:", "```", "public void Foo()", "```", "Code:", "`````", code, "`````"), withFences.Section);

        // The fingerprint hashes the code, not the fence around it.
        Stage(store, Snapshot(
            new[] { Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "public void Foo()") },
            Change("m1", MutationAction.ReplaceSymbol, "public void Foo()", code.Replace("\n", "\r\n"))));
        Assert.Equal(withFences.Received!.Hash, (await _delta.ComposeAsync(Plan(store, next), next)).Received!.Hash);
    }

    [Fact]
    public async Task The_journal_cuts_the_real_section_not_a_quoted_heading()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        // A change to the prompt's own code carries the section's start too, after the real one.
        Stage(store, Snapshot(
            new[] { Target("m1", "src/Prompt.cs", "Intro", MutationAction.ReplaceSymbol, "const string Intro") },
            Change("m1", MutationAction.ReplaceSymbol, "const string Intro", $"/// Reads:\n\n{Intro}\nconst string Intro = \"...\";")));
        string section = (await _delta.ComposeAsync(Plan(store, next), next)).Section!;
        string user = $"Explain the \"{PredecessorDeltaPrompt.Heading}\" heading.\n\n{PredecessorDeltaPrompt.Heading}: as quoted, then fix it.";

        Assert.Equal(user, PredecessorDeltaPrompt.WithoutSection(user));
        Assert.Equal(user, PredecessorDeltaPrompt.WithoutSection($"{user}\n\n{section}"));
        Assert.Equal(string.Empty, PredecessorDeltaPrompt.WithoutSection(section));
    }

    [Fact]
    public async Task Changes_are_tagged_applied_or_not_and_discarded_ones_left_out()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        Stage(store, Snapshot(
            new[]
            {
                Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "void Foo()"),
                Target("m2", "src/A.cs", "Bar", MutationAction.ReplaceSymbol, "void Bar()"),
                Target("m3", "src/B.cs", "B.cs", MutationAction.CreateFile, ""),
                Target("m4", "src/A.cs", "Skipped", MutationAction.ReplaceSymbol, "void Skipped()"),
                Target("m5", "src/A.cs", "Rejected", MutationAction.ReplaceSymbol, "void Rejected()")
            },
            Change("m1", MutationAction.ReplaceSymbol, "void Foo()", "void Foo() { }"),
            Change("m2", MutationAction.ReplaceSymbol, "void Bar()", "void Bar() { }", MutationState.Applied),
            Change("m3", MutationAction.CreateFile, "", "class B { }", MutationState.Applied, markedDone: true),
            Change("m4", MutationAction.ReplaceSymbol, "void Skipped()", "void Skipped() { }", MutationState.Skipped),
            Change("m5", MutationAction.ReplaceSymbol, "void Rejected()", "void Rejected() { }", rejected: true)));

        string? section = (await _delta.ComposeAsync(Plan(store, next), next)).Section;

        Assert.Contains("- [NOT APPLIED YET] ReplaceSymbol Foo in src/A.cs", section);
        Assert.Contains("- [ALREADY APPLIED] ReplaceSymbol Bar in src/A.cs", section);
        Assert.Contains("- [ALREADY APPLIED (marked done by the user; the file may differ from this code)] CreateFile B.cs in src/B.cs", section);
        Assert.DoesNotContain("Skipped", section);
        Assert.DoesNotContain("Rejected", section);
    }

    [Fact]
    public async Task Two_needed_tasks_come_in_plan_order_with_their_numbers()
    {
        var first = Task(0, "First", PlanTaskStatus.Staged);
        var applied = Task(1, "Applied", PlanTaskStatus.Applied);
        var second = Task(2, "Second", PlanTaskStatus.Staged);
        var next = Task(3, "Next", PlanTaskStatus.Pending, second, applied, first);
        OneChange(first, "Foo");
        OneChange(second, "Bar");

        string? section = (await _delta.ComposeAsync(Plan(second, next, applied, first), next)).Section;

        Assert.True(section!.IndexOf("Task 1: First", StringComparison.Ordinal) < section.IndexOf("Task 3: Second", StringComparison.Ordinal));
        Assert.DoesNotContain("Applied", section); // an applied need is on disk: nothing to send
    }

    [Fact]
    public async Task A_task_with_no_needs_gets_nothing()
    {
        var only = Task(0, "Only", PlanTaskStatus.Pending);

        Assert.Equal(PredecessorDeltaResult.None, await _delta.ComposeAsync(Plan(only), only));
        Assert.Empty(_snapshots.Loaded);
    }

    [Theory]
    [InlineData(PlanTaskStatus.Applied)]
    [InlineData(PlanTaskStatus.Rejected)]
    [InlineData(PlanTaskStatus.Pending)]
    [InlineData(PlanTaskStatus.Dropped)]
    public async Task A_need_that_is_not_generated_and_unsettled_adds_nothing(PlanTaskStatus status)
    {
        var need = Task(0, "Need", status);
        var next = Task(1, "Next", PlanTaskStatus.Pending, need);
        if (need.TaskRecordId != null) OneChange(need, "Foo");

        Assert.Null((await _delta.ComposeAsync(Plan(need, next), next)).Section);
        Assert.Empty(_snapshots.Loaded);
    }

    [Fact]
    public async Task An_indirect_need_never_adds_its_changes()
    {
        var a = Task(0, "A", PlanTaskStatus.Staged);
        var b = Task(1, "B", PlanTaskStatus.Pending, a);
        var c = Task(2, "C", PlanTaskStatus.Pending, b);
        var stagedB = b with { Status = PlanTaskStatus.Staged, TaskRecordId = Guid.NewGuid() };
        OneChange(a, "Foo");
        OneChange(stagedB, "Bar");

        string? section = (await _delta.ComposeAsync(Plan(a, stagedB, c), c)).Section;

        Assert.Contains("Task 2: B", section);
        Assert.DoesNotContain("Task 1: A", section);
        Assert.DoesNotContain("Foo", section);
    }

    [Fact]
    public async Task Only_the_chosen_alternatives_queue_counts()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        var alternative = new PlanAlternative("alt1", "Other", "d", false,
            new[] { Target("m1", "src/Alt.cs", "Alt", MutationAction.ReplaceSymbol, "void Alt()") });
        var snapshot = new TaskGraphSnapshot(
            new ChangeSet("Moderate", "notes", false, "None", Array.Empty<PlanChallenge>(), new[] { alternative },
                new[] { Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "void Foo()") }),
            "raw", "alt1", Array.Empty<string>(), true,
            new[]
            {
                Change("m1", MutationAction.ReplaceSymbol, "void Foo()", "void Foo() { }"),
                Change("m1", MutationAction.ReplaceSymbol, "void Alt()", "void Alt() { }", scope: "alt1")
            },
            new[] { ScopedMutationId.ForAlternative("alt1", "m1") });
        Stage(store, snapshot);

        string? section = (await _delta.ComposeAsync(Plan(store, next), next)).Section;

        Assert.Contains("- [NOT APPLIED YET] ReplaceSymbol Alt in src/Alt.cs", section);
        Assert.DoesNotContain("Foo", section);
    }

    [Fact]
    public async Task A_need_whose_change_set_cannot_be_read_says_so()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);

        string? section = (await _delta.ComposeAsync(Plan(store, next), next)).Section;

        Assert.Equal(Lines(Intro, "", "Task 1: Add the store", "(its changes could not be read from history)"), section);
    }

    [Fact]
    public async Task The_history_active_task_is_read_from_memory_not_from_its_debounced_save()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        OneChange(store, "Saved");
        await _history.InitializeAsync();
        await _history.BeginTaskAsync(new TaskStartInfo(store.TaskRecordId!.Value, "p", null, null, null, null, null, PromptType.Task, DateTime.UtcNow));
        _history.UpdateGraphSnapshot(Snapshot(
            new[] { Target("m1", "src/A.cs", "Latest", MutationAction.ReplaceSymbol, "void Latest()") },
            Change("m1", MutationAction.ReplaceSymbol, "void Latest()", "void Latest() { }", MutationState.Applied)));

        string? section = (await _delta.ComposeAsync(Plan(store, next), next)).Section;

        Assert.Contains("- [ALREADY APPLIED] ReplaceSymbol Latest in src/A.cs", section);
        Assert.DoesNotContain("Saved", section);
        Assert.Empty(_snapshots.Loaded);
    }

    /// <summary>The live staging sessions: a run held by one is read from it, not from history.</summary>
    private sealed class FakeLiveSessions : IPlanRunSessions
    {
        public Dictionary<Guid, TaskGraphSnapshot> Live { get; } = new();

        public event Action<Guid>? RunChanged { add { } remove { } }
        public IReadOnlyList<MutationItemState>? ItemsOf(Guid runId) => null;
        public Task<TaskGraphSnapshot?> SnapshotOfAsync(Guid runId) => System.Threading.Tasks.Task.FromResult(Live.GetValueOrDefault(runId));
        public bool RejectOpen(Guid runId) => false;
        public bool RestoreRejected(Guid runId) => false;
        public void SetApplyBlockedReason(Guid runId, string? reason) { }
        public void SetConflictHints(Guid runId, IReadOnlyDictionary<string, string>? hints) { }
        public IReadOnlyList<AppliedEdit> AppliedEditsOf(Guid runId) => Array.Empty<AppliedEdit>();
        public void FollowAppliedEdits(Guid runId, IReadOnlyList<AppliedEdit> edits) { }
        public void SetEarlierTaskNotes(Guid runId, IReadOnlyDictionary<ScopedMutationId, string> notes) { }
        public void Remove(Guid runId) { }
    }

    [Fact]
    public async Task A_needed_task_with_a_live_session_is_read_from_it_not_from_history()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        OneChange(store, "Saved");
        _live.Live[store.TaskRecordId!.Value] = Snapshot(
            new[] { Target("m1", "src/A.cs", "Live", MutationAction.ReplaceSymbol, "void Live()") },
            Change("m1", MutationAction.ReplaceSymbol, "void Live()", "void Live() { }"));

        string? section = (await _delta.ComposeAsync(Plan(store, next), next)).Section;

        Assert.Contains("void Live() { }", section);
        Assert.DoesNotContain("Saved", section);
        Assert.Empty(_snapshots.Loaded);
    }

    [Fact]
    public async Task The_fingerprint_names_each_change_sent_with_its_state_and_content()
    {
        var store = Task(0, "Add the store", PlanTaskStatus.Staged);
        var next = Task(1, "Use the store", PlanTaskStatus.Pending, store);
        Stage(store, Snapshot(
            new[]
            {
                Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "void Foo()"),
                Target("m2", "src/A.cs", "Bar", MutationAction.ReplaceSymbol, "void Bar()"),
                Target("m3", "src/A.cs", "Baz", MutationAction.ReplaceSymbol, "void Baz()")
            },
            Change("m1", MutationAction.ReplaceSymbol, "void Foo()", "void Foo() { }"),
            Change("m2", MutationAction.ReplaceSymbol, "void Bar()", "void Bar() { }", MutationState.Applied),
            Change("m3", MutationAction.ReplaceSymbol, "void Baz()", "void Baz() { }", rejected: true)));

        var first = await _delta.ComposeAsync(Plan(store, next), next);
        var again = await _delta.ComposeAsync(Plan(store, next), next);

        // Only what the section carries: the rejected change is neither sent nor fingerprinted.
        Assert.NotNull(first.Section);
        var received = first.Received!;
        Assert.Equal(new[] { ("m1", "Pending"), ("m2", "Applied") }, received.Changes.Select(c => (c.MutationId, c.State)));
        Assert.All(received.Changes, c => Assert.Equal(store.Id, c.NeededTaskId));
        Assert.All(received.Changes, c => Assert.Equal(ScopedMutationId.DirectScope, c.ScopeId));
        Assert.NotEqual(received.Changes[0].ContentHash, received.Changes[1].ContentHash);
        Assert.Equal(received.Hash, again.Received!.Hash); // the same changes give the same hash

        // A changed code, or the same change applied since, gives another hash.
        Stage(store, Snapshot(
            new[] { Target("m1", "src/A.cs", "Foo", MutationAction.ReplaceSymbol, "void Foo()") },
            Change("m1", MutationAction.ReplaceSymbol, "void Foo()", "void Foo() { Run(); }")));
        var changed = (await _delta.ComposeAsync(Plan(store, next), next)).Received!;
        Assert.NotEqual(received.Changes[0].ContentHash, changed.Changes[0].ContentHash);
        Assert.NotEqual(received.Hash, changed.Hash);
    }

    [Fact]
    public async Task The_symbols_the_changes_sent_provide_are_collected_discarded_and_indirect_ones_left_out()
    {
        var a = Task(0, "A", PlanTaskStatus.Staged);
        var b = Task(1, "B", PlanTaskStatus.Staged, a);
        var c = Task(2, "C", PlanTaskStatus.Pending, b);
        OneChange(a, "FromIndirectNeed");
        Stage(b, Snapshot(
            new[]
            {
                Target("m1", "src/TextSlug.cs", "TextSlug.cs", MutationAction.CreateFile, ""), // named by its file, no provides: as models often do
                Target("m2", "src/B.cs", "Kept", MutationAction.InsertBefore, "void Foo()"),
                Target("m3", "src/B.cs", "Discarded", MutationAction.InsertBefore, "void Foo()") with { Provides = new[] { "AlsoDiscarded" } },
                Target("m4", "src/B.cs", "Removed", MutationAction.DeleteSymbol, "void Removed()")
            },
            Change("m1", MutationAction.CreateFile, "", "namespace X;\npublic static class TextSlug { }\ninternal sealed record SlugOptions(int Max);"),
            Change("m2", MutationAction.InsertBefore, "void Foo()", "void Kept() { }"),
            Change("m3", MutationAction.InsertBefore, "void Foo()", "void Discarded() { }", rejected: true),
            Change("m4", MutationAction.DeleteSymbol, "void Removed()", null)));

        var result = await _delta.ComposeAsync(Plan(a, b, c), c);

        // A new file provides the types its code declares.
        Assert.Equal(new[] { "TextSlug.cs", "TextSlug", "SlugOptions", "Kept" }, result.ProvidedSymbols);
    }

    private sealed class FakeSnapshots : IPlanTaskSnapshotSource
    {
        public Dictionary<Guid, TaskGraphSnapshot> Saved { get; } = new();
        public List<Guid> Loaded { get; } = new();

        public Task<TaskGraphSnapshot?> LoadAsync(Guid taskRecordId, CancellationToken ct = default)
        {
            Loaded.Add(taskRecordId);
            return System.Threading.Tasks.Task.FromResult(Saved.GetValueOrDefault(taskRecordId));
        }
    }
}
