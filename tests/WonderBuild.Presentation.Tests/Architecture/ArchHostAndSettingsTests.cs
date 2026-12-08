using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests.Architecture;

public sealed class ArchHostAndSettingsTests : IDisposable
{
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), $"WB_ArchHost_{Guid.NewGuid():N}");

    public ArchHostAndSettingsTests()
    {
        Directory.CreateDirectory(_settingsDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_settingsDir)) Directory.Delete(_settingsDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public void GeneralSettingsSection_LoadsAndSavesTheArchitectureMapSwitchForEveryWorkspace()
    {
        var section = new GeneralSettingsSectionViewModel();
        var settings = new UserSettings { EnableArchitectureDag = false };

        section.LoadFrom(settings);
        Assert.False(section.EnableArchitectureDag);

        section.EnableArchitectureDag = true;
        section.SaveTo(settings);
        Assert.True(settings.EnableArchitectureDag);

        // The Workspace section no longer owns it: saving it leaves the switch alone.
        new WorkspaceSettingsSectionViewModel().SaveTo(settings);
        Assert.True(settings.EnableArchitectureDag);
    }

    [Fact]
    public void FocusNextRun_sets_the_mode_first_and_leaves_pins_and_mode_alone()
    {
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = true;
        var profileService = new AgentProfileService(new LlmServiceFactory(), settingsMgr);
        using var agentConfig = new AgentConfigViewModel(profileService, settingsManager: settingsMgr);
        var catalog = new ModelProfileCatalog();
        using var bridge = new ArchHostBridge(agentConfig, catalog);

        int scopeNotifications = 0;
        bridge.ScopeSelectionChanged += () => scopeNotifications++;

        agentConfig.ArchScope.SetPinnedArchNodes(ArchWithTwoProjects(), new[] { "sub:core" }, mode: WonderBuild.Architecture.ArchNodeScopeMode.StrictNode);
        agentConfig.SelectedPromptType = PromptType.Ask;
        scopeNotifications = 0;

        bridge.FocusNextRun(PromptType.Plan, new[] { "step:run" });
        Assert.Equal(PromptType.Plan, agentConfig.SelectedPromptType);
        Assert.NotNull(bridge.ExtractionModelChoice);
        // Pins and mode are untouched; the focus waits for the next Plan run and is not a scope change.
        Assert.Equal(0, scopeNotifications);
        Assert.Equal(new[] { "sub:core" }, bridge.PinnedArchNodeIds);
        Assert.Equal(WonderBuild.Architecture.ArchNodeScopeMode.StrictNode, bridge.PinnedArchScopeMode);
        Assert.Equal(new[] { "step:run" }, agentConfig.ArchScope.PendingFocusNodeIds);
        Assert.EndsWith("· focus ▣ Hands ▸ Run for plan", agentConfig.ArchScope.PinnedArchScopeChipText);
        Assert.Equal("Focus: ▣ Hands ▸ Run · for plan", agentConfig.ArchScope.PendingFocusText);
    }

    [Fact]
    public void A_focus_goes_to_the_next_Plan_run_only_and_is_dropped_by_its_clear_or_leaving_Plan_mode()
    {
        var original = UserSettingsManager.Instance.Current.EnableArchitectureDag;
        UserSettingsManager.Instance.Current.EnableArchitectureDag = true;
        try
        {
            var sp = PresentationHost.Create();
            var agentConfig = sp.GetRequiredService<AgentConfigViewModel>();
            var bridge = sp.GetRequiredService<IArchHostBridge>();
            var pipeline = sp.GetRequiredService<PromptExecutionViewModel>().PipelineCoordinator;
            bridge.SetActiveArchitecture(ArchWithTwoProjects());

            bridge.FocusNextRun(PromptType.Plan, new[] { "sub:hands" });
            Assert.True(agentConfig.ArchScope.HasArchScopeChip);
            Assert.False(agentConfig.ArchScope.HasPinnedArchNodes);
            Assert.Equal("Focus: ▣ Hands · for plan", agentConfig.ArchScope.PinnedArchScopeChipText);

            // A second click replaces the focus; it never adds up.
            bridge.FocusNextRun(PromptType.Plan, new[] { "sub:core" });
            Assert.Equal(new[] { "sub:core" }, agentConfig.ArchScope.PendingFocusNodeIds);

            // A Task run (e.g. a plan task) while a plan focus is pending neither takes nor drops it.
            var task = pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task);
            Assert.Null(task.ArchSelection);
            Assert.True(agentConfig.ArchScope.HasPendingFocus);

            var plan = pipeline.BeginExecution("Plan it", null, AttachmentPhases.Default);
            Assert.Equal(PromptType.Plan, plan.PromptType);
            Assert.Equal(new[] { "sub:core" }, plan.ArchSelection!.FocusNodeIds);
            Assert.False(agentConfig.ArchScope.HasPendingFocus);
            Assert.False(agentConfig.ArchScope.HasArchScopeChip);

            // Consumed: the next run, Plan or Task, carries none.
            Assert.Null(pipeline.BeginExecution("Plan again", null, AttachmentPhases.Default).ArchSelection);
            Assert.Null(pipeline.BeginExecution("A task", null, AttachmentPhases.Default, promptType: PromptType.Task).ArchSelection);

            // The pins' × leaves the focus; the focus' own × drops it.
            agentConfig.SelectedPromptType = PromptType.Plan;
            bridge.FocusNextRun(PromptType.Plan, new[] { "sub:core" });
            agentConfig.ArchScope.ClearPinnedArchNodes();
            Assert.True(agentConfig.ArchScope.HasPendingFocus);
            agentConfig.ArchScope.ClearPendingFocus();
            Assert.False(agentConfig.ArchScope.HasPendingFocus);
            Assert.Null(pipeline.BeginExecution("Plan it", null, AttachmentPhases.Default).ArchSelection);

            // Leaving Plan mode drops it.
            bridge.FocusNextRun(PromptType.Plan, new[] { "sub:core" });
            agentConfig.SelectedPromptType = PromptType.Task;
            Assert.False(agentConfig.ArchScope.HasPendingFocus);
            agentConfig.SelectedPromptType = PromptType.Plan;
            Assert.Null(pipeline.BeginExecution("Plan it", null, AttachmentPhases.Default).ArchSelection);
        }
        finally
        {
            UserSettingsManager.Instance.Current.EnableArchitectureDag = original;
        }
    }

    [Fact]
    public void Task_here_focuses_the_next_Task_run_only_and_leaving_Task_mode_drops_it()
    {
        var original = UserSettingsManager.Instance.Current.EnableArchitectureDag;
        UserSettingsManager.Instance.Current.EnableArchitectureDag = true;
        try
        {
            var sp = PresentationHost.Create();
            var agentConfig = sp.GetRequiredService<AgentConfigViewModel>();
            var bridge = sp.GetRequiredService<IArchHostBridge>();
            var pipeline = sp.GetRequiredService<PromptExecutionViewModel>().PipelineCoordinator;
            bridge.SetActiveArchitecture(ArchWithTwoProjects());

            bridge.FocusNextRun(PromptType.Task, new[] { "sub:hands" });
            Assert.Equal(PromptType.Task, agentConfig.SelectedPromptType);
            Assert.Equal(PromptType.Task, agentConfig.ArchScope.PendingFocusRunType);
            Assert.Equal("Focus: ▣ Hands · for task", agentConfig.ArchScope.PinnedArchScopeChipText);

            // A Plan run does not take a focus meant for a task.
            Assert.Null(pipeline.BeginExecution("Plan it", null, AttachmentPhases.Default, promptType: PromptType.Plan).ArchSelection);
            Assert.True(agentConfig.ArchScope.HasPendingFocus);

            var task = pipeline.BeginExecution("Do it", null, AttachmentPhases.Default, promptType: PromptType.Task);
            Assert.Equal(new[] { "sub:hands" }, task.ArchSelection!.FocusNodeIds);
            Assert.False(agentConfig.ArchScope.HasPendingFocus);
            Assert.Null(pipeline.BeginExecution("Again", null, AttachmentPhases.Default, promptType: PromptType.Task).ArchSelection);

            // Leaving Task mode drops it.
            bridge.FocusNextRun(PromptType.Task, new[] { "sub:hands" });
            agentConfig.SelectedPromptType = PromptType.Plan;
            Assert.False(agentConfig.ArchScope.HasPendingFocus);
        }
        finally
        {
            UserSettingsManager.Instance.Current.EnableArchitectureDag = original;
        }
    }

    [Fact]
    public void FocusNextRun_prefills_an_empty_prompt_leaves_typed_text_and_asks_for_the_prompt_box()
    {
        var original = UserSettingsManager.Instance.Current.EnableArchitectureDag;
        UserSettingsManager.Instance.Current.EnableArchitectureDag = true;
        try
        {
            var sp = PresentationHost.Create();
            var bridge = sp.GetRequiredService<IArchHostBridge>();
            var prompt = sp.GetRequiredService<PromptExecutionViewModel>();
            bridge.SetActiveArchitecture(ArchWithTwoProjects());
            int focusRequests = 0;
            prompt.PromptFocusRequested += () => focusRequests++;

            prompt.UserPrompt = string.Empty;
            bridge.FocusNextRun(PromptType.Plan, new[] { "step:run" });
            Assert.Equal("In Hands ▸ Run: ", prompt.UserPrompt);
            Assert.Equal(1, focusRequests);

            prompt.UserPrompt = "Add retries";
            bridge.FocusNextRun(PromptType.Task, new[] { "sub:core" });
            Assert.Equal("Add retries", prompt.UserPrompt);
            Assert.Equal(2, focusRequests);
        }
        finally
        {
            UserSettingsManager.Instance.Current.EnableArchitectureDag = original;
        }
    }

    private static WonderBuild.Architecture.WorkspaceArchitectureRecord ArchWithTwoProjects() =>
        new(
            "ws-1", "C:/Fake",
            new[]
            {
                new WonderBuild.Architecture.ArchSubsystemNode("sub:core", "Core", "Domain", new[] { "src/Core/**" }, "src/Core"),
                new WonderBuild.Architecture.ArchSubsystemNode("sub:hands", "Hands", "Editor side", new[] { "src/Hands/**" }, "src/Hands",
                    Level1Graph: new WonderBuild.Architecture.ArchLevel1Graph("sub:hands",
                        new[] { new WonderBuild.Architecture.ArchStepNode("step:run", "sub:hands", "Run", "Runs.") },
                        Array.Empty<WonderBuild.Architecture.ArchStepEdge>()))
            },
            Array.Empty<WonderBuild.Architecture.ArchSubsystemEdge>());

    [Fact]
    public void One_scope_edit_raises_one_scope_change_so_the_map_redraws_once()
    {
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = true;
        var profileService = new AgentProfileService(new LlmServiceFactory(), settingsMgr);
        using var agentConfig = new AgentConfigViewModel(profileService, settingsManager: settingsMgr);
        using var bridge = new ArchHostBridge(agentConfig, new ModelProfileCatalog());
        int scopeNotifications = 0;
        bridge.ScopeSelectionChanged += () => scopeNotifications++;

        agentConfig.ArchScope.SetPinnedArchNodes(ArchWithTwoProjects(), new[] { "sub:core" });
        Assert.Equal(1, scopeNotifications);

        scopeNotifications = 0;
        agentConfig.ArchScope.ToggleArchNodeScopeMode();
        Assert.Equal(1, scopeNotifications);

        scopeNotifications = 0;
        agentConfig.ArchScope.ClearPinnedArchNodes();
        Assert.Equal(1, scopeNotifications);
    }

    [Fact]
    public void ArchHostBridge_ForwardsPromptBarScopeModeToggle_AndExposesTheMode()
    {
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = true;
        var profileService = new AgentProfileService(new LlmServiceFactory(), settingsMgr);
        using var agentConfig = new AgentConfigViewModel(profileService, settingsManager: settingsMgr);
        using var bridge = new ArchHostBridge(agentConfig, new ModelProfileCatalog());

        int scopeNotifications = 0;
        bridge.ScopeSelectionChanged += () => scopeNotifications++;

        Assert.Equal(WonderBuild.Architecture.ArchNodeScopeMode.Seeded, bridge.PinnedArchScopeMode);
        agentConfig.ArchScope.ToggleArchNodeScopeMode();

        Assert.Equal(WonderBuild.Architecture.ArchNodeScopeMode.StrictNode, bridge.PinnedArchScopeMode);
        Assert.True(scopeNotifications > 0);
    }

    [Fact]
    public async Task QuickAskContextBuilder_SupportsArchNodeSource_WithSummaryAndAnchoredFiles()
    {
        var sources = new FakeQuickAskSources();
        var staging = new MoqStaging();
        var builder = new QuickAskContextBuilder(
            sources,
            staging,
            () => null,
            nodeId => nodeId == "step:validate"
                ? new ArchQuickAskContext(
                    "step:validate",
                    "Core ▸ Validate License",
                    "Validates Polar token offline-safe",
                    "Architecture Step: Core ▸ Validate License\nPinned Invariant: Fail open offline.",
                    new[] { "src/Core/License.cs" })
                : null);

        var subject = QuickAskSubject.AboutArchNode("step:validate");
        var subjectText = builder.DescribeSubject(subject);
        Assert.Equal("Quick Ask about ▣ Core ▸ Validate License", subjectText.Title);
        Assert.Equal("Validates Polar token offline-safe", subjectText.Detail);

        var states = builder.Describe(subject);
        var archState = Assert.Single(states, s => s.Source == QuickAskSource.ArchNode);
        Assert.True(archState.IsAvailable);

        var block = await builder.BuildAsync(QuickAskSource.ArchNode, subject);
        Assert.NotNull(block);
        Assert.Contains("Fail open offline.", block!.Text);
        Assert.Contains("src/Core/License.cs", block.Text);
    }

    private sealed class FakeQuickAskSources : IQuickAskSources
    {
        public bool IsEditorConnected => true;
        public Task<string> GetJournalAsync(CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> GetOutlineAsync(IReadOnlyList<string>? scopePatterns, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> ReadFilesAsync(IReadOnlyList<string> files, CancellationToken ct) =>
            Task.FromResult(string.Join("\n", files.Select(f => $"[File: {f}]\nclass Stub {{}}")));
        public Task<string?> GetStagedTaskPromptAsync(CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<QuickAskFoundFiles> FindFilesAsync(string question, ModelProviderConfig profile, string? reasoningLevel, IReadOnlyList<string>? scopePatterns, CancellationToken ct) =>
            Task.FromResult(QuickAskFoundFiles.Failed("unused"));
    }

#pragma warning disable CS0067
    private sealed class MoqStaging : IStagingAreaCoordinator
    {
        public event Action? OnMutationQueueStateChanged;
        public event Action<string>? RevisionRequested;
        public event Action<bool>? RegenerateRequested { add { } remove { } }
        public event Action<ScopedMutationId?>? QuickAskRequested;
        public event Action<string>? StatusReported;
        public event Action<IMutationVertexProjection>? MutationFocusRequested;
        public event Action<MutationItemState>? ItemStateChanged;
        public event Action<MutationItemState?>? ArmedItemChanged;
        public event Action<IReadOnlyList<string>>? HydrationFilesRequested;
        public event Action? ChangeSetSettled;
        public event Action? FixErrorsRequested;
        public event Action<IPlanTaskNode>? PlanTaskFocusRequested;
        public event Action<IStagingRunTarget>? SessionStateChanged;
        public event Action? SelectedSessionChanged;
        public void RequestQuickAsk(ScopedMutationId? change) { }
        public void ShowPlan(IPlanGraphSource? plan) { }
        public IPlanGraphSource? ShownPlan => null;
        public void SetLiveRunSelector(Func<Guid, Task> showRun) { }
        public ChangeSet? CurrentChangeSet => null;
        public bool HasArmedMutations => false;
        public object? StagingGraph => null;
        public object? ChangeSetGraph => null;
        public IReadOnlyList<IMutationVertexProjection> OrderedMutationQueue => Array.Empty<IMutationVertexProjection>();
        public MutationItemState? CurrentlyArmedItem => null;
        public IMutationVertexProjection? GetNextPendingMutation() => null;
        public IMutationVertexProjection? NextToApply => null;
        public Task<bool> ArmNextAsync(bool bringEditorForward = true) => Task.FromResult(false);
        public bool CanFocusFirstMutation() => false;
        public Task<IMutationVertexProjection?> PrepareFirstAvailableMutationAsync(CancellationToken ct = default) => Task.FromResult<IMutationVertexProjection?>(null);
        public Guid? SelectedRunId => null;
        public RunDisplayState SelectedDisplay => new();
        public IStagingRunTarget BeginRun(Guid runId, Guid? planTaskId, bool inOwnSession) => throw new NotImplementedException();
        public IStagingRunTarget? ForRun(Guid runId) => null;
        public bool SelectRun(Guid runId) => false;
        public void RemoveRun(Guid runId) { }
        public void Clear() { }
        public void ShowLoadingGraph() { }
        public ChangeSet? AcceptPayload(object payload, IReadOnlyList<string>? hydratedFiles = null, IReadOnlyList<KeptChatHandle>? keptChats = null, Func<string, bool>? isOutsideScope = null) => null;
        public void RequestHydrationFiles(IReadOnlyList<string> files) { }
        public void FinalizeExecution() { }
        public void ShowCorrection(CorrectionStatus status) { }
        public Task RetryMutationAsync(ScopedMutationId targetId) => Task.CompletedTask;
        public Task<bool> ArmMutationAsync(ScopedMutationId scopedId) => Task.FromResult(false);
        public Task<bool> DirectApplyMutationAsync(ScopedMutationId scopedId) => Task.FromResult(false);
        public Task DisarmMutationAsync(string? reason = null) => Task.CompletedTask;
        public Task MarkDoneMutationAsync(ScopedMutationId scopedId) => Task.CompletedTask;
        public Task DiscardMutationAsync(ScopedMutationId scopedId) => Task.CompletedTask;
        public Task LocateAgainMutationAsync() => Task.CompletedTask;
        public Task<bool> PeekInEditorAsync(IMutationVertexProjection mutation, CancellationToken ct = default) => Task.FromResult(false);
        public IMutationVertexProjection? LastDirectApplied => null;
        public Task<bool> ShowAppliedInEditorAsync(IMutationVertexProjection mutation, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> ShowLastAppliedInEditorAsync(CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> DirectApplyAndShowAsync(ScopedMutationId scopedId) => Task.FromResult(false);
        public object? FindChangeSetGraphFor(IMutationVertexProjection mutation) => null;
        public void RejectOpenMutations() { }
        public void RestoreRejectedMutations() { }
        public TaskGraphSnapshot? CaptureGraphSnapshot(string? rawAgentResponse = null) => null;
        public void RestoreGraphSnapshot(TaskGraphSnapshot snapshot) { }
        public void StreamAskResponse(string userPrompt, string partialResponse, string modelName = "", IReadOnlyList<string>? attachedFiles = null) { }
        public void MountAskResponse(string userPrompt, IReadOnlyList<IResponseSegment> segments, string modelName = "", string latencyDisplay = "", string tokensDisplay = "", bool isError = false, IReadOnlyList<string>? attachedFiles = null, bool isTaskOutcome = false) { }
    }
#pragma warning restore CS0067
}
