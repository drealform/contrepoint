using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Core.Telemetry;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// Continue chat, step 4 (docs/ask-context-modes.md): the kept chats on the run and its change set, which chat an Ask
/// continues, and the dropdown's option, over the real Presentation container.
/// </summary>
[Collection("SystemHealthTelemetryTests")]
public sealed class KeptChatPresentationTests
{
    private static readonly KeptChatHandle Planning = new("wbchat-planning01", "Gemini", "Phase 1", null);
    private static readonly KeptChatHandle Replanned = new("wbchat-planning02", "Gemini", "Phase 1", null);
    private static readonly KeptChatHandle M1 = new("wbchat-changem1", "Gemini", "Phase 2", "m1");

    private sealed class Harness
    {
        public EphemeralInMemorySessionRepository Repository { get; } = new();
        public IServiceProvider Services { get; }

        public Harness()
        {
            Services = PresentationHost.Create(services => services.AddSingleton<ISessionRepository>(Repository));
        }

        public SessionHistoryViewModel History => Services.GetRequiredService<SessionHistoryViewModel>();
        public PromptExecutionViewModel Prompt => Services.GetRequiredService<PromptExecutionViewModel>();
        public PromptPipelineCoordinator Pipeline => Prompt.PipelineCoordinator;
        public AgentConfigViewModel AgentConfig => Services.GetRequiredService<AgentConfigViewModel>();
        public IStagingAreaCoordinator Staging => Services.GetRequiredService<IStagingAreaCoordinator>();
        public StagingAreaCoordinatorViewModel StagingArea => Services.GetRequiredService<StagingAreaCoordinatorViewModel>();

        /// <summary>Runs one prompt of <paramref name="type"/> to completion and waits until history saved it.</summary>
        public async Task<TaskRecord> RunAsync(PromptType type, string prompt, Action<ExecutionRunContext>? stream = null)
        {
            AgentConfig.SelectedPromptType = type;
            var context = Pipeline.BeginExecution(prompt, null, AttachmentPhases.Default);
            // The run's record and tab are created when its start reaches history: awaited, not polled.
            await Services.GetRequiredService<IRunHistorySaves>().WhenRunStartedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Contains(History.TaskTabs, t => t.Id == context.TaskId);
            stream?.Invoke(context);
            Pipeline.ApplyProgress(new PromptExecutionProgress("The answer."), context);
            context.MarkCompleted();
            Pipeline.EndExecution(context);
            // The run's history write, awaited directly: it ends when the record is saved, however slow the machine.
            // The limit only stops a broken run from hanging the test run.
            await Services.GetRequiredService<IRunHistorySaves>().WhenRunSavedAsync(context.TaskId).WaitAsync(TimeSpan.FromSeconds(30));
            var saved = (await Repository.GetTaskAsync(context.TaskId))!;
            Assert.Equal(TaskRunStatus.Completed, saved.Status);
            return saved;
        }

        /// <summary>A task whose planning call kept a chat (before its change set arrived), then m1's Phase 2 call one.</summary>
        public Task<TaskRecord> RunTaskKeepingChatsAsync() => RunAsync(PromptType.Task, "A task", context =>
        {
            Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, KeptChat: Planning), context);
            Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("m1", "src/a.cs")), context);
            Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, KeptChat: M1), context);
        });
    }

    private static TaskOutlineSchema Outline(string id, string file) =>
        new(targetChanges: new[] { new TargetChangeItem(id, file, "d", "Run", MutationAction.ReplaceSymbol, string.Empty) });

    private static ChangeSet ChangeSetKeeping(params KeptChatHandle[] chats) =>
        new ChangeSet("Moderate", "notes", false, string.Empty, Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[] { new MutationTarget("m1", "src/a.cs", "d", "Run", MutationAction.ReplaceBlock, "void Run()") })
        { KeptChats = chats };

    // --- Applied at once ---

    [Fact]
    public void A_kept_chat_is_applied_at_once_not_throttled()
    {
        Assert.True(PromptPipelineCoordinator.IsImmediate(new PromptExecutionProgress(string.Empty, KeptChat: Planning)));
        Assert.False(PromptPipelineCoordinator.IsImmediate(new PromptExecutionProgress("text", Chunk: "t")));
    }

    [Fact]
    public void Journal_compaction_during_a_task_does_not_count_toward_that_task()
    {
        var h = new Harness();
        var run = h.Pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task);
        var telemetry = new LlmDispatchTelemetry(Guid.NewGuid(), DateTime.UtcNow, LlmDispatchPhases.JournalCompaction,
            "Default", "model-a", "https://api", false, 200, 500, 100, 50, 100, 1000.0, 100.0, true, null);
        try
        {
            SystemHealthTelemetryStore.Instance.RecordLlmDispatch(telemetry);
            Assert.Empty(run.LlmCalls);

            // A prompt-cache warm-up is in Health only, never one of the task's calls.
            SystemHealthTelemetryStore.Instance.RecordLlmDispatch(telemetry with { DispatchId = Guid.NewGuid(), PhaseName = "Phase 1: Warm-up", PhaseId = LlmDispatchPhases.WarmUp });
            Assert.Empty(run.LlmCalls);

            SystemHealthTelemetryStore.Instance.RecordLlmDispatch(telemetry with { DispatchId = Guid.NewGuid(), PhaseName = "Phase 1 Planning" });
            Assert.Single(run.LlmCalls);
        }
        finally
        {
            h.Pipeline.EndExecution(run);
            h.Pipeline.Dispose();
        }
    }

    // A call is attributed by its phase id, not its display name; a call without one belongs to the run's prompt type.
    [Fact]
    public void A_call_is_attributed_to_its_phase_id_or_else_the_runs_prompt_type()
    {
        var h = new Harness();
        var run = h.Pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task);
        var telemetry = new LlmDispatchTelemetry(Guid.NewGuid(), DateTime.UtcNow, "Phase 1: Design (Pass 2)",
            "Default", "model-a", "https://api", false, 200, 500, 100, 50, 100, 1000.0, 100.0, true, null, PhaseId: LlmDispatchPhases.Design);
        try
        {
            SystemHealthTelemetryStore.Instance.RecordLlmDispatch(telemetry);
            SystemHealthTelemetryStore.Instance.RecordLlmDispatch(telemetry with { DispatchId = Guid.NewGuid(), PhaseName = "Consultation", PhaseId = null });

            Assert.Equal(new[] { LlmDispatchPhases.Design, nameof(PromptType.Task) }, run.LlmCalls.Select(c => c.Phase));
        }
        finally
        {
            h.Pipeline.EndExecution(run);
            h.Pipeline.Dispose();
        }
    }

    // --- Stored on the run and its change set ---

    [Fact]
    public async Task Kept_chats_reach_the_run_display_and_the_change_set_and_its_saved_snapshot()
    {
        var h = new Harness();
        await h.History.InitializeAsync();

        var task = await h.RunTaskKeepingChatsAsync();

        Assert.Equal(new[] { Planning, M1 }, h.Staging.SelectedDisplay.KeptChats);
        Assert.Equal(new[] { Planning, M1 }, h.Staging.CurrentChangeSet!.KeptChats);
        var saved = TaskSnapshotSerializer.Deserialize(task.GraphJson!, task.GraphSchemaVersion);
        Assert.Equal(new[] { Planning, M1 }, saved!.ChangeSet.KeptChats);
    }

    [Fact]
    public void A_later_chat_for_the_same_change_key_replaces_the_earlier_one_in_its_place()
    {
        var h = new Harness();
        var run = h.Pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, KeptChat: Planning), run);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, StructuredPayload: Outline("m1", "src/a.cs")), run);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, KeptChat: M1), run);

        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, KeptChat: Replanned), run); // pass 2

        Assert.Equal(new[] { Replanned, M1 }, run.Display.KeptChats);
        Assert.Equal(new[] { Replanned, M1 }, h.Staging.CurrentChangeSet!.KeptChats);
    }

    [Fact]
    public void A_snapshot_round_trips_its_kept_chats_and_older_json_without_them_loads()
    {
        var withChats = new TaskGraphSnapshot() with { ChangeSet = ChangeSetKeeping(Planning, M1) };
        var restored = TaskSnapshotSerializer.Deserialize(TaskSnapshotSerializer.Serialize(withChats));
        Assert.Equal(new[] { Planning, M1 }, restored!.ChangeSet.KeptChats);

        // History saved before chats were kept: no KeptChats key at all.
        string older = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with { ChangeSet = ChangeSetKeeping() with { KeptChats = null } });
        Assert.DoesNotContain("KeptChats", older);
        var loaded = TaskSnapshotSerializer.Deserialize(older);
        Assert.Null(loaded!.ChangeSet.KeptChats);
        Assert.Null(AskContextSelection.SelectedTaskChat(new RunDisplayState(), loaded.ChangeSet));
    }

    // --- Which chat an Ask continues (AC-3, AC-4) ---

    [Fact]
    public void The_selected_task_chat_is_the_runs_planning_or_ask_chat_else_the_change_sets_else_none()
    {
        var restoredChat = new KeptChatHandle("wbchat-restored1", "Gemini", "Phase 1", null);
        var ran = new RunDisplayState();
        ran.KeepChat(Planning);
        ran.KeepChat(M1);
        var phase2Only = new RunDisplayState();
        phase2Only.KeepChat(M1);

        Assert.Equal(Planning, AskContextSelection.SelectedTaskChat(ran, ChangeSetKeeping(restoredChat)));
        Assert.Equal(restoredChat, AskContextSelection.SelectedTaskChat(phase2Only, ChangeSetKeeping(M1, restoredChat)));
        Assert.Equal(restoredChat, AskContextSelection.SelectedTaskChat(new RunDisplayState(), ChangeSetKeeping(restoredChat)));
        Assert.Null(AskContextSelection.SelectedTaskChat(phase2Only, ChangeSetKeeping(M1)));
        Assert.Null(AskContextSelection.SelectedTaskChat(new RunDisplayState(), null));
    }

    [Fact]
    public async Task An_ask_in_continue_chat_carries_the_chat_read_before_the_run_cleared_it_and_answers_from_the_start()
    {
        var h = new Harness();
        await h.History.InitializeAsync();
        await h.RunTaskKeepingChatsAsync();

        h.AgentConfig.SelectedPromptType = PromptType.Ask;
        h.AgentConfig.SetContinueChatUnavailableReason(null); // as with the chat's own profile active
        h.AgentConfig.SelectedAskContextMode = AskContextMode.ContinueChat;
        var ask = h.Pipeline.BeginExecution("Why?", null, AttachmentPhases.Default);

        Assert.Equal(AskContextMode.ContinueChat, ask.AskContext!.Mode);
        Assert.Equal(Planning, ask.AskContext.Chat);
        Assert.Empty(ask.AskContext.Files);
        Assert.Empty(h.Staging.SelectedDisplay.KeptChats); // the run cleared the session
        Assert.Equal(PromptPhaseLabels.Answering, ask.Display.PhaseLabel);
        Assert.Equal(PromptPhaseLabels.Answering, h.Prompt.ActivePhaseLabel);

        // The answer's chat is the Ask's: a follow-up Ask continues it (AC-4).
        var asked = new KeptChatHandle("wbchat-planning01", "Gemini", "Ask", null);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress("Because.", KeptChat: asked), ask);
        ask.MarkCompleted();
        h.Pipeline.EndExecution(ask);

        h.AgentConfig.SetContinueChatUnavailableReason(null);
        var followUp = h.Pipeline.BeginExecution("And then?", null, AttachmentPhases.Default);
        Assert.Equal(asked, followUp.AskContext!.Chat);
    }

    [Fact]
    public void A_task_restored_into_the_selected_session_continues_its_change_sets_chat()
    {
        var h = new Harness();
        h.Staging.SelectedDisplay.KeepChat(new KeptChatHandle("wbchat-previous1", "Gemini", "Phase 1", null));

        h.Staging.BeginRun(Guid.NewGuid(), null, inOwnSession: false);
        h.StagingArea.BuildInitialGraph(ChangeSetKeeping(Planning, M1));

        Assert.Equal(Planning, AskContextSelection.SelectedTaskChat(h.Staging.SelectedDisplay, h.Staging.CurrentChangeSet));
    }

    // --- The dropdown's option (AC-7) ---

    [Fact]
    public void The_chat_option_is_last_fits_the_dropdown_and_says_why_it_cannot_run()
    {
        var h = new Harness();
        _ = h.Pipeline; // the pipeline keeps the reason current from its construction on
        var agent = h.AgentConfig;
        var option = agent.AskContextModeOptions[^1];

        Assert.Equal(AskContextMode.ContinueChat, option.Mode);
        Assert.Equal("Chat", option.Title);
        Assert.All(agent.AskContextModeOptions, o => Assert.True(o.Title.Length <= 10, o.Title));
        Assert.Equal(
            "Continues the selected task's proxy chat with just the question. Cheapest; needs a profile that keeps proxy chats.",
            option.Description);
        Assert.Equal(AskContextSelection.NoChat, agent.ContinueChatUnavailableReason);
        Assert.False(option.IsAvailable);

        agent.SelectedAskContextMode = AskContextMode.ContinueChat;
        Assert.Equal(AskContextMode.Outline, agent.SelectedAskContextMode); // the outline until the chat can run
        Assert.Equal(AskContextSelection.NoChat, option.ToolTip);

        // A run keeps a chat on "Gemini": the app's active profile in the test container is another one.
        var run = h.Pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task);
        h.Pipeline.ApplyProgress(new PromptExecutionProgress(string.Empty, KeptChat: Planning), run);

        var active = agent.GetActiveProfileConfig();
        Assert.Equal(AskContextSelection.ContinueChatUnavailableReason(Planning, active), agent.ContinueChatUnavailableReason);
        Assert.NotEqual(AskContextSelection.NoChat, agent.ContinueChatUnavailableReason);
        Assert.Equal(AskContextMode.Outline, agent.SelectedAskContextMode); // still cannot run

        agent.SetContinueChatUnavailableReason(null);
        Assert.Equal(AskContextMode.ContinueChat, agent.SelectedAskContextMode); // chosen again once it can
    }

    [Fact]
    public void The_chat_needs_its_own_profile_and_that_profile_must_keep_chats()
    {
        var gateway = new ModelProviderConfig { ProfileName = "Gemini", KeepProxyChats = true };

        Assert.Null(AskContextSelection.ContinueChatUnavailableReason(Planning, gateway));
        Assert.Null(AskContextSelection.ContinueChatUnavailableReason(Planning, gateway with { ProfileName = "gemini" }));
        Assert.Equal("The chat belongs to profile Gemini; choose it to continue the chat.",
            AskContextSelection.ContinueChatUnavailableReason(Planning, gateway with { ProfileName = "Flash" }));
        Assert.Equal("Profile Gemini does not keep proxy chats.",
            AskContextSelection.ContinueChatUnavailableReason(Planning, gateway with { KeepProxyChats = false }));
        Assert.Equal(AskContextSelection.NoProfile, AskContextSelection.ContinueChatUnavailableReason(Planning, null));
        Assert.Equal(AskContextSelection.NoChat, AskContextSelection.ContinueChatUnavailableReason(null, gateway));
    }

    [Fact]
    public void The_restored_mode_includes_continue_chat() =>
        Assert.Equal(AskContextMode.ContinueChat, AgentConfigViewModel.RestoreLastAskContextMode("ContinueChat"));
}
