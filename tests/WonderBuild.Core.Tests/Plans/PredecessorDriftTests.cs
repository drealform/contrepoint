using WonderBuild.Core.History;
using WonderBuild.Core.Plans;

namespace WonderBuild.Core.Tests.Plans;

public sealed class PredecessorDriftTests
{
    private static readonly MutationTarget[] Targets =
    {
        new("m1", "src/A.cs", "Describe m1", "Foo", MutationAction.ReplaceSymbol, "void Foo()"),
        new("m2", "src/B.cs", "Describe m2", "Bar", MutationAction.ReplaceSymbol, "void Bar()")
    };

    private static readonly PlannedTask Needed = new(Guid.NewGuid(), 0, "A", null, null, null, false, null, null, PlanTaskStatus.Staged, Guid.NewGuid());
    private static readonly PlannedTask User = new(Guid.NewGuid(), 1, "B", null, null, new[] { Needed.Id }, false, null, null, PlanTaskStatus.Pending, null);
    private static readonly PlanRecord Plan = new(Guid.NewGuid(), Guid.NewGuid(), "Goal", DateTime.UtcNow, DateTime.UtcNow, null, null, false, new[] { Needed, User });

    private static MutationOverlay Change(string id, string code = "void Foo() { }", MutationState state = MutationState.Pending, bool rejected = false, bool markedDone = false) =>
        new(ScopedMutationId.DirectScope, id, state, MutationAction.ReplaceSymbol, $"void {(id == "m1" ? "Foo" : "Bar")}()", code, rejected, null) { IsMarkedDone = markedDone };

    private static TaskGraphSnapshot Snapshot(params MutationOverlay[] changes) =>
        new(new ChangeSet("Moderate", "notes", false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), Targets),
            "raw", null, Array.Empty<string>(), true, changes, Array.Empty<ScopedMutationId>());

    /// <summary>What the using task received when it started: m1 not applied yet (m2 was discarded then, so not sent).</summary>
    private static PredecessorFingerprint Received() =>
        PredecessorDeltaPrompt.ComposeWithFingerprint(Plan, new[] { new PredecessorChangeSet(Needed, Snapshot(Change("m1"), Change("m2", rejected: true))) }).Received!;

    public enum Final { Unchanged, Discarded, Changed, Unseen, MarkedDone, Applied }

    [Theory]
    [InlineData(Final.Unchanged, null, null)]
    [InlineData(Final.Applied, null, null)]
    [InlineData(Final.Discarded, PredecessorDriftKind.Discarded, "Task 1's change Foo in src/A.cs was discarded after this task used it.")]
    [InlineData(Final.Changed, PredecessorDriftKind.Changed, "Task 1's change Foo in src/A.cs changed after this task used it.")]
    [InlineData(Final.Unseen, PredecessorDriftKind.Unseen, "Task 1's change Bar in src/B.cs was added after this task started; it never saw it.")]
    [InlineData(Final.MarkedDone, PredecessorDriftKind.MarkedDone, "Task 1's change Foo in src/A.cs was marked done without being applied: check the file has it.")]
    public void Each_change_is_compared_with_what_the_task_received(Final final, PredecessorDriftKind? kind, string? text)
    {
        var snapshot = final switch
        {
            Final.Discarded => Snapshot(Change("m1", rejected: true), Change("m2", rejected: true)),
            Final.Changed => Snapshot(Change("m1", code: "void Foo() { Other(); }"), Change("m2", rejected: true)),
            Final.Unseen => Snapshot(Change("m1"), Change("m2")),
            Final.MarkedDone => Snapshot(Change("m1", state: MutationState.Applied, markedDone: true), Change("m2", rejected: true)),
            Final.Applied => Snapshot(Change("m1", state: MutationState.Applied), Change("m2", rejected: true)),
            _ => Snapshot(Change("m1"), Change("m2", rejected: true))
        };

        var causes = PredecessorDrift.Compare(Received(), Needed.Id, 1, snapshot);

        if (kind == null)
        {
            Assert.Empty(causes);
            return;
        }

        var cause = Assert.Single(causes);
        Assert.Equal(kind, cause.Kind);
        Assert.Equal(text, cause.Text);
        Assert.Equal(kind != PredecessorDriftKind.MarkedDone, cause.IsStale);
    }

    [Fact]
    public void A_Manual_change_done_by_the_user_is_no_drift()
    {
        static MutationOverlay Manual(MutationState state, bool done) => new(ScopedMutationId.DirectScope, "m1", state, MutationAction.Manual, "", "1. Add it.", false, null) { IsMarkedDone = done };
        var received = PredecessorDeltaPrompt.ComposeWithFingerprint(Plan, new[] { new PredecessorChangeSet(Needed, Snapshot(Manual(MutationState.Pending, done: false))) }).Received!;

        Assert.Empty(PredecessorDrift.Compare(received, Needed.Id, 1, Snapshot(Manual(MutationState.Applied, done: true))));
    }

    [Fact]
    public void A_file_that_received_predecessor_changes_has_a_conflict_hint_naming_them()
    {
        var user = User with { ReceivedPredecessors = Received() };

        var hints = PredecessorDrift.ConflictHints(Plan with { Tasks = new[] { Needed, user } }, user);

        Assert.Equal("This file also has task 1's change Foo: check it was applied as generated.", Assert.Single(hints).Value);
        Assert.True(hints.ContainsKey("SRC/A.cs"));
    }

    [Theory]
    [InlineData(MutationAction.ReplaceSymbol, "src/A.cs", "Foo", "Also changed by task 1: check that its lines are still there")]
    [InlineData(MutationAction.ReplaceSymbol, "SRC\\A.cs", "Store.Foo(int)", "Also changed by task 1: check that its lines are still there")]
    [InlineData(MutationAction.DeleteSymbol, "src/A.cs", "Foo", "Also changed by task 1: check that its code may go")]
    [InlineData(MutationAction.ReplaceFile, "src/A.cs", "A.cs", "Also changed by task 1: check that its lines are still there")]
    [InlineData(MutationAction.ReplaceSymbol, "src/A.cs", "Bar", null)]    // another member
    [InlineData(MutationAction.ReplaceSymbol, "src/B.cs", "Foo", null)]    // another file
    [InlineData(MutationAction.InsertBefore, "src/A.cs", "Foo", null)]     // replaces nothing
    [InlineData(MutationAction.ReplaceBlock, "src/A.cs", "Foo", null)]     // its anchor holds the lines it replaces
    public void A_change_replacing_what_an_earlier_task_changed_has_a_note(MutationAction action, string file, string symbol, string? note)
    {
        var user = User with
        {
            ReceivedPredecessors = new PredecessorFingerprint("h", new[]
            {
                new ReceivedPredecessorChange(Needed.Id, ScopedMutationId.DirectScope, "m1", "Pending", "c", "src/A.cs", "Foo", nameof(MutationAction.ReplaceSymbol))
            })
        };
        var change = new MutationItemState { Id = ScopedMutationId.Direct("n1"), FilePath = file, Action = action, TargetSymbol = symbol, Anchor = "" };

        var notes = PredecessorDrift.SharedMemberNotes(Plan with { Tasks = new[] { Needed, user } }, user, new[] { change });

        Assert.Equal(note, notes.GetValueOrDefault(change.Id));
    }

    [Theory]
    [InlineData(nameof(MutationAction.InsertBefore))] // code put before Foo, not in it
    [InlineData(null)]                                // a record saved before the action was kept
    public void An_earlier_change_that_replaced_no_code_of_the_member_gives_no_note(string? earlierAction)
    {
        var user = User with
        {
            ReceivedPredecessors = new PredecessorFingerprint("h", new[]
            {
                new ReceivedPredecessorChange(Needed.Id, ScopedMutationId.DirectScope, "m1", "Pending", "c", "src/A.cs", "Foo", earlierAction)
            })
        };
        var change = new MutationItemState { Id = ScopedMutationId.Direct("n1"), FilePath = "src/A.cs", Action = MutationAction.ReplaceSymbol, TargetSymbol = "Foo", Anchor = "" };

        Assert.Empty(PredecessorDrift.SharedMemberNotes(Plan with { Tasks = new[] { Needed, user } }, user, new[] { change }));
    }
}
