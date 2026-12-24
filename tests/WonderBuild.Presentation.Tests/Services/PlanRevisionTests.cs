using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.History;
using WonderBuild.Core.Orchestration.Plans;
using WonderBuild.Core.Plans;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Services;
using Xunit;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PlanRevisionTests
{
    private static readonly DateTime Now = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);

    private static PlannedTask Task(int order, string title, PlanTaskStatus status = PlanTaskStatus.Pending, bool pinned = false, params Guid[] needs) =>
        new(Guid.NewGuid(), order, $"Do {title}.", null, null, needs, false, null, null, status, null, Title: title, ChallengeLevel: "Low", IsPinned: pinned);

    private static PlanRecord Plan(params PlannedTask[] tasks) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Add a cache", Now, Now, "Flash", "Low", true, tasks, "Moderate", "Core first.", null, PlanState.Draft);

    private static PlanDraftReceived Answer(PlanRevisionRun run, params PlanDraftTask[] tasks) =>
        new(Guid.NewGuid(), Guid.NewGuid(), run.Goal, run.ProfileName, run.ReasoningLevel,
            new PlanDraftOutcome(new PlanDraftSchema(PlanLevel.Moderate, "Revised.", null, tasks), Array.Empty<PlanDraftIssue>(), null),
            Revision: run);

    private static PlanDraftTask Draft(string id, string title, params string[] needs) =>
        new(id, title, $"Model's {title}.", null, needs, PlanLevel.Low, Check: $"Try {title}.");

    [Fact]
    public void Prepare_SendsThePlanByPositionWithPinsAndNotes()
    {
        var store = Task(0, "Store", PlanTaskStatus.Applied);
        var use = Task(1, "Use", pinned: true, needs: store.Id);
        var docs = Task(2, "Docs");
        var plan = Plan(store, use, docs);

        var run = PlanRevision.Prepare(plan, "Add tests", new Dictionary<Guid, string> { [docs.Id] = "Shorter." });

        Assert.Equal(new[] { store.Id, use.Id }.ToHashSet(), run.PinnedTaskIds);
        Assert.Equal(docs.Id, run.TaskIdsBySentId["t3"]);
        Assert.Contains("PINNED (return unchanged, same id; they may only gain or lose needs on removed tasks): t1, t2.", Text(run));
        Assert.Contains("- plan: Add tests", Text(run));
        Assert.Contains("- t3: Shorter.", Text(run));
        Assert.Contains("\"needs\":[\"t1\"]", Text(run));
    }

    [Fact]
    public void Prepare_SendsTheNewFilesThatAreStillListed()
    {
        var task = Task(0, "Cache") with
        {
            ExpectedFiles = new[] { "src/Cache.cs", "src/Existing.cs" },
            NewFiles = new[] { "src/Cache.cs", "src/RemovedByTheUser.cs" }
        };

        var run = PlanRevision.Prepare(Plan(task), "Add tests.", new Dictionary<Guid, string>());

        Assert.Contains("\"creates\":[\"src/Cache.cs\"]", Text(run));
        Assert.DoesNotContain("RemovedByTheUser", Text(run));
    }

    [Fact]
    public void Prepare_SendsEachTasksCheck_AndAKeptTaskKeepsItsOwn()
    {
        var store = Task(0, "Store", pinned: true) with { Check = "Run the app: the cache file appears." };
        var use = Task(1, "Use") with { Check = "Open a file twice: the second open is instant." };
        var plan = Plan(store, use);

        var run = PlanRevision.Prepare(plan, "Rewrite Use", new Dictionary<Guid, string>());
        Assert.Contains("\"check\":\"Run the app: the cache file appears.\"", Text(run));
        Assert.Contains("\"check\":\"Open a file twice: the second open is instant.\"", Text(run));

        var answer = Answer(run, Draft("t1", "Store rewritten anyway"), Draft("t2", "Use rewritten", "t1"));
        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(answer, plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal("Run the app: the cache file appears.", revised.Tasks[0].Check); // kept as is: restored in code
        Assert.Equal("Try Use rewritten.", revised.Tasks[1].Check); // rewritten: the model's new check
    }

    [Fact]
    public void Prepare_NeedsANote()
    {
        Assert.Throws<InvalidOperationException>(() => PlanRevision.Prepare(Plan(Task(0, "A")), " ", new Dictionary<Guid, string>()));
    }

    [Fact]
    public void Apply_RestoresPinnedTasksAndTakesTheModelsChangesForTheRest()
    {
        var store = Task(0, "Store", PlanTaskStatus.Applied);
        var use = Task(1, "Use", needs: store.Id);
        var plan = Plan(store, use);
        var run = PlanRevision.Prepare(plan, "Split Use into two", new Dictionary<Guid, string>());

        var answer = Answer(run, Draft("t1", "Store renamed by the model"), Draft("t2", "Use part 1", "t1"), Draft("t3", "Use part 2", "t2"));
        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(answer, plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(plan.Id, revised.RevisedFromPlanId);
        Assert.Equal(3, revised.Tasks.Count);
        var kept = revised.Tasks[0];
        Assert.Equal((store.Id, "Store", PlanTaskStatus.Applied), (kept.Id, kept.Title, kept.Status));
        Assert.Equal(new[] { "Use part 1", "Use part 2" }, revised.Tasks.Skip(1).Select(t => t.Title));
        Assert.Equal(new[] { store.Id }, revised.Tasks[1].DependsOn);
    }

    // The planner sends no profile or reasoning level, so a re-plan once reset the ones set on every task it rewrote.
    [Fact]
    public void Apply_KeepsTheProfileAndReasoningSetOnATaskTheModelRewrote()
    {
        var use = Task(0, "Use") with { ProfileName = "Opus", ReasoningLevel = "high" };
        var plan = Plan(use);
        var run = PlanRevision.Prepare(plan, "Split Use into two", new Dictionary<Guid, string>());

        var answer = Answer(run, Draft("t1", "Use part 1"), Draft("t2", "Use part 2", "t1"));
        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(answer, plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(("Use part 1", "Opus", "high"), (revised.Tasks[0].Title, revised.Tasks[0].ProfileName, revised.Tasks[0].ReasoningLevel));
        Assert.Equal((null, null), (revised.Tasks[1].ProfileName, revised.Tasks[1].ReasoningLevel)); // a new task has none
    }

    [Fact]
    public void Apply_KeepsTasksThatRanFirstWithTheirNeeds_WhateverTheModelDidWithThem()
    {
        var store = Task(0, "Store", PlanTaskStatus.Applied);
        var use = Task(1, "Use", PlanTaskStatus.Applied, needs: store.Id);
        var docs = Task(2, "Docs");
        var plan = Plan(store, use, docs);
        var run = PlanRevision.Prepare(plan, "Reshape the docs", new Dictionary<Guid, string>());

        // The model moves the ran tasks behind a new one, rewires t2 onto it, and leaves t1 out; the new task needs t2.
        var answer = Answer(run, Draft("t3", "Docs reshaped"), Draft("t2", "Use", "t3"), Draft("t4", "Examples", "t2"));
        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(answer, plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(new[] { "Store", "Use", "Docs reshaped", "Examples" }, revised.Tasks.Select(t => t.Title));
        Assert.Equal(new[] { 0, 1, 2, 3 }, revised.Tasks.Select(t => t.Order));
        Assert.Equal(new[] { store.Id }, revised.Tasks[1].DependsOn);
        Assert.Equal(new[] { use.Id }, revised.Tasks[3].DependsOn);
        Assert.All(revised.Tasks.Take(2), t => Assert.Null(t.Warnings));
    }

    [Fact]
    public void Apply_PutsBackAPinnedTaskTheModelDropped()
    {
        var pinned = Task(0, "Pinned", pinned: true);
        var other = Task(1, "Other");
        var plan = Plan(pinned, other);
        var run = PlanRevision.Prepare(plan, "Drop what is not needed", new Dictionary<Guid, string>());

        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(Answer(run, Draft("t2", "Other only")), plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(new[] { "Other only", "Pinned" }, revised.Tasks.Select(t => t.Title));
        Assert.Contains(revised.Tasks[1].Warnings!, w => w.Contains("left this pinned task out"));
    }

    // A kept unpinned task gets a new id; the dropped pinned task came back needing the old one, so the need was cut
    // with a false "a task it depended on was removed" warning.
    [Fact]
    public void Apply_PutsBackAPinnedTaskTheModelDropped_NeedingTheNewIdOfAKeptTask()
    {
        var store = Task(0, "Store");
        var use = Task(1, "Use", pinned: true, needs: store.Id);
        var plan = Plan(store, use);
        var run = PlanRevision.Prepare(plan, "Reword Store", new Dictionary<Guid, string>());

        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(Answer(run, Draft("t1", "Store reworded")), plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(new[] { "Store reworded", "Use" }, revised.Tasks.Select(t => t.Title));
        Assert.NotEqual(store.Id, revised.Tasks[0].Id);
        Assert.Equal(new[] { revised.Tasks[0].Id }, revised.Tasks[1].DependsOn);
        Assert.Equal(new[] { "The re-plan left this pinned task out; it was kept." }, revised.Tasks[1].Warnings);
    }

    [Fact]
    public void Apply_PutsBackPinnedTasksTheModelDroppedInTheirPreviousOrder()
    {
        var tasks = Enumerable.Range(0, 6).Select(i => Task(i, $"Pinned {i}", pinned: true)).ToList();
        var plan = Plan(tasks.Append(Task(6, "Other")).ToArray());
        var run = PlanRevision.Prepare(plan, "Drop what is not needed", new Dictionary<Guid, string>());

        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(Answer(run, Draft("t7", "Other only")), plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(new[] { "Other only" }.Concat(tasks.Select(t => t.Title!)), revised.Tasks.Select(t => t.Title));
    }

    [Fact]
    public void Apply_GivesARestoredTaskOnlyThisRePlansWarnings()
    {
        var pinned = Task(0, "Pinned", pinned: true) with
        {
            Warnings = new[] { "Run failed: timeout.", "The re-plan left this pinned task out; it was kept.", "Dependencies changed by the re-plan: a task it depended on was removed." }
        };
        var other = Task(1, "Other");
        var plan = Plan(pinned, other);
        var run = PlanRevision.Prepare(plan, "Drop what is not needed", new Dictionary<Guid, string>());

        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(Answer(run, Draft("t2", "Other only")), plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(new[] { "Run failed: timeout.", "The re-plan left this pinned task out; it was kept." }, revised.Tasks[1].Warnings);
    }

    [Fact]
    public void Apply_DropsNeedsOnTasksThatNoLongerComeFirst()
    {
        var first = Task(0, "First");
        var second = Task(1, "Second", pinned: true, needs: first.Id);
        var plan = Plan(first, second);
        var run = PlanRevision.Prepare(plan, "Remove the first task", new Dictionary<Guid, string>());

        // The model keeps t2 but drops t1; the pinned original still needed it.
        var answer = Answer(run, Draft("t2", "Second"));
        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(answer, plan.SessionId, Now, plan.Id), plan, run);

        var task = revised.Tasks.Single();
        Assert.Equal(second.Id, task.Id);
        Assert.Empty(task.DependsOn!);
    }

    [Theory]
    [InlineData("TopDown")]
    [InlineData(null)]
    public void Apply_KeepsTheGraphDirectionThePreviousPlanHad(string? orientation)
    {
        var plan = Plan(Task(0, "A"), Task(1, "B")) with { GraphLayoutOrientation = orientation };
        var run = PlanRevision.Prepare(plan, "Change it", new Dictionary<Guid, string>());

        var revised = PlanRevision.Apply(PlanDraftMapper.ToDraft(Answer(run, Draft("t1", "A"), Draft("t2", "B")), plan.SessionId, Now, plan.Id), plan, run);

        Assert.Equal(orientation, revised.GraphLayoutOrientation);
    }

    [Fact]
    public void Apply_KeepsTheBookmarkOnlyWhenItsTaskIsKept()
    {
        var ran = Task(0, "A", PlanTaskStatus.Applied); // a task that ran is always pinned: it keeps its id
        var pending = Task(1, "B");
        var change = ScopedMutationId.Direct("m1");
        PlanRecord Revise(PlannedTask bookmarked)
        {
            var plan = Plan(ran, pending) with { BookmarkedChange = PlanChangeBookmark.For(bookmarked.Id, change) };
            var run = PlanRevision.Prepare(plan, "Change it", new Dictionary<Guid, string>());
            return PlanRevision.Apply(PlanDraftMapper.ToDraft(Answer(run, Draft("t1", "A"), Draft("t2", "B")), plan.SessionId, Now, plan.Id), plan, run);
        }

        Assert.Equal(PlanChangeBookmark.For(ran.Id, change), Revise(ran).BookmarkedChange);
        Assert.Null(Revise(pending).BookmarkedChange);
    }

    private static string Text(PlanRevisionRun run) => PlanDraftingPhase.BuildRevisionSection(TestPrompts.Catalog, run.Revision);
}
