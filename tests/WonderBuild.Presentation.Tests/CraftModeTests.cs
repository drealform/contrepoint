using System.Collections.ObjectModel;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Plans;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Orchestration.Tasks;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests;

public sealed class CraftModeTests : IDisposable
{
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), $"wb-craft-tests-{Guid.NewGuid():N}");
    private readonly UserSettingsManager _settingsManager;

    public CraftModeTests()
    {
        Directory.CreateDirectory(_settingsDir);
        _settingsManager = new UserSettingsManager(Path.Combine(_settingsDir, "settings.json"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_settingsDir, recursive: true); }
        catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task AgentConfig_ShowsCraftStubToggleOnlyInTaskModeWhenCraftModeEnabled()
    {
        using var vm = new AgentConfigViewModel(
            new AgentProfileService(new LlmServiceFactory(_settingsManager), _settingsManager),
            settingsManager: _settingsManager);

        Assert.False(vm.IsCraftModeEnabled);
        Assert.False(vm.ShowCraftStubToggle);
        Assert.False(vm.IsCraftStubEnabled);

        await _settingsManager.UpdateAsync(s => s.EnableCraftMode = true);
        vm.RefreshFromSettings();

        vm.SelectedPromptType = PromptType.Task;
        Assert.True(vm.IsCraftModeEnabled);
        Assert.True(vm.ShowCraftStubToggle);
        Assert.False(vm.IsCraftStubEnabled);

        vm.IsCraftStubEnabled = true;
        vm.SelectedPromptType = PromptType.Plan;
        Assert.False(vm.ShowCraftStubToggle);
        vm.SelectedPromptType = PromptType.Bug;
        Assert.False(vm.ShowCraftStubToggle);
        vm.SelectedPromptType = PromptType.Ask;
        Assert.False(vm.ShowCraftStubToggle);
        vm.SelectedPromptType = PromptType.Task;
        Assert.True(vm.ShowCraftStubToggle);

        await _settingsManager.UpdateAsync(s => s.EnableCraftMode = false);
        vm.RefreshFromSettings();

        Assert.False(vm.IsCraftModeEnabled);
        Assert.False(vm.ShowCraftStubToggle);
        Assert.False(vm.IsCraftStubEnabled);
    }

    [Fact]
    public async Task PlanViewModel_GatesCraftUiOnSetting_AndAllowsTogglingPendingTasksAfterApproval()
    {
        var store = new EphemeralInMemorySessionRepository("craft-test");
        var executor = new CapturingPlanExecutor();
        using var coordinator = new PlanCoordinator(
            store, executor, new NoSessions(), executor, new NoPredecessorDelta(),
            new FixedPlanStartPolicy(new SequentialStartPolicy()), new NoPlanCompletionCheck());
        var drafts = new FakePlanDraftSource();
        var history = new FakePlanHistorySource(Guid.NewGuid());
        using var vm = new PlanViewModel(
            coordinator, new PlanDrafts(store, coordinator), drafts, new ImmediateDispatcher(),
            history, new ObservableCollection<string> { "Flash" }, settingsManager: _settingsManager);

        var draft = new PlanDraftSchema(
            PlanLevel.Moderate,
            "Algorithm first, then caller.",
            null,
            new[]
            {
                new PlanDraftTask("t1", "[Craft] Interval merger", "Merge overlapping intervals.", new[] { "src/Core/Merger.cs" }, null, PlanLevel.Moderate, null),
                new PlanDraftTask("t2", "Wire caller", "Call IntervalMerger.", new[] { "src/App/Caller.cs" }, new[] { "t1" }, PlanLevel.Low, null)
            });

        var received = new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Merge intervals", "Flash", "Low",
            new PlanDraftOutcome(draft, Array.Empty<PlanDraftIssue>(), null));
        await drafts.RaiseAsync(received, vm, () => vm.HasPlan);

        // Off by default: neither badge nor checkbox shown even for a [Craft]-flagged task.
        Assert.True(vm.Tasks[0].IsCraftCandidate);
        Assert.True(vm.Tasks[0].UseCraftStub);
        Assert.False(vm.Tasks[0].ShowCraftBadge);
        Assert.False(vm.Tasks[0].ShowCraftStubToggle);
        Assert.False(vm.Tasks[1].ShowCraftStubToggle);

        // Turn Craft Mode on: [Craft] task shows badge + checked box; non-[Craft] task shows unchecked box.
        await _settingsManager.UpdateAsync(s => s.EnableCraftMode = true);
        vm.RefreshFromSettings();

        Assert.True(vm.Tasks[0].ShowCraftBadge);
        Assert.True(vm.Tasks[0].ShowCraftStubToggle);
        Assert.True(vm.Tasks[0].CanToggleCraftStub);
        Assert.True(vm.Tasks[0].UseCraftStub);

        Assert.False(vm.Tasks[1].ShowCraftBadge);
        Assert.True(vm.Tasks[1].ShowCraftStubToggle);
        Assert.True(vm.Tasks[1].CanToggleCraftStub);
        Assert.False(vm.Tasks[1].UseCraftStub);

        // Approve: task 1 stages (holds); task 2 is still Pending and can be toggled to Craft stub before it starts.
        executor.HoldTask(1);
        await vm.ApproveAsync();

        Assert.Equal(PlanTaskStatus.Staged, vm.Tasks[0].Status);
        Assert.False(vm.Tasks[0].CanToggleCraftStub);
        Assert.True(vm.Tasks[0].ShowCraftStubToggle); // read-only indicator kept because it was used
        Assert.True(Assert.Single(executor.Runs).UseCraftStub);

        Assert.Equal(PlanTaskStatus.Pending, vm.Tasks[1].Status);
        Assert.True(vm.Tasks[1].CanToggleCraftStub);
        vm.Tasks[1].UseCraftStub = true;

        // Wait for the async gate write to complete, then settle task 1 so task 2 runs with UseCraftStub = true.
        await vm.WhenSettledAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True((await store.GetPlanAsync(received.PlanId))?.Tasks[1].UseCraftStub);

        await coordinator.SettleTaskAsync(vm.Tasks[0].Id, applied: true);

        Assert.Equal(2, executor.Runs.Count);
        Assert.True(executor.Runs[1].UseCraftStub);
    }

    [Fact]
    public void PlanRevision_PrepareIncludesCraftPrefixWhenCraftModeEnabled()
    {
        var task = new PlannedTask(
            Guid.NewGuid(), 0, "Merge intervals.", null, null, null, false,
            new[] { "src/Core/Merger.cs" }, null, PlanTaskStatus.Pending, null,
            Title: "Interval merger", ChallengeLevel: "Moderate", DraftId: "t1",
            IsCraftCandidate: true, UseCraftStub: true);
        var plan = new PlanRecord(
            Guid.NewGuid(), Guid.NewGuid(), "Goal", DateTime.UtcNow, DateTime.UtcNow,
            "Flash", "Low", false, new[] { task });

        var withCraft = PlanRevision.Prepare(plan, "Keep it tight", new Dictionary<Guid, string>(), enableCraftMode: true);
        var withoutCraft = PlanRevision.Prepare(plan, "Keep it tight", new Dictionary<Guid, string>(), enableCraftMode: false);

        Assert.Equal("[Craft] Interval merger", withCraft.Revision.Current.Tasks![0].Title);
        Assert.Equal("Interval merger", withoutCraft.Revision.Current.Tasks![0].Title);
    }

    [Fact]
    public void PlanRevision_ApplyPreservesExplicitCraftStubChoiceOnUnpinnedKeptTasks()
    {
        var t1 = new PlannedTask(
            Guid.NewGuid(), 0, "Merge intervals.", null, null, null, false,
            new[] { "src/Core/Merger.cs" }, null, PlanTaskStatus.Pending, null,
            Title: "Interval merger", ChallengeLevel: "Moderate", DraftId: "t1",
            IsCraftCandidate: true, UseCraftStub: false); // user explicitly unticked a [Craft] task
        var t2 = new PlannedTask(
            Guid.NewGuid(), 1, "Wire caller.", null, null, null, false,
            new[] { "src/App/Caller.cs" }, null, PlanTaskStatus.Pending, null,
            Title: "Wire caller", ChallengeLevel: "Low", DraftId: "t2",
            IsCraftCandidate: false, UseCraftStub: true); // user explicitly ticked an unflagged task
        var t3 = new PlannedTask(
            Guid.NewGuid(), 2, "Config helper.", null, null, null, false,
            new[] { "src/App/Config.cs" }, null, PlanTaskStatus.Pending, null,
            Title: "Config helper", ChallengeLevel: "Low", DraftId: "t3",
            IsCraftCandidate: false, UseCraftStub: false); // untouched; re-plan turns it into [Craft]
        var previous = new PlanRecord(
            Guid.NewGuid(), Guid.NewGuid(), "Goal", DateTime.UtcNow, DateTime.UtcNow,
            "Flash", "Low", false, new[] { t1, t2, t3 });

        var run = PlanRevision.Prepare(previous, "Make t3 do scheduling math", new Dictionary<Guid, string>(), enableCraftMode: true);

        var revisedDraft = PlanDraftMapper.ToDraft(
            new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Goal", "Flash", "Low",
                new PlanDraftOutcome(
                    new PlanDraftSchema(PlanLevel.Moderate, "Updated.", null, new[]
                    {
                        new PlanDraftTask("t1", "[Craft] Interval merger", "Merge intervals.", new[] { "src/Core/Merger.cs" }, null, PlanLevel.Moderate, null),
                        new PlanDraftTask("t2", "Wire caller", "Wire caller.", new[] { "src/App/Caller.cs" }, new[] { "t1" }, PlanLevel.Low, null),
                        new PlanDraftTask("t3", "[Craft] Scheduler math", "Compute schedule.", new[] { "src/App/Config.cs" }, null, PlanLevel.Moderate, null),
                        new PlanDraftTask("t4", "[Craft] New parser", "Parse rules.", new[] { "src/Core/Parser.cs" }, null, PlanLevel.Moderate, null)
                    }),
                    Array.Empty<PlanDraftIssue>(), null)),
            previous.SessionId, DateTime.UtcNow);

        var applied = PlanRevision.Apply(revisedDraft, previous, run);

        Assert.True(applied.Tasks[0].IsCraftCandidate);
        Assert.False(applied.Tasks[0].UseCraftStub); // untick preserved

        Assert.False(applied.Tasks[1].IsCraftCandidate);
        Assert.True(applied.Tasks[1].UseCraftStub); // manual tick preserved

        Assert.True(applied.Tasks[2].IsCraftCandidate);
        Assert.True(applied.Tasks[2].UseCraftStub); // newly flagged untouched task defaults checked

        Assert.True(applied.Tasks[3].IsCraftCandidate);
        Assert.True(applied.Tasks[3].UseCraftStub); // brand-new [Craft] task defaults checked
    }

    [Fact]
    public void EndExecution_ClearsStandaloneCraftStubOnlyOnCompletedRun()
    {
        var sp = PresentationHost.Create();
        var agentConfig = sp.GetRequiredService<AgentConfigViewModel>();
        var coordinator = sp.GetRequiredService<PromptExecutionViewModel>().PipelineCoordinator;

        {
            sp.GetRequiredService<UserSettingsManager>().Current.EnableCraftMode = true;
            agentConfig.RefreshFromSettings();
            agentConfig.SelectedPromptType = PromptType.Task;
            agentConfig.IsCraftStubEnabled = true;

            // Cancelled run (e.g. declined large outline or Stop): tick stays set for immediate retry.
            var cancelled = coordinator.BeginExecution("Build parser", null, AttachmentPhases.Default);
            Assert.True(cancelled.UseCraftStub);
            Assert.True(cancelled.ConsumedStandaloneCraftStub);
            Assert.True(agentConfig.IsCraftStubEnabled);
            cancelled.RecordCancellation("Execution cancelled");
            coordinator.EndExecution(cancelled);
            Assert.True(agentConfig.IsCraftStubEnabled);

            // Failed run: tick stays set for retry.
            var failed = coordinator.BeginExecution("Build parser", null, AttachmentPhases.Default);
            Assert.True(failed.UseCraftStub);
            failed.RecordFailure(new TimeoutException("Timed out"));
            coordinator.EndExecution(failed);
            Assert.True(agentConfig.IsCraftStubEnabled);

            // Completed run: one-shot tick clears.
            var completed = coordinator.BeginExecution("Build parser", null, AttachmentPhases.Default);
            Assert.True(completed.UseCraftStub);
            completed.MarkCompleted();
            coordinator.EndExecution(completed);
            Assert.False(agentConfig.IsCraftStubEnabled);
        }
    }

    private sealed class CapturingPlanExecutor : IPlanTaskExecutor, IStagedRunSource
    {
        private int _holdTaskNumber;
        public List<PlanTaskRun> Runs { get; } = new();
        public Guid? StagedRunId { get; set; }
        public event Action? StagedRunChanged { add { } remove { } }

        public void HoldTask(int number) => _holdTaskNumber = number;

        public Task<TaskOutcome?> RunPlanTaskAsync(PlanTaskRun run, CancellationToken ct)
        {
            Runs.Add(run);
            var id = Guid.NewGuid();
            StagedRunId = id;
            var changeSet = new SovereignFlowResponse(ChallengeLevel.Moderate, Array.Empty<ChallengeItem>(), "Notes", Array.Empty<FileToCurate>());
            return Task.FromResult<TaskOutcome?>(new TaskOutcome(id, TaskRunStatus.Completed, null, TimeSpan.FromMilliseconds(5), null, changeSet, Array.Empty<string>(), Array.Empty<string>()));
        }

        public Task<bool> ConfirmLargeOutlineAsync(int tokens, int threshold, CancellationToken ct) => Task.FromResult(true);

        public int StagedItemCount(Guid runId) =>
            Runs.Count == _holdTaskNumber ? 1 : 0;

        public Task StagePlanRunAsync(Guid planId, Guid runId) => Task.CompletedTask;
    }

    private sealed class FakePlanDraftSource : IPlanDraftSource
    {
        public event Action<PlanDraftReceived>? PlanDrafted;
        public Task<bool> RunRevisionAsync(PlanRevisionRun run) => Task.FromResult(true);

        public async Task RaiseAsync(PlanDraftReceived received, PlanViewModel taker, Func<bool> ready)
        {
            PlanDrafted?.Invoke(received);
            await ((IPlanRevisionHost)taker).WhenDraftTakenAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(ready(), "The plan view did not take the draft."); // fails here, named, rather than at a later assert
        }
    }

    private sealed class FakePlanHistorySource(Guid sessionId) : IPlanHistorySource
    {
        public Guid? ActiveSessionId => sessionId;
        public event Action? ActiveSessionChanged { add { } remove { } }
        public event Action<Guid>? PlanOpenRequested { add { } remove { } }
    }

    private sealed class ImmediateDispatcher : WonderBuild.Presentation.Abstractions.IUiDispatcher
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

    private sealed class NoPredecessorDelta : IPredecessorDelta
    {
        public Task<PredecessorDeltaResult> ComposeAsync(PlanRecord plan, PlannedTask task, CancellationToken ct = default) =>
            Task.FromResult(PredecessorDeltaResult.None);
    }
}
