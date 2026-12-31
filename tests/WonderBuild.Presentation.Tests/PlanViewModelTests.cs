using System.Collections.ObjectModel;
using WonderBuild.Core.History;
using WonderBuild.Core.Orchestration.Plans;
using WonderBuild.Core.Plans;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

public sealed class PlanViewModelTests : IDisposable
{
    private readonly EphemeralInMemorySessionRepository _store = new("test");
    private readonly FakeDrafts _drafts = new();
    private readonly FakeExecutor _executor = new();
    private readonly PlanCoordinator _plans;
    private readonly PlanViewModel _vm;
    private readonly Guid _session = Guid.NewGuid();
    private readonly FakeHistory _history;

    public PlanViewModelTests()
    {
        _plans = new PlanCoordinator(_store, _executor, new NoSessions(), _executor, new NoPredecessorDelta(),
            new FixedPlanStartPolicy(new SequentialStartPolicy()), new NoPlanCompletionCheck());
        _history = new FakeHistory(_session);
        _vm = new PlanViewModel(_plans, new PlanDrafts(_store, _plans), _drafts, new ImmediateDispatcher(), _history, new ObservableCollection<string> { "Flash", "Pro" }, TestSettings.NewManager(), saveDelay: TimeSpan.FromMilliseconds(25));
    }

    public void Dispose()
    {
        _vm.Dispose();
        _plans.Dispose();
    }

    /// <summary>Waits for the work the view model's event handlers started (session switch, open, delete, saves).</summary>
    private Task SettledAsync(PlanViewModel? vm = null) => (vm ?? _vm).WhenSettledAsync().WaitAsync(TimeSpan.FromSeconds(30));

    private static PlanDraftSchema ThreeTasks() => new(
        PlanLevel.Moderate,
        "Core first, then the coordinator, then tests.",
        new[]
        {
            new PlanChallengeItem(PlanChallengeCategory.EdgeCase, "Eviction during a run.", ChallengeSeverity.Major),
            new PlanChallengeItem(PlanChallengeCategory.Alternative, "Use MemoryCache.", ChallengeSeverity.Minor)
        },
        new[]
        {
            new PlanDraftTask("t1", "Cache store", "Add OutlineCache.", new[] { "src/Core/OutlineCache.cs" }, null, PlanLevel.Low, null),
            new PlanDraftTask("t2", "Use it", "Read outlines through OutlineCache.", new[] { "src/App/Coordinator.cs" }, new[] { "t1" }, PlanLevel.Complex, null),
            new PlanDraftTask("t3", "Tests", "Test OutlineCache.", null, new[] { "t1" }, PlanLevel.Low, null)
        });

    private async Task<PlanDraftReceived> ReceiveAsync(PlanDraftSchema draft)
    {
        var received = new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Add an outline cache", "Flash", "Low",
            new PlanDraftOutcome(draft, Array.Empty<PlanDraftIssue>(), null));
        await _drafts.RaiseAsync(received, _vm, () => _vm.HasPlan);
        return received;
    }

    [Fact]
    public async Task Remove_task_announces_the_task_while_it_is_still_in_the_plan()
    {
        await ReceiveAsync(ThreeTasks());
        var third = _vm.Tasks[2];
        Guid? removed = null;
        bool stillThere = false;
        _vm.TaskRemovedByUser += id => (removed, stillThere) = (id, _vm.Tasks.Any(t => t.Id == id));

        third.RemoveCommand.Execute(null);

        Assert.Equal(third.Id, removed);
        Assert.True(stillThere);
        Assert.DoesNotContain(third, _vm.Tasks);
    }

    [Fact]
    public async Task An_accepted_answer_opens_as_a_saved_draft()
    {
        var received = await ReceiveAsync(ThreeTasks());

        Assert.True(_vm.IsDraft);
        Assert.Equal(new[] { 1, 2, 3 }, _vm.Tasks.Select(t => t.Number));
        Assert.Equal(new[] { "1. Cache store" }, _vm.Tasks[1].Needs.Where(n => n.IsSelected).Select(n => n.Label));
        Assert.Equal(2, _vm.Tasks[2].Needs.Count);
        Assert.True(_vm.Tasks[1].SuggestsStrongerProfile);
        Assert.Single(_vm.Challenges, c => c.IsAlternative);
        Assert.True(_vm.CanApprove);

        var stored = await _store.GetPlanAsync(received.PlanId);
        Assert.Equal(PlanState.Draft, stored!.State);
        Assert.Equal(received.PlanningTaskId, stored.PlanningTaskId);
    }

    [Fact]
    public async Task A_rejected_answer_shows_the_reason_and_no_plan()
    {
        var rejected = new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Goal", null, null,
            new PlanDraftOutcome(null, Array.Empty<PlanDraftIssue>(), "Task 't1' needs 't2', which is not an earlier task."));

        await _drafts.RaiseAsync(rejected, _vm, () => _vm.ErrorMessage != null);

        Assert.False(_vm.HasPlan);
        Assert.Contains("not an earlier task", _vm.ErrorMessage);
    }

    [Fact]
    public async Task A_new_draft_saves_the_last_edits_of_the_draft_it_replaces()
    {
        var first = await ReceiveAsync(ThreeTasks());
        _vm.Tasks[0].Prompt = "Edited just before the next plan arrived.";

        var second = new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Another goal", "Flash", "Low",
            new PlanDraftOutcome(ThreeTasks(), Array.Empty<PlanDraftIssue>(), null));
        await _drafts.RaiseAsync(second, _vm, () => _vm.PlanId == second.PlanId);

        var stored = (await _store.GetPlanAsync(first.PlanId))!;
        Assert.Equal("Edited just before the next plan arrived.", stored.Tasks[0].Prompt);
    }

    [Fact]
    public async Task Typing_in_the_task_editor_does_not_announce_its_position_again()
    {
        await ReceiveAsync(ThreeTasks());
        _vm.Editor.Open(_vm.Tasks[0]);
        var announced = new List<string?>();
        _vm.Editor.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        _vm.Tasks[0].Title = "Cache store, renamed"; // a view that rebuilds on the position would lose focus here
        _vm.Tasks[0].Prompt = "Edited prompt.";
        Assert.DoesNotContain(nameof(PlanTaskEditorViewModel.PositionText), announced);

        _vm.AddTask(); // "Task 1 of 3" becomes "Task 1 of 4"
        Assert.Contains(nameof(PlanTaskEditorViewModel.PositionText), announced);
        Assert.Equal("Task 1 of 4 · t1", _vm.Editor.PositionText);
    }

    [Fact]
    public async Task Only_a_pending_task_the_user_kept_shows_as_kept()
    {
        await ReceiveAsync(ThreeTasks());
        var task = _vm.Tasks[0];
        Assert.False(task.IsKeptByUser);

        task.IsKept = true;
        Assert.True(task.IsKeptByUser);
    }

    [Fact]
    public async Task The_keep_hint_says_what_a_replan_does_with_the_task_and_its_note()
    {
        await ReceiveAsync(ThreeTasks());
        var task = _vm.Tasks[0];
        var changed = new List<string?>();
        task.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Assert.Contains("may rewrite or remove", task.KeptHint);

        task.IsKept = true;
        Assert.Contains(nameof(PlanTaskItemViewModel.KeptHint), changed);
        Assert.Contains("restores its title, prompt, files and profile", task.KeptHint);

        changed.Clear();
        task.Note = "split it in two";
        Assert.Contains(nameof(PlanTaskItemViewModel.KeptHint), changed);
        Assert.Contains("the note can't change it", task.KeptHint);
    }

    [Fact]
    public async Task The_profile_picker_offers_the_plan_default_first_and_follows_the_profiles()
    {
        await ReceiveAsync(ThreeTasks());
        var task = _vm.Tasks[0];

        Assert.Equal(new[] { PlanTaskItemViewModel.PlanDefaultProfile, "Flash", "Pro" }, _vm.ProfileChoices);
        Assert.Equal(PlanTaskItemViewModel.PlanDefaultProfile, task.ProfileChoice); // no profile of its own

        task.ProfileChoice = "Pro";
        Assert.Equal("Pro", task.ProfileName);
        task.ProfileChoice = PlanTaskItemViewModel.PlanDefaultProfile;
        Assert.Null(task.ProfileName);

        _vm.AvailableProfiles.Add("Max");
        Assert.Equal("Max", _vm.ProfileChoices[^1]);
    }

    [Fact]
    public async Task Edits_are_saved_on_the_draft()
    {
        var received = await ReceiveAsync(ThreeTasks());

        _vm.Tasks[0].Prompt = "Add OutlineCache with a size limit.";
        _vm.Tasks[2].ProfileName = "Pro";
        _vm.Approach = "Edited approach.";
        await _vm.FlushAsync();

        var stored = (await _store.GetPlanAsync(received.PlanId))!;
        Assert.Equal("Add OutlineCache with a size limit.", stored.Tasks[0].Prompt);
        Assert.Equal("Pro", stored.Tasks[2].ProfileName);
        Assert.Equal("Edited approach.", stored.Approach);
        Assert.Equal(PlanState.Draft, stored.State);
    }

    [Fact]
    public async Task The_move_buttons_say_what_they_do_and_why_they_cannot_run()
    {
        await ReceiveAsync(ThreeTasks()); // 2 and 3 need 1
        var (store, useIt, tests) = (_vm.Tasks[0], _vm.Tasks[1], _vm.Tasks[2]);

        Assert.Equal(new[] { "▲ Run earlier", "▼ Run later", "✕ Remove task" }, store.DraftActions.Select(a => a.Label));
        Assert.Equal("Runs this task earlier in the plan.\nNot now: it is the first task.", store.MoveUpHint);
        Assert.Equal("Runs this task later in the plan.\nNot now: task 2 depends on this task.", store.MoveDownHint);
        Assert.Equal("Runs this task earlier in the plan.\nNot now: it depends on task 1.", useIt.MoveUpHint);
        Assert.Equal("Runs this task later in the plan.", useIt.MoveDownHint);
        Assert.Equal("Runs this task later in the plan.\nNot now: it is the last task.", tests.MoveDownHint);
        Assert.Equal(new[] { store.MoveUpHint, store.MoveDownHint }, store.DraftActions.Take(2).Select(a => a.Hint));

        var before = store.DraftActions;
        Assert.Same(before, store.DraftActions); // nothing changed: the views keep their buttons
        var raised = new List<string?>();
        store.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        useIt.Needs.Single().IsSelected = false; // task 2 no longer needs task 1: task 1 may run later

        Assert.True(store.CanMoveDown);
        Assert.Equal("Runs this task later in the plan.", store.MoveDownHint);
        Assert.Contains(nameof(PlanTaskItemViewModel.DraftActions), raised);
        Assert.Equal("Runs this task later in the plan.", store.DraftActions[1].Hint);
        Assert.True(useIt.CanMoveUp);
    }

    [Fact]
    public async Task A_tasks_check_is_shown_edited_and_saved()
    {
        var draft = ThreeTasks();
        draft = draft with { Tasks = draft.Tasks!.Select((t, i) => i == 0 ? t with { Check = " Run the app: outlines load once. " } : t).ToList() };
        var received = await ReceiveAsync(draft);
        var store = _vm.Tasks[0];

        Assert.True(store.HasCheck);
        Assert.Equal("Check: Run the app: outlines load once.", store.CheckText);
        Assert.Equal("Run the app: outlines load once.", ((WonderBuild.Presentation.Abstractions.IPlanTaskNode)store).Check);
        Assert.False(_vm.Tasks[1].HasCheck);
        Assert.Null(((WonderBuild.Presentation.Abstractions.IPlanTaskNode)_vm.Tasks[1]).Check);

        store.Check = "Open a file twice: the second open is instant.";
        _vm.Tasks[1].Check = "   ";
        await _vm.FlushAsync();

        var stored = (await _store.GetPlanAsync(received.PlanId))!;
        Assert.Equal("Open a file twice: the second open is instant.", stored.Tasks[0].Check);
        Assert.Null(stored.Tasks[1].Check);
    }

    [Fact]
    public async Task A_task_cannot_move_above_a_task_it_needs()
    {
        await ReceiveAsync(ThreeTasks());
        var useIt = _vm.Tasks[1];

        Assert.False(useIt.CanMoveUp);

        useIt.Needs.Single().IsSelected = false;
        Assert.True(useIt.CanMoveUp);
        useIt.MoveUp();

        Assert.Equal(new[] { "Use it", "Cache store", "Tests" }, _vm.Tasks.Select(t => t.Title));
        Assert.Empty(_vm.Tasks[0].Needs);
        Assert.Equal(new[] { "1. Use it" }, _vm.Tasks[1].Needs.Select(n => n.Label));
        Assert.Equal(new[] { "2. Cache store" }, _vm.Tasks[2].Needs.Where(n => n.IsSelected).Select(n => n.Label));
    }

    [Fact]
    public async Task Removing_a_task_drops_it_from_the_needs_of_later_tasks()
    {
        var received = await ReceiveAsync(ThreeTasks());

        _vm.Tasks[0].Remove();
        await _vm.FlushAsync();

        Assert.Equal(new[] { 1, 2 }, _vm.Tasks.Select(t => t.Number));
        Assert.All(_vm.Tasks, t => Assert.DoesNotContain(t.Needs, n => n.IsSelected));
        var stored = (await _store.GetPlanAsync(received.PlanId))!;
        Assert.Equal(2, stored.Tasks.Count);
        Assert.All(stored.Tasks, t => Assert.Empty(t.DependsOn!));
    }

    [Fact]
    public async Task Approving_runs_the_edited_tasks_in_order_and_shows_their_progress()
    {
        var received = await ReceiveAsync(ThreeTasks());
        _vm.Tasks[2].Prompt = "Test OutlineCache eviction.";
        _vm.AddTask();
        _vm.Tasks[3].Prompt = "Document the cache.";

        await _vm.ApproveAsync();

        Assert.True(_vm.IsApproved);
        Assert.All(_vm.Tasks, t => Assert.False(t.IsEditable));
        // Every task but the last is told to keep to its step.
        string scoped(string prompt) => PlanTaskPrompt.Compose(prompt, null, hasLaterTasks: true);
        Assert.Equal(new[] { scoped("Add OutlineCache."), scoped("Read outlines through OutlineCache."), scoped("Test OutlineCache eviction."), "Document the cache." }, _executor.Ran);
        Assert.All(_vm.Tasks, t => Assert.Equal(PlanTaskStatus.Applied, t.Status));
        Assert.Equal(PlanState.Approved, (await _store.GetPlanAsync(received.PlanId))!.State);
        Assert.Equal("Flash", _executor.Runs[0].ProfileName);
    }

    [Fact]
    public async Task A_refused_goal_cannot_be_approved()
    {
        var refused = new PlanDraftSchema(PlanLevel.Complex, "Too big for one plan.",
            new[] { new PlanChallengeItem(PlanChallengeCategory.Clarification, "Split by module.", ChallengeSeverity.Major) },
            Array.Empty<PlanDraftTask>());

        await ReceiveAsync(refused);

        Assert.True(_vm.IsRefused);
        Assert.False(_vm.CanApprove);
    }

    [Fact]
    public async Task An_approved_plan_with_unfinished_work_loads_ready_to_resume()
    {
        var plan = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "Left over", title: "Left over") }, sessionId: _session, state: PlanState.Approved);
        await _store.SavePlanAsync(plan);

        await _vm.LoadResumableAsync();
        Assert.True(_vm.CanResume);
        await _vm.ResumeAsync();

        Assert.Equal(new[] { "Left over" }, _executor.Ran);
        Assert.Equal(PlanTaskStatus.Applied, _vm.Tasks.Single().Status);
    }

    [Fact]
    public async Task A_need_label_follows_the_title_of_the_task_it_names()
    {
        await ReceiveAsync(ThreeTasks());

        _vm.Tasks[0].Title = "Outline cache";

        Assert.Equal("1. Outline cache", _vm.Tasks[1].Needs.Single().Label);
        Assert.Equal("1. Outline cache", _vm.Tasks[2].Needs[0].Label);
    }

    [Fact]
    public async Task A_plan_that_could_not_start_a_task_offers_to_continue()
    {
        await ReceiveAsync(ThreeTasks());
        _executor.Busy = true; // a typed prompt is running: the coordinator puts the task back to pending

        await _vm.ApproveAsync();

        Assert.True(_vm.IsApproved);
        Assert.True(_vm.CanResume);
        _executor.Busy = false;
        await _vm.ResumeAsync();
        Assert.Equal(3, _executor.Ran.Count());
        Assert.All(_vm.Tasks, t => Assert.Equal(PlanTaskStatus.Applied, t.Status));
    }

    [Fact]
    public async Task A_draft_cannot_be_approved_while_another_plan_has_work()
    {
        var running = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "Waits", title: "Waits") }, "Running", _session);
        _executor.Busy = true;
        await _plans.StartAsync(running);
        _executor.Busy = false;

        await ReceiveAsync(ThreeTasks());

        Assert.True(_vm.IsDraft);
        Assert.False(_vm.CanApprove);
    }

    [Fact]
    public async Task A_session_change_offers_its_unfinished_plan_but_never_replaces_a_draft()
    {
        var waiting = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "Later", title: "Later") }, "Waiting", _session, PlanState.Approved);
        await _store.SavePlanAsync(waiting);
        int opened = 0;
        _vm.PlanOpened += () => opened++;

        _history.RaiseSessionChanged();
        await SettledAsync();
        Assert.True(_vm.CanResume);
        Assert.Equal(waiting.Id, _vm.PlanId);
        Assert.Equal(0, opened); // loaded, not put in front: the history restore decides what the graph shows

        await ReceiveAsync(ThreeTasks());
        _history.RaiseSessionChanged();
        await SettledAsync();
        Assert.True(_vm.IsDraft);
    }

    [Fact]
    public async Task A_plan_opened_from_history_is_shown_read_only_when_corrected()
    {
        var corrected = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "Old step", title: "Old step") }, "Old", _session, PlanState.Corrected);
        await _store.SavePlanAsync(corrected);

        _history.RequestOpen(corrected.Id);
        await SettledAsync();

        Assert.Equal(corrected.Id, _vm.PlanId);
        Assert.True(_vm.IsReadOnly);
        Assert.False(_vm.CanApprove);
        Assert.All(_vm.Tasks, t => Assert.True(t.IsReadOnly));
    }

    [Fact]
    public async Task A_discarded_draft_is_kept_as_discarded_closes_and_reopens_read_only()
    {
        var received = await ReceiveAsync(ThreeTasks());
        _vm.Tasks[0].Title = "Edited before discard"; // a pending autosave must not write the draft back

        await ((AsyncRelayCommand)_vm.DiscardDraftCommand).ExecuteAsync();

        Assert.False(_vm.HasPlan);
        // Saved Discarded by the coordinator before the command completed; the pending autosave was dropped first.
        Assert.Equal(PlanState.Discarded, (await _store.GetPlanAsync(received.PlanId))!.State);

        _history.RequestOpen(received.PlanId);
        await SettledAsync();
        Assert.Equal(received.PlanId, _vm.PlanId);
        Assert.True(_vm.IsReadOnly);
        Assert.False(_vm.CanApprove);
        Assert.False(_vm.DiscardDraftCommand.CanExecute(null));
    }

    [Fact]
    public async Task Delete_all_tasks_deletes_the_shown_draft_and_closes_it_so_its_autosave_does_not_write_it_back()
    {
        var received = await ReceiveAsync(ThreeTasks());
        Assert.Single(await _store.ListPlansAsync(_session));
        _vm.Tasks[0].Title = "Edited before Delete all"; // a pending autosave

        Assert.Null(await _plans.DeleteSessionPlansAsync(_session));

        await SettledAsync();
        Assert.False(_vm.HasPlan);
        await _vm.FlushAsync(); // an autosave still pending would write the draft back now
        Assert.Null(await _store.GetPlanAsync(received.PlanId));
    }

    [Fact]
    public async Task A_re_plan_replaces_the_draft_with_its_revision_and_keeps_pinned_tasks()
    {
        var original = await ReceiveAsync(ThreeTasks());
        Assert.False(_vm.Revision.CanRevise); // a re-plan needs a note
        _vm.Tasks[0].Prompt = "Add OutlineCache with a size limit.";
        _vm.Tasks[0].IsPinned = true;
        _vm.Tasks[2].Note = "Also cover eviction.";
        Assert.True(_vm.Revision.CanRevise);
        _vm.Revision.Note = "Merge the last two tasks.";
        Assert.True(_vm.Revision.CanRevise);

        _drafts.NextAnswer = run => new PlanDraftSchema(PlanLevel.Moderate, "Merged.", null, new[]
        {
            new PlanDraftTask("t1", "Model rewrote this", "Model's prompt.", null, null, PlanLevel.Low, null),
            new PlanDraftTask("t2", "Use and test", "Use the cache and test eviction.", null, new[] { "t1" }, PlanLevel.Moderate, null)
        });
        await _vm.Revision.ReviseAsync(); // returns once the revision is shown
        Assert.Equal("Add an outline cache", _vm.Goal);
        Assert.Equal(2, _vm.Tasks.Count);

        var sent = _drafts.Revisions.Single();
        string sentText = PlanDraftingPhase.BuildRevisionSection(TestPrompts.Catalog, sent.Revision);
        Assert.Contains("- plan: Merge the last two tasks.", sentText);
        Assert.Contains("- t3: Also cover eviction.", sentText);
        Assert.Contains("Add OutlineCache with a size limit.", sentText); // the unsaved edit was sent

        Assert.True(_vm.IsDraft);
        Assert.Equal("Add OutlineCache with a size limit.", _vm.Tasks[0].Prompt); // pinned: restored, not the model's
        Assert.Equal("Use and test", _vm.Tasks[1].Title);
        Assert.Equal(string.Empty, _vm.Revision.Note);

        var old = (await _store.GetPlanAsync(original.PlanId))!;
        Assert.Equal(PlanState.Corrected, old.State);
        Assert.Equal(original.PlanId, (await _store.GetPlanAsync(_vm.PlanId!.Value))!.RevisedFromPlanId);
    }

    [Fact]
    public async Task Using_an_alternative_re_plans_with_it_as_the_note()
    {
        await ReceiveAsync(ThreeTasks());
        _drafts.NextAnswer = run => new PlanDraftSchema(PlanLevel.Low, "MemoryCache.", null, new[]
        {
            new PlanDraftTask("t1", "Use MemoryCache", "Use MemoryCache.", null, null, PlanLevel.Low, null)
        });

        await _vm.Revision.UseAlternativeAsync(_vm.Challenges.Single(c => c.IsAlternative)); // returns once the revision is shown
        Assert.Single(_vm.Tasks);

        Assert.Contains("Follow this alternative approach instead: Use MemoryCache.", PlanDraftingPhase.BuildRevisionSection(TestPrompts.Catalog, _drafts.Revisions.Single().Revision));
    }

    [Fact]
    public async Task The_draft_is_locked_while_a_re_plan_runs()
    {
        await ReceiveAsync(ThreeTasks());
        var answer = new TaskCompletionSource();
        _drafts.Answering = answer.Task;
        _drafts.NextAnswer = run => new PlanDraftSchema(PlanLevel.Low, "One task.", null, new[]
        {
            new PlanDraftTask("t1", "All of it", "Do all of it.", null, null, PlanLevel.Low, null)
        });
        _vm.Revision.Note = "Merge everything.";

        var revising = _vm.Revision.ReviseAsync();

        Assert.True(_vm.Revision.IsRevising);
        Assert.False(_vm.IsEditable);
        Assert.True(_vm.IsReadOnly);
        Assert.False(_vm.CanApprove);
        Assert.False(_vm.AddTaskCommand.CanExecute(null));
        Assert.All(_vm.Tasks, t => Assert.True(t.IsReadOnly));

        answer.SetResult();
        await revising;

        Assert.False(_vm.Revision.IsRevising);
        Assert.Equal("All of it", Assert.Single(_vm.Tasks).Title); // unlocked only once the revision is shown
        Assert.True(_vm.IsEditable);
        Assert.All(_vm.Tasks, t => Assert.False(t.IsReadOnly));
    }

    [Fact]
    public async Task A_re_plan_while_a_task_runs_says_so_and_keeps_the_plan()
    {
        var original = await ReceiveAsync(ThreeTasks());
        _vm.Revision.Note = "Anything.";

        await _vm.Revision.ReviseAsync(); // NextAnswer is null: the pipeline is busy

        Assert.Equal(original.PlanId, _vm.PlanId);
        Assert.Contains("re-plan when it has finished", _vm.ErrorMessage);
        Assert.False(_vm.Revision.IsRevising);
    }

    [Fact]
    public async Task Marking_a_staged_task_of_a_reopened_plan_settles_it_and_runs_the_next()
    {
        // After a restart: the plan is saved with a staged task and is not the coordinator's active plan.
        var staged = PlanTestData.Task(0, "Staged before the restart", PlanTaskStatus.Staged, taskRecordId: Guid.NewGuid(), title: "Staged");
        var next = PlanTestData.Task(1, "Next", title: "Next");
        var plan = PlanTestData.Plan(new[] { staged, next }, sessionId: _session, state: PlanState.Approved);
        await _store.SavePlanAsync(plan);

        _history.RequestOpen(plan.Id);
        await SettledAsync();
        Assert.Equal(plan.Id, _vm.PlanId);
        Assert.True(_vm.CanResume);

        await _vm.Tasks[0].MarkAppliedAsync();

        Assert.Equal(new[] { "Next" }, _executor.Ran);
        Assert.All(_vm.Tasks, t => Assert.Equal(PlanTaskStatus.Applied, t.Status));
    }

    [Fact]
    public async Task Continue_on_the_holding_task_releases_the_hold_when_the_plan_has_nothing_to_continue()
    {
        var holding = PlanTestData.Task(0, "Holding", PlanTaskStatus.Applied, taskRecordId: Guid.NewGuid(), title: "Holding") with { HoldsForErrors = true };
        var failed = PlanTestData.Task(1, "Failed", PlanTaskStatus.Failed, taskRecordId: Guid.NewGuid(), title: "Failed");
        var waiting = PlanTestData.Task(2, "Waiting", title: "Waiting", needs: new[] { failed });
        var plan = PlanTestData.Plan(new[] { holding, failed, waiting }, sessionId: _session, state: PlanState.Approved);
        await _store.SavePlanAsync(plan);
        await _plans.ActivateAsync(plan.Id);
        _history.RequestOpen(plan.Id);
        await SettledAsync();
        Assert.Equal(plan.Id, _vm.PlanId);

        Assert.False(_vm.CanResume); // the only pending task waits for the failed one
        Assert.True(_vm.Tasks[0].CanContinue);

        await _vm.Tasks[0].ContinueAsync();
        await SettledAsync();

        Assert.False(_vm.Tasks[0].HoldsPlan);
        Assert.Empty(_executor.Ran);
    }

    [Fact]
    public async Task A_plan_held_by_an_armed_change_says_why_and_goes_on_once_the_change_ends()
    {
        _executor.Armed = true;
        await ReceiveAsync(ThreeTasks());

        await _vm.ApproveAsync();
        await SettledAsync();

        Assert.Empty(_executor.Ran);
        Assert.Equal(PlanCoordinator.ArmedChangeHoldReason, _vm.StateText);

        _executor.EndArmed();
        await _plans.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        await SettledAsync();

        Assert.Equal(3, _executor.Runs.Count);
        Assert.Null(_vm.StartHeldReason);
        Assert.NotEqual(PlanCoordinator.ArmedChangeHoldReason, _vm.StateText);
    }

    [Fact]
    public async Task No_task_is_added_once_the_plan_is_approved()
    {
        await ReceiveAsync(ThreeTasks());
        await _vm.ApproveAsync();

        _vm.AddTask();

        Assert.Equal(3, _vm.Tasks.Count);
    }

    [Fact]
    public async Task Continue_is_hidden_while_an_applied_task_is_checked_for_new_errors_and_the_hold_lands_on_it()
    {
        var check = new BlockingErrorCheck();
        _plans.ErrorCheck = check;
        var staged = PlanTestData.Task(0, "Staged", PlanTaskStatus.Staged, taskRecordId: Guid.NewGuid(), title: "Staged");
        var next = PlanTestData.Task(1, "Next", title: "Next");
        var plan = PlanTestData.Plan(new[] { staged, next }, sessionId: _session, state: PlanState.Approved);
        await _store.SavePlanAsync(plan);
        _history.RequestOpen(plan.Id);
        await SettledAsync();
        Assert.Equal(plan.Id, _vm.PlanId);

        var marking = _vm.Tasks[0].MarkAppliedAsync();
        await check.Started.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PlanTaskStatus.Applied, _vm.Tasks[0].Status);
        Assert.False(_vm.CanResume);
        Assert.Equal("Checking for new errors…", _vm.StateText);
        await _plans.ResumeAsync(plan.Id); // nothing starts while the check runs (decision 34), not only no button
        Assert.Empty(_executor.Ran);

        check.Finish("1 new error(s)");
        await marking.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(_vm.Tasks[0].HoldsPlan);
        Assert.Contains(_vm.Tasks[0].RunActions, a => a.Label == "Continue");
        Assert.True(_vm.CanResume);
        Assert.Empty(_executor.Ran);
    }

    /// <summary>The error check of an applied task, answered when the test says so.</summary>
    private sealed class BlockingErrorCheck : IPlanErrorCheck
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;
        public void Finish(string? errors) => _result.SetResult(errors);

        public Task<string?> NewErrorsAfterApplyAsync(Guid planId, Guid taskRecordId)
        {
            _started.TrySetResult();
            return _result.Task;
        }
    }

    [Theory]
    [InlineData(false, PlanTaskStatus.Staged)]  // declined: nothing changes
    [InlineData(true, PlanTaskStatus.Rejected)] // confirmed: nothing was applied, so the task is rejected
    public async Task Rejecting_a_task_asks_first(bool confirmed, PlanTaskStatus expected)
    {
        var confirmation = new FakeConfirmation(confirmed);
        using var vm = new PlanViewModel(_plans, new PlanDrafts(_store, _plans), _drafts, new ImmediateDispatcher(), _history,
            new ObservableCollection<string> { "Flash" }, TestSettings.NewManager(), confirmation: confirmation);
        var staged = PlanTestData.Task(0, "Staged", PlanTaskStatus.Staged, taskRecordId: Guid.NewGuid(), title: "Staged");
        var plan = PlanTestData.Plan(new[] { staged }, sessionId: _session, state: PlanState.Approved);
        await _store.SavePlanAsync(plan);
        _history.RequestOpen(plan.Id);
        await SettledAsync(vm);
        Assert.Equal(plan.Id, vm.PlanId);

        await vm.Tasks[0].RejectTaskAsync();

        Assert.Equal(1, confirmation.Asked);
        Assert.Equal(expected, vm.Tasks[0].Status);
    }

    [Fact]
    public async Task A_task_that_ran_is_always_kept_and_cannot_be_unpinned()
    {
        await ReceiveAsync(ThreeTasks());
        var task = _vm.Tasks[0];
        Assert.True(task.CanChangeKept);
        task.IsKept = true;
        Assert.True(task.IsPinned);

        await _vm.ApproveAsync();

        Assert.True(task.IsKept);
        Assert.False(task.CanChangeKept);
        task.IsKept = false;
        Assert.True(task.IsKept);
    }

    [Fact]
    public async Task A_task_the_user_added_has_no_planner_id_in_the_editor_header()
    {
        await ReceiveAsync(ThreeTasks());
        _vm.AddTask();

        _vm.Editor.Open(_vm.Tasks[^1]);

        Assert.Equal("Task 4 of 4", _vm.Editor.PositionText);
    }

    [Fact]
    public async Task The_editor_walks_the_tasks_and_closes_when_its_task_is_removed()
    {
        await ReceiveAsync(ThreeTasks());
        var editor = _vm.Editor;

        editor.Open(_vm.Tasks[0]);
        Assert.True(editor.IsOpen);
        Assert.Equal("Task 1 of 3 · t1", editor.PositionText);
        Assert.False(editor.PreviousCommand.CanExecute(null));

        editor.Next();
        editor.Next();
        Assert.Same(_vm.Tasks[2], editor.Task);
        Assert.False(editor.NextCommand.CanExecute(null));
        editor.Previous();
        Assert.Same(_vm.Tasks[1], editor.Task);

        _vm.Tasks[2].Remove();
        Assert.Equal("Task 2 of 2 · t2", editor.PositionText);
        _vm.Tasks[1].Remove();
        Assert.False(editor.IsOpen);
    }

    [Fact]
    public async Task The_plan_graph_source_shows_needs_and_raises_structure_changes()
    {
        await ReceiveAsync(ThreeTasks());
        IPlanGraphSource source = _vm;
        int changes = 0;
        source.StructureChanged += () => changes++;

        Assert.Equal(new[] { source.TaskNodes[0].Id }, source.TaskNodes[1].NeedIds);
        Assert.Equal(2, source.RootChallenges.Count);

        _vm.Tasks[2].Remove();
        Assert.Equal(1, changes);
        Assert.Equal(2, source.TaskNodes.Count);
    }

    [Fact]
    public async Task A_drafts_graph_direction_is_saved_with_the_draft_without_rebuilding_the_graph()
    {
        var received = await ReceiveAsync(ThreeTasks());
        IPlanGraphSource source = _vm;
        Assert.Null(source.GraphLayoutOrientation);
        int changes = 0;
        source.StructureChanged += () => changes++;

        source.SetGraphLayoutOrientation("TopDown");
        await _vm.FlushAsync();

        Assert.Equal("TopDown", source.GraphLayoutOrientation);
        Assert.Equal(0, changes);
        var stored = (await _store.GetPlanAsync(received.PlanId))!;
        Assert.Equal(PlanState.Draft, stored.State);
        Assert.Equal("TopDown", stored.GraphLayoutOrientation);
    }

    [Fact]
    public async Task A_drafts_graph_direction_goes_into_the_approved_plan()
    {
        var received = await ReceiveAsync(ThreeTasks());
        IPlanGraphSource source = _vm;
        source.SetGraphLayoutOrientation("LeftToRight");

        await _vm.ApproveAsync();

        Assert.Equal("LeftToRight", source.GraphLayoutOrientation);
        var stored = (await _store.GetPlanAsync(received.PlanId))!;
        Assert.Equal(PlanState.Approved, stored.State);
        Assert.Equal("LeftToRight", stored.GraphLayoutOrientation);
    }

    [Fact]
    public async Task A_bookmark_is_saved_with_a_draft_and_through_the_coordinator_once_approved()
    {
        var received = await ReceiveAsync(ThreeTasks());
        IPlanGraphSource source = _vm;
        var first = PlanChangeBookmark.For(source.TaskNodes[0].Id, ScopedMutationId.Direct("m1"));
        var second = PlanChangeBookmark.For(source.TaskNodes[1].Id, ScopedMutationId.Direct("m2"));

        source.SetBookmarkedChange(first);
        await _vm.FlushAsync();
        Assert.Equal(first, (await _store.GetPlanAsync(received.PlanId))!.BookmarkedChange);

        await _vm.ApproveAsync();
        source.SetBookmarkedChange(second);

        Assert.Equal(second, source.BookmarkedChange);
        await SettledAsync();
        Assert.Equal(second, _plans.ActivePlan?.BookmarkedChange);
        Assert.Equal(second, (await _store.GetPlanAsync(received.PlanId))!.BookmarkedChange);
    }

    [Fact]
    public async Task An_approved_plans_graph_direction_is_saved_through_the_coordinator()
    {
        var received = await ReceiveAsync(ThreeTasks());
        await _vm.ApproveAsync();
        IPlanGraphSource source = _vm;
        int changes = 0;
        source.StructureChanged += () => changes++;

        source.SetGraphLayoutOrientation("TopDown");

        Assert.Equal("TopDown", source.GraphLayoutOrientation);
        await SettledAsync();
        Assert.Equal("TopDown", _plans.ActivePlan?.GraphLayoutOrientation); // the coordinator sets it after the store save
        Assert.Equal("TopDown", (await _store.GetPlanAsync(received.PlanId))!.GraphLayoutOrientation);
        Assert.Equal(PlanState.Approved, (await _store.GetPlanAsync(received.PlanId))!.State);
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task A_change_announced_with_an_older_copy_does_not_revert_the_shown_graph_direction()
    {
        await ReceiveAsync(ThreeTasks());
        IPlanGraphSource source = _vm;
        bool picked = false;
        var shownAfterPick = new List<string?>();
        _plans.PlanChanged += _ => // after the view model's own handler
        {
            if (!picked)
            {
                picked = true;
                source.SetGraphLayoutOrientation("TopDown"); // the pick lands while the run goes on saving copies without it
                return;
            }

            shownAfterPick.Add(source.GraphLayoutOrientation);
        };

        await _vm.ApproveAsync();
        await SettledAsync();
        Assert.Equal("TopDown", _plans.ActivePlan?.GraphLayoutOrientation);

        Assert.NotEmpty(shownAfterPick);
        Assert.All(shownAfterPick, shown => Assert.Equal("TopDown", shown));
        Assert.Equal("TopDown", source.GraphLayoutOrientation);
    }

    [Fact]
    public async Task Pushing_back_on_a_plan_challenge_starts_a_revision_note_or_adds_to_one_already_written()
    {
        await ReceiveAsync(ThreeTasks());
        IPlanGraphSource source = _vm;
        var challenge = source.RootChallenges.First(c => c.Description == "Eviction during a run.");

        source.OnChallengeChosen(challenge);

        Assert.Contains("Eviction during a run.", _vm.Revision.Note);

        _vm.Revision.Note = "Merge tasks 2 and 3.";

        source.OnChallengeChosen(challenge);
        source.OnChallengeChosen(challenge); // the same challenge again adds nothing

        Assert.StartsWith("Merge tasks 2 and 3. About the challenge", _vm.Revision.Note);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(_vm.Revision.Note, "Eviction during a run"));
    }

    [Fact]
    public async Task A_task_lists_the_actions_of_its_state_for_every_view()
    {
        await ReceiveAsync(ThreeTasks());
        var task = _vm.Tasks[0];
        Assert.Empty(task.RunActions); // pending: nothing to do with its run yet
        Assert.Equal(new[] { "▲ Run earlier", "▼ Run later", "✕ Remove task" }, task.DraftActions.Select(a => a.Label));
        var announced = new List<string?>();
        task.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        string[] ActionsIn(PlanTaskStatus status)
        {
            task.Status = status;
            return task.RunActions.Select(a => a.Label).ToArray();
        }

        Assert.Empty(ActionsIn(PlanTaskStatus.Generating)); // not the run going on (e.g. left by a crash): nothing to stop
        Assert.Equal(new[] { "Complete", "Mark applied", "Regenerate", "Reject task" }, ActionsIn(PlanTaskStatus.Staged));
        Assert.True(task.CanRegenerate); // a staged change set can be made again from the start
        // The graph card: the first as a button, the others behind "⋯".
        Assert.Equal("Complete", task.PrimaryRunAction?.Label);
        Assert.Equal(new[] { "Mark applied", "Regenerate", "Reject task" }, task.MoreRunActions.Select(a => a.Label));
        Assert.True(task.HasMoreRunActions);
        Assert.Contains(nameof(PlanTaskItemViewModel.MoreRunActions), announced);
        Assert.Equal(new[] { "Mark applied", "Reject task" }, ActionsIn(PlanTaskStatus.Completed));
        Assert.True(task.IsActive);
        Assert.StartsWith("Completed", task.StatusText);
        Assert.Equal(new[] { "Regenerate", "Drop" }, ActionsIn(PlanTaskStatus.Paused));
        Assert.Equal(new[] { "Retry" }, ActionsIn(PlanTaskStatus.Failed));
        Assert.Equal(new[] { "Retry" }, ActionsIn(PlanTaskStatus.Cancelled));
        Assert.Equal(new[] { "Retry" }, ActionsIn(PlanTaskStatus.Dropped));
        Assert.Equal("Dropped", task.StatusText);
        Assert.Empty(ActionsIn(PlanTaskStatus.Applied));
        Assert.Equal(new[] { "Reopen" }, ActionsIn(PlanTaskStatus.Rejected));
        Assert.Contains(nameof(PlanTaskItemViewModel.RunActions), announced);

        task.IsEditable = false; // approved: its place in the plan is fixed
        Assert.Empty(task.DraftActions);
        Assert.Contains(nameof(PlanTaskItemViewModel.DraftActions), announced);
    }

    [Fact]
    public async Task An_applied_task_whose_run_changed_no_file_says_so_in_amber()
    {
        await ReceiveAsync(ThreeTasks());
        var task = _vm.Tasks[0];
        var ran = task.ToPlannedTask(1) with { Status = PlanTaskStatus.Applied, TaskRecordId = Guid.NewGuid() };

        task.ApplyRun(ran with { ActualFiles = new[] { "src/A.cs" } });
        Assert.False(task.RanWithoutChanges);
        Assert.Equal("Applied", task.StatusText);
        Assert.Equal("#4EC9B0", task.StatusColorHex);

        var announced = new List<string?>();
        task.PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        task.ApplyRun(ran with { ActualFiles = Array.Empty<string>() });
        Assert.True(task.RanWithoutChanges);
        Assert.Equal(PlanTaskItemViewModel.RanWithoutChangesText, task.StatusText);
        Assert.Equal("#E5C07B", task.StatusColorHex);
        Assert.Contains(nameof(PlanTaskItemViewModel.RanWithoutChanges), announced);

        // Saved before the files were recorded: not known, so a plain Applied.
        task.ApplyRun(ran with { ActualFiles = null });
        Assert.False(task.RanWithoutChanges);
        Assert.Equal("Applied", task.StatusText);
    }

    [Fact]
    public async Task A_task_names_the_files_it_creates_while_they_are_still_listed()
    {
        var draft = ThreeTasks();
        draft = draft with
        {
            Tasks = new[]
            {
                new PlanDraftTask("t1", "Cache store", "Add OutlineCache.", new[] { "src/Core/OutlineCache.cs", "src/Core/Existing.cs" }, null,
                    PlanLevel.Low, null, Creates: new[] { "src/Core/OutlineCache.cs" })
            }
        };
        var received = await ReceiveAsync(draft);
        var task = _vm.Tasks[0];

        Assert.Equal("New (the task creates them): OutlineCache.cs", task.NewFilesText);

        task.FilesText = "src/Core/Existing.cs"; // the user took the new file out
        Assert.False(task.HasNewFiles);
        await _vm.FlushAsync();
        Assert.Null((await _store.GetPlanAsync(received.PlanId))!.Tasks[0].NewFiles);
    }

    [Fact]
    public async Task A_draft_says_why_it_cannot_be_approved()
    {
        await ReceiveAsync(ThreeTasks());
        Assert.Null(_vm.ApproveBlockedReason);
        var announced = new List<string?>();
        _vm.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        _vm.Tasks[1].Prompt = " ";

        Assert.False(_vm.CanApprove);
        Assert.Equal("Task 2 needs a title and a prompt.", _vm.ApproveBlockedReason);
        Assert.Contains(nameof(PlanViewModel.ApproveBlockedReason), announced);

        _vm.Tasks[1].Prompt = "Read outlines through OutlineCache.";
        Assert.Null(_vm.ApproveBlockedReason);
        Assert.True(_vm.CanApprove);
    }

    [Fact]
    public async Task Another_session_does_not_keep_showing_this_sessions_plan()
    {
        var received = await ReceiveAsync(ThreeTasks());
        _vm.Tasks[0].Prompt = "Edited before switching.";
        _vm.Editor.Open(_vm.Tasks[0]);
        int closed = 0;
        _vm.PlanClosed += () => closed++;

        _history.ActiveSessionId = Guid.NewGuid();
        _history.RaiseSessionChanged();
        await SettledAsync();

        Assert.False(_vm.HasPlan);
        Assert.Null(_vm.PlanId);
        Assert.Empty(_vm.Tasks);
        Assert.False(_vm.Editor.IsOpen);
        Assert.Equal(1, closed);
        Assert.Equal("Edited before switching.", (await _store.GetPlanAsync(received.PlanId))!.Tasks[0].Prompt); // saved, not lost
    }

    [Fact]
    public async Task A_slow_look_up_for_an_earlier_session_does_not_replace_the_plan_of_the_session_switched_to()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var planA = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "A", title: "A") }, sessionId: a);
        var planB = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "B", title: "B") }, sessionId: b);
        await _store.SavePlanAsync(planA);
        await _store.SavePlanAsync(planB);
        var gated = new GatedPlanRepository(_store, a);
        using var plans = new PlanCoordinator(gated, _executor, new NoSessions(), _executor, new NoPredecessorDelta(),
            new FixedPlanStartPolicy(new SequentialStartPolicy()), new NoPlanCompletionCheck());
        var history = new FakeHistory(Guid.NewGuid());
        using var vm = new PlanViewModel(plans, new PlanDrafts(gated, plans), _drafts, new ImmediateDispatcher(), history,
            new ObservableCollection<string> { "Flash" }, TestSettings.NewManager());
        await SettledAsync(vm);

        history.ActiveSessionId = a;
        history.RaiseSessionChanged();
        await gated.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the look-up for A is still running
        history.ActiveSessionId = b;
        history.RaiseSessionChanged();
        for (int i = 0; i < 3000 && vm.PlanId != planB.Id; i++) await Task.Delay(10);
        Assert.Equal(planB.Id, vm.PlanId);

        gated.Release.SetResult();
        await SettledAsync(vm);

        Assert.Equal(planB.Id, vm.PlanId);
    }

    /// <summary>Holds the plan look-up of one session until released.</summary>
    private sealed class GatedPlanRepository(IPlanRepository inner, Guid heldSession) : IPlanRepository
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PlanRecord?> GetPlanAsync(Guid id, CancellationToken ct = default) => inner.GetPlanAsync(id, ct);

        public async Task<IReadOnlyList<PlanRecord>> ListPlansAsync(Guid sessionId, CancellationToken ct = default)
        {
            if (sessionId == heldSession)
            {
                Entered.TrySetResult();
                await Release.Task;
            }
            return await inner.ListPlansAsync(sessionId, ct);
        }

        public Task SavePlanAsync(PlanRecord plan, CancellationToken ct = default) => inner.SavePlanAsync(plan, ct);
        public Task SavePlansAsync(IReadOnlyList<PlanRecord> plans, CancellationToken ct = default) => inner.SavePlansAsync(plans, ct);
        public Task DeletePlanAsync(Guid planId, CancellationToken ct = default) => inner.DeletePlanAsync(planId, ct);
        public Task<IReadOnlyList<TaskRecord>> ListPlanTasksAsync(Guid planId, CancellationToken ct = default) => inner.ListPlanTasksAsync(planId, ct);
    }

    [Fact]
    public async Task A_draft_is_shown_again_when_its_session_is_active_again()
    {
        var received = await ReceiveAsync(ThreeTasks());
        _vm.Tasks[0].Prompt = "Edited before switching.";

        _history.ActiveSessionId = Guid.NewGuid();
        _history.RaiseSessionChanged();
        await SettledAsync();
        Assert.False(_vm.HasPlan);
        _history.ActiveSessionId = _session;
        _history.RaiseSessionChanged();
        await SettledAsync();
        Assert.True(_vm.HasPlan);

        Assert.True(_vm.IsDraft);
        Assert.Equal(received.PlanId, _vm.PlanId);
        Assert.Equal("Edited before switching.", _vm.Tasks[0].Prompt);
    }

    [Fact]
    public async Task A_task_summarizes_its_selected_needs_and_follows_edits_and_reordering()
    {
        await ReceiveAsync(ThreeTasks());
        Assert.False(_vm.Tasks[0].HasSelectedNeeds);
        Assert.Equal(string.Empty, _vm.Tasks[0].NeedsSummary);
        Assert.True(_vm.Tasks[1].HasSelectedNeeds);
        Assert.Equal("After: 1", _vm.Tasks[1].NeedsSummary);

        var announced = new List<string?>();
        _vm.Tasks[2].PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        _vm.Tasks[2].Needs[1].IsSelected = true;

        Assert.Contains(nameof(PlanTaskItemViewModel.HasSelectedNeeds), announced);
        Assert.Contains(nameof(PlanTaskItemViewModel.NeedsSummary), announced);
        Assert.Equal("After: 1, 2", _vm.Tasks[2].NeedsSummary);

        announced.Clear();
        _vm.Tasks[1].PropertyChanged += (_, e) => announced.Add(e.PropertyName);
        _vm.Tasks[1].Needs.Single().IsSelected = false;

        Assert.Contains(nameof(PlanTaskItemViewModel.HasSelectedNeeds), announced);
        Assert.Contains(nameof(PlanTaskItemViewModel.NeedsSummary), announced);
        Assert.False(_vm.Tasks[1].HasSelectedNeeds);
        Assert.Equal(string.Empty, _vm.Tasks[1].NeedsSummary);

        _vm.Tasks[2].Needs[1].IsSelected = false;
        Assert.Equal("After: 1", _vm.Tasks[2].NeedsSummary);

        _vm.Tasks[1].MoveUp();
        Assert.Equal("After: 2", _vm.Tasks[2].NeedsSummary);

        _vm.Tasks[2].Needs[0].IsSelected = true;
        Assert.Equal("After: 1, 2", _vm.Tasks[2].NeedsSummary);

        _vm.Tasks[0].Remove();
        Assert.Equal("After: 1", _vm.Tasks[1].NeedsSummary);
    }

    [Fact]
    public async Task CanPrepareRevision_tracks_plan_state_busy_state_and_active_replan()
    {
        await ReceiveAsync(ThreeTasks());
        Assert.True(_vm.Revision.CanPrepareRevision);

        var answer = new TaskCompletionSource();
        _drafts.Answering = answer.Task;
        _drafts.NextAnswer = _ => new PlanDraftSchema(PlanLevel.Low, "Merged.", null, new[]
        {
            new PlanDraftTask("t1", "All", "Do it.", null, null, PlanLevel.Low, null)
        });
        _vm.Revision.Note = "Merge everything.";
        var announced = new List<string?>();
        _vm.Revision.PropertyChanged += (_, e) => announced.Add(e.PropertyName);

        var revising = _vm.Revision.ReviseAsync();
        Assert.False(_vm.Revision.CanPrepareRevision);
        Assert.Contains(nameof(PlanRevisionPanelViewModel.CanPrepareRevision), announced);

        answer.SetResult();
        await revising;
        Assert.True(_vm.Revision.CanPrepareRevision);

        var corrected = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "Old") }, "Old", _session, PlanState.Corrected);
        await _store.SavePlanAsync(corrected);
        _history.RequestOpen(corrected.Id);
        await SettledAsync();
        Assert.Equal(corrected.Id, _vm.PlanId);
        Assert.False(_vm.Revision.CanPrepareRevision);

        var discarded = PlanTestData.Plan(new[] { PlanTestData.Task(prompt: "Dropped draft") }, "Discarded", _session, PlanState.Discarded);
        await _store.SavePlanAsync(discarded);
        _history.RequestOpen(discarded.Id);
        await SettledAsync();
        Assert.Equal(discarded.Id, _vm.PlanId);
        Assert.False(_vm.Revision.CanPrepareRevision);

        var staged = PlanTestData.Task(0, "Staged", PlanTaskStatus.Staged, taskRecordId: Guid.NewGuid(), title: "Staged");
        var pending = PlanTestData.Task(1, "Next", title: "Next");
        var approved = PlanTestData.Plan(new[] { staged, pending }, "Approved", _session, PlanState.Approved);
        await _store.SavePlanAsync(approved);
        _history.RequestOpen(approved.Id);
        await SettledAsync();
        Assert.Equal(approved.Id, _vm.PlanId);
        Assert.False(_vm.Revision.CanPrepareRevision);

        announced.Clear();
        _executor.Busy = true; // Next cannot start yet, so the plan settles Staged -> Applied and sits idle
        await _vm.Tasks[0].MarkAppliedAsync();
        Assert.True(_vm.Revision.CanPrepareRevision);
        Assert.Contains(nameof(PlanRevisionPanelViewModel.CanPrepareRevision), announced);
    }

    private sealed class FakeConfirmation : IUserConfirmationService
    {
        private readonly bool _answer;

        public FakeConfirmation(bool answer) => _answer = answer;

        public int Asked { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            Asked++;
            return Task.FromResult(_answer);
        }

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeHistory : IPlanHistorySource
    {
        public FakeHistory(Guid session) => ActiveSessionId = session;
        public Guid? ActiveSessionId { get; set; }
        public event Action? ActiveSessionChanged;
        public event Action<Guid>? PlanOpenRequested;
        public void RaiseSessionChanged() => ActiveSessionChanged?.Invoke();
        public void RequestOpen(Guid planId) => PlanOpenRequested?.Invoke(planId);
    }

    private sealed class FakeDrafts : IPlanDraftSource
    {
        public event Action<PlanDraftReceived>? PlanDrafted;

        /// <summary>The view model handles a draft asynchronously (it saves it first); wait until it took it.</summary>
        public async Task RaiseAsync(PlanDraftReceived received, PlanViewModel taker, Func<bool> shown)
        {
            PlanDrafted?.Invoke(received);
            await ((IPlanRevisionHost)taker).WhenDraftTakenAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(shown(), "The plan view did not take the draft.");
        }

        public List<PlanRevisionRun> Revisions { get; } = new();

        /// <summary>The planner's answer to the next re-plan; null makes the re-plan "busy" (another task runs).</summary>
        public Func<PlanRevisionRun, PlanDraftSchema>? NextAnswer { get; set; }

        /// <summary>When set, the re-plan's planning call waits for it before it answers.</summary>
        public Task? Answering { get; set; }

        public async Task<bool> RunRevisionAsync(PlanRevisionRun run)
        {
            if (NextAnswer == null) return false;
            Revisions.Add(run);
            if (Answering != null) await Answering;
            PlanDrafted?.Invoke(new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), run.Goal, run.ProfileName, run.ReasoningLevel,
                new PlanDraftOutcome(NextAnswer(run), Array.Empty<PlanDraftIssue>(), null), Revision: run));
            return true;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
        public T Invoke<T>(Func<T> callback) => callback();
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task<T> InvokeAsync<T>(Func<T> callback) => Task.FromResult(callback());
    }

    /// <summary>Every task completes with no changes, so each is applied at once and the next one starts.</summary>
    private sealed class FakeExecutor : IPlanTaskExecutor, IStagedRunSource
    {
        /// <summary>A change is armed in the selected session: a task that would take it over waits.</summary>
        public bool Armed { get; set; }

        public Task<string?> HeldReasonAsync(bool inOwnSession) =>
            Task.FromResult(!inOwnSession && Armed ? PlanCoordinator.ArmedChangeHoldReason : null);

        public event Action? HoldReleased;

        /// <summary>The armed change was applied or discarded.</summary>
        public void EndArmed()
        {
            Armed = false;
            HoldReleased?.Invoke();
        }

        public Guid? StagedRunId => null;
        public event Action? StagedRunChanged { add { } remove { } }
        public List<PlanTaskRun> Runs { get; } = new();
        public IEnumerable<string> Ran => Runs.Select(r => PlanTaskPrompt.WithoutGoal(r.Prompt));

        /// <summary>Another task (a typed prompt) is running: nothing starts.</summary>
        public bool Busy { get; set; }

        public Task<TaskOutcome?> RunPlanTaskAsync(PlanTaskRun run, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (Busy) return Task.FromResult<TaskOutcome?>(null);
            Runs.Add(run);
            return Task.FromResult<TaskOutcome?>(new TaskOutcome(Guid.NewGuid(), TaskRunStatus.Completed, null, TimeSpan.Zero, null, null,
                Array.Empty<string>(), Array.Empty<string>()));
        }

        public Task<bool> ConfirmLargeOutlineAsync(int tokens, int threshold, CancellationToken ct) => Task.FromResult(true);
        public int StagedItemCount(Guid runId) => 0;

        public Task StagePlanRunAsync(Guid planId, Guid runId) => Task.CompletedTask;

    }

    private sealed class NoPredecessorDelta : IPredecessorDelta
    {
        public Task<PredecessorDeltaResult> ComposeAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult(PredecessorDeltaResult.None);
    }

    /// <summary>No live staging session: every task here completes with no changes.</summary>
    private sealed class NoSessions : IPlanRunSessions
    {
        public event Action<Guid>? RunChanged { add { } remove { } }
        public IReadOnlyList<MutationItemState>? ItemsOf(Guid runId) => null;
        public Task<TaskGraphSnapshot?> SnapshotOfAsync(Guid runId) => Task.FromResult<TaskGraphSnapshot?>(null);
        public bool RejectOpen(Guid runId) => false;
        public bool RestoreRejected(Guid runId) => false;
        public void SetApplyBlockedReason(Guid runId, string? reason) { }
        public void SetConflictHints(Guid runId, IReadOnlyDictionary<string, string>? hints) { }
        public IReadOnlyList<AppliedEdit> AppliedEditsOf(Guid runId) => Array.Empty<AppliedEdit>();
        public void FollowAppliedEdits(Guid runId, IReadOnlyList<AppliedEdit> edits) { }
        public void SetEarlierTaskNotes(Guid runId, IReadOnlyDictionary<ScopedMutationId, string> notes) { }
        public void Remove(Guid runId) { }
    }
}
