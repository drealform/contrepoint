using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Context;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Segments;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests : IDisposable
{
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), $"WB_ArchTab_{Guid.NewGuid():N}");

    public ArchTabViewModelTests()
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
    public async Task DisabledMasterSwitch_PerformsZeroRepositoryReadsWrites_AndZeroIpcCalls()
    {
        var harness = CreateHarness(enableArchDag: false);
        using var vm = harness.ViewModel;

        await vm.EnsureLoadedAsync();
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        Assert.False(vm.IsArchitectureDagEnabled);
        Assert.Equal(0, harness.Repo.GetCalls);
        Assert.Equal(0, harness.Repo.SaveCalls);
        Assert.Equal(0, harness.Peripheral.SymbolMapCalls);
        Assert.Null(vm.CurrentArchitecture);
    }

    [Fact]
    public async Task EnabledMasterSwitch_BuildsLevel0_FiltersScopeWithAddToScopePortal_AndPopulatesStagingChips()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        Assert.NotNull(vm.ArchitectureGraph);
        Assert.Equal(2, vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Count());
        Assert.Single(vm.FoundationSubsystems);
        Assert.Single(vm.TestSuiteSubsystems);
        Assert.Equal(2, vm.LinearSpecItems.Count);

        var coreCard = vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core"));
        vm.TogglePinScope(coreCard.NodeId);
        vm.SetFilterScope();

        Assert.Single(vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>());
        var portal = Assert.Single(vm.ArchitectureGraph.Vertices.OfType<ArchPortalVertex>());
        Assert.True(portal.IsOutOfScope);
        Assert.NotNull(portal.AddToScopeCommand);

        portal.AddToScopeCommand!.Execute(null);
        Assert.Equal(2, vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>().Count());

        vm.OpenStructuralView(coreCard.NodeId);
        Assert.True(vm.IsStructuralView);
        Assert.NotEmpty(vm.ArchitectureGraph.Vertices.OfType<ArchStructuralFileVertex>());
        vm.NavigateToLevel0();
        Assert.True(vm.IsLevel0);

        bool activated = false;
        vm.ActivationRequested += () => activated = true;
        var stagingGraph = new StagingGraph();
        var fileVertex = new FileGroupVertex { FilePath = "src/Core/Engine.cs" };
        stagingGraph.AddVertex(fileVertex);
        vm.PopulateStagingArchChips(stagingGraph);

        var chip = Assert.Single(fileVertex.ArchContextChips);
        Assert.Contains("Core", chip.Label);
        chip.NavigateCommand!.Execute(null);
        Assert.True(activated);

        // Plan graph integration: the card gets its subsystem's colour stripe (stable per subsystem id).
        Assert.Equal(ArchSubsystemPalette.ColorFor(coreCard.NodeId), fileVertex.ArchStripeColor);
        Assert.True(fileVertex.HasArchStripe);

        // Task lens: the task's footprint stays lit, the rest dims; Clear brings the map back.
        vm.NavigateToLevel0();
        vm.ShowTaskLens(new ArchTaskLens(2, "Wire the engine", new HashSet<string>(new[] { coreCard.NodeId })));
        Assert.True(vm.HasTaskLens);
        Assert.StartsWith("Task 2 · Wire the engine", vm.TaskLensText);
        var cards = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().ToList();
        Assert.Equal(1.0, cards.Single(c => c.NodeId == coreCard.NodeId).CardOpacity);
        Assert.All(cards.Where(c => c.NodeId != coreCard.NodeId), c => Assert.True(c.CardOpacity <= 0.25));
        vm.ClearTaskLensCommand.Execute(null);
        Assert.False(vm.HasTaskLens);
        Assert.All(vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>(), c => Assert.True(c.CardOpacity > 0.25));
    }

    [Fact]
    public async Task SpatialTopLeftPersistence_AndInlineNoteEditing_WorkDeterministically()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        var coreCard = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core"));
        vm.SaveNodePosition(coreCard.NodeId, 142.4, 288.6);
        var savedSub = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreCard.NodeId);
        Assert.Equal(142.4, savedSub.SavedX);
        Assert.Equal(288.6, savedSub.SavedY);

        // Sort lays the map out again and saves the calculated places: the hand-placed one is gone.
        vm.ResetLayout();
        savedSub = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreCard.NodeId);
        var sortedCard = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == coreCard.NodeId);
        Assert.NotEqual((142.4, 288.6), (savedSub.SavedX ?? 0, savedSub.SavedY ?? 0));
        Assert.Equal(sortedCard.SavedX, savedSub.SavedX);
        Assert.Equal(sortedCard.SavedY, savedSub.SavedY);

        // Inline metadata editing on a card updates the record & QuickAskContext
        coreCard = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.NodeId == coreCard.NodeId);
        coreCard.InvariantNote = "All ledger writes must be idempotent.";

        var updated = vm.CurrentArchitecture!.Subsystems.Single(s => s.Id == coreCard.NodeId);
        Assert.Equal("All ledger writes must be idempotent.", updated.InvariantNote);

        var qaContext = vm.GetQuickAskContext(coreCard.NodeId);
        Assert.NotNull(qaContext);
        Assert.Contains("idempotent", qaContext!.SummaryText);
    }

    [Fact]
    public async Task ForbidPick_ForbidsTheDependency_ListsTheRule_AndOnlyRemoveRuleLiftsIt()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);

        var cards = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().ToList();
        Assert.All(cards, c => Assert.True(c.CanForbid));
        var (source, target) = (cards[0], cards[1]);

        source.ForbidFromCommand!.Execute(null);
        Assert.True(vm.IsPickMode);
        vm.SelectNode(target.NodeId); // selecting the target completes the Forbid pick
        Assert.False(vm.IsPickMode);

        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, source.NodeId, target.NodeId));
        Assert.DoesNotContain(vm.CurrentArchitecture!.SubsystemEdges, e => e.SourceId == source.NodeId && e.TargetId == target.NodeId);

        await vm.RefreshWithSymbolMapAsync(map);
        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, source.NodeId, target.NodeId));
        bool violated = vm.ActiveDivergences.Any(d => d.IsForbidden && d.SourceNodeId == source.NodeId && d.TargetNodeId == target.NodeId);
        Assert.True(violated || vm.ForbiddenRules.Any(r => r.Key == ArchForbiddenEdges.Key(source.NodeId, target.NodeId)));
        Assert.True(vm.HasDivergences);

        // Level 0 has nothing to allow: Allow on a ruled pair changes nothing; Remove rule lifts it.
        var ruledDivergence = new ArchDivergenceEdge(source.NodeId, target.NodeId, "L0", "x", IsForbidden: true);
        vm.AllowDivergenceEdge(ruledDivergence);
        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, source.NodeId, target.NodeId));

        string key = ArchForbiddenEdges.Key(source.NodeId, target.NodeId);
        vm.UnforbidEdge(key);
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, source.NodeId, target.NodeId));
        // Lifting a rule draws the pair again when the code has it, and that is not a new dependency.
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency);
    }

    [Fact]
    public async Task A_refresh_that_adds_a_dependency_lists_it_once_with_Avoid_and_Dismiss()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency); // first load: nothing is new

        // Core's Engine now takes the Orchestration Runner: Core -> Orchestration appears in the code.
        var changed = CreateSampleSymbolMap(engineMethod: "Run(Runner runner)");
        await vm.RefreshWithSymbolMapAsync(changed);
        var membership = ArchSubsystemMembership.For(vm.CurrentArchitecture!, changed);
        string coreId = membership.OwnerOf("src/Core/Engine.cs")!;
        string orchId = membership.OwnerOf("src/Orchestration/Runner.cs")!;
        Assert.Contains(vm.CurrentArchitecture!.SubsystemEdges, e => e.SourceId == coreId && e.TargetId == orchId);

        var notice = Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency);
        Assert.StartsWith("New dependency: ", notice.Text);
        Assert.Contains("(uses Runner)", notice.Text);
        Assert.Equal(new[] { "Avoid", "Dismiss" }, notice.Actions.Select(a => a.Label));

        // Still listed after another refresh of the same code; Dismiss hides it.
        await vm.RefreshWithSymbolMapAsync(changed);
        Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency).Actions.Single(a => a.Label == "Dismiss").Command.Execute(null);
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency);

        // Back to the old code, then the dependency again: listed again, and Avoid turns it into a rule.
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        await vm.RefreshWithSymbolMapAsync(changed);
        Assert.Single(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency).Actions.Single(a => a.Label == "Avoid").Command.Execute(null);
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, coreId, orchId));
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency);
    }

    [Fact]
    public async Task EditMadeWhileRefreshAwaits_SurvivesTheRefresh_AndIsWhatGetsSaved()
    {
        using var dispatcher = new DedicatedThreadDispatcher();
        var git = new GatedGit();
        var harness = CreateHarness(enableArchDag: true, dispatcher, git);
        using var vm = harness.ViewModel;

        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        string coreId = dispatcher.Invoke(() =>
            vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core")).NodeId);

        var gate = git.Block();
        var refresh = Task.Run(() => vm.RefreshWithSymbolMapAsync(map));
        await git.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // The user drags a card and edits its note while the refresh is parked on git.
        dispatcher.Invoke(() =>
        {
            vm.SaveNodePosition(coreId, 321.0, 654.0);
            vm.UpdateNodeMetadata(coreId, invariantNote: "Edited mid-refresh");
        });
        long versionBeforeRefreshCommit = vm.ArchitectureVersion;

        gate.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(vm.ArchitectureVersion > versionBeforeRefreshCommit);
        var arch = vm.CurrentArchitecture!;
        var core = arch.Subsystems.Single(s => s.Id == coreId);
        Assert.Equal(321.0, core.SavedX);
        Assert.Equal(654.0, core.SavedY);
        Assert.Equal("Edited mid-refresh", core.InvariantNote);

        await vm.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var saved = harness.Repo.LastSaved!;
        Assert.Same(arch, saved);
        Assert.Equal(321.0, saved.Subsystems.Single(s => s.Id == coreId).SavedX);
        Assert.Equal("Edited mid-refresh", saved.Subsystems.Single(s => s.Id == coreId).InvariantNote);
    }

    [Fact]
    public async Task PersistQueue_NeverRunsTwoSavesAtOnce_AndWritesTheNewestRecordLast()
    {
        var repo = new SpyArchRepo { SaveDelay = TimeSpan.FromMilliseconds(15) };
        using var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.Zero);
        var records = Enumerable.Range(0, 40)
            .Select(i => WorkspaceArchitectureRecord.Empty("ws-test") with { UpdatedAtUtc = DateTime.UnixEpoch.AddSeconds(i) })
            .ToList();

        for (int i = 0; i < records.Count; i++)
        {
            queue.Enqueue(records[i]);
            if (i % 5 == 0) await Task.Delay(10);
        }

        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, repo.MaxConcurrentSaves);
        Assert.Same(records[^1], repo.LastSaved);
        Assert.True(repo.SaveCalls < records.Count, "Bursts of edits should be coalesced into fewer saves.");
        var savedOrder = repo.SavedHistory.Select(r => r.UpdatedAtUtc).ToList();
        Assert.Equal(savedOrder.OrderBy(t => t).ToList(), savedOrder);
    }

    [Fact]
    public async Task RapidEdits_AreSavedOneAtATime_AndDisposeFlushesTheNewestRecord()
    {
        var harness = CreateHarness(enableArchDag: true, repo: new SpyArchRepo { SaveDelay = TimeSpan.FromMilliseconds(20) });
        var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var coreId = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core")).NodeId;

        for (int i = 0; i < 12; i++)
        {
            vm.SaveNodePosition(coreId, i * 10, i * 20);
            if (i % 4 == 0) await vm.FlushPendingSavesAsync();
        }

        var newest = vm.CurrentArchitecture;
        vm.Dispose();

        Assert.Equal(1, harness.Repo.MaxConcurrentSaves);
        Assert.Same(newest, harness.Repo.LastSaved);
        Assert.Equal(110.0, harness.Repo.LastSaved!.Subsystems.Single(s => s.Id == coreId).SavedX);
    }

    [Fact]
    public async Task HostBridgeSync_RunsOnTheDispatcherThread_AndPromptBarPinChangesAreCommitted()
    {
        using var dispatcher = new DedicatedThreadDispatcher();
        var harness = CreateHarness(enableArchDag: true, dispatcher, new GatedGit());
        using var vm = harness.ViewModel;

        // Started from a pool thread, as a shell may do; git continuations also land on pool threads.
        await Task.Run(() => vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap()));
        string coreId = dispatcher.Invoke(() =>
            vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core")).NodeId);
        dispatcher.Invoke(() => vm.TogglePinScope(coreId));

        Assert.Equal(new[] { coreId }, harness.Bridge.PinnedArchNodeIds);
        int pushesBeforeHostEdit = harness.Bridge.SyncThreadIds.Count;

        // The prompt-bar chip clears the pins and switches to Strict.
        dispatcher.Invoke(() => harness.Bridge.RaiseHostChange(Array.Empty<string>(), ArchNodeScopeMode.StrictNode));

        var arch = vm.CurrentArchitecture!;
        Assert.Empty(arch.SelectedNodeIds!);
        Assert.Equal(ArchNodeScopeMode.StrictNode, arch.NodeScopeMode);
        Assert.Equal(pushesBeforeHostEdit + 1, harness.Bridge.SyncThreadIds.Count);

        Assert.True(harness.Bridge.SyncThreadIds.Count >= 3);
        Assert.All(harness.Bridge.SyncThreadIds, id => Assert.Equal(dispatcher.ThreadId, id));

        await vm.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ArchNodeScopeMode.StrictNode, harness.Repo.LastSaved!.NodeScopeMode);
    }

    [Fact]
    public async Task RenamedSymbol_InvalidatesItsSubsystemsCachedExactEdges_WhileAnotherSubsystemsCacheSurvives()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;

        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        var membership = ArchSubsystemMembership.For(vm.CurrentArchitecture!, map);
        string coreId = membership.OwnerOf("src/Core/Engine.cs")!;
        string orchestrationId = membership.OwnerOf("src/Orchestration/Runner.cs")!;
        Assert.NotEqual(coreId, orchestrationId);

        var edge = new ArchSymbolCallEdge("src/Orchestration/Runner.cs", "Runner.Execute", "src/Core/Engine.cs", "Engine.Run", 5);
        vm.CacheExactCallEdges(coreId, new[] { edge });
        vm.CacheExactCallEdges(orchestrationId, new[] { edge });

        // A fresh map with the same outlines keeps both.
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        var cached = vm.CollectCachedExactEdges();
        Assert.True(cached.ContainsKey(coreId));
        Assert.True(cached.ContainsKey(orchestrationId));

        // Same file and symbol counts, but Core's method was renamed: only Core's edges are stale.
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap(engineMethod: "Start(IDto dto)"));
        cached = vm.CollectCachedExactEdges();
        Assert.False(cached.ContainsKey(coreId));
        Assert.True(cached.ContainsKey(orchestrationId));
    }

    [Fact]
    public async Task FailingSymbolMapFetch_SetsStatusMessage_AndNoExceptionEscapes()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.Connected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromException<WorkspaceSymbolMapPayload?>(new InvalidOperationException("outline pipe broke"));
        using var vm = harness.ViewModel;

        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("outline pipe broke", vm.StatusMessage);
        Assert.False(vm.IsBusy);

        vm.StatusMessage = string.Empty;
        await vm.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("outline pipe broke", vm.StatusMessage);

        vm.StatusMessage = string.Empty;
        await vm.RefreshCommandAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("outline pipe broke", vm.StatusMessage);
        Assert.Equal(3, harness.Peripheral.SymbolMapCalls);
    }

    // The editor connected to another folder and the tab kept showing the previous folder's map until Re-baseline.
    [Fact]
    public async Task OpeningTheTabAfterAWorkspaceSwitch_LoadsTheNewWorkspacesMap()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.Connected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        using var vm = harness.ViewModel;
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("ws-test", vm.CurrentArchitecture!.WorkspaceKey);

        harness.Bridge.WorkspaceKey = "ws-other";
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("ws-other", vm.CurrentArchitecture!.WorkspaceKey);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task AWorkspaceSwitchWhileTheTabIsLoaded_RefreshesIt_AndTheSameWorkspaceDoesNot()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.Connected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        using var vm = harness.ViewModel;
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(10));

        harness.Bridge.RaiseWorkspaceChanged(); // the same workspace: nothing to do
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        harness.Bridge.WorkspaceKey = "ws-other";
        harness.Bridge.RaiseWorkspaceChanged();
        for (int i = 0; i < 200 && vm.CurrentArchitecture?.WorkspaceKey != "ws-other"; i++) await Task.Delay(25);
        Assert.Equal("ws-other", vm.CurrentArchitecture?.WorkspaceKey);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task ConcurrentEnsureLoaded_FetchesTheSymbolMapOnce_AndRefreshesDuringARunCoalesce()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.Connected = true;
        var firstFetch = new TaskCompletionSource<WorkspaceSymbolMapPayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondFetch = new TaskCompletionSource<WorkspaceSymbolMapPayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Peripheral.SymbolMapSource = call => call switch
        {
            1 => firstFetch.Task,
            2 => secondFetch.Task,
            _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap())
        };
        using var vm = harness.ViewModel;

        var first = vm.EnsureLoadedAsync();
        var second = vm.EnsureLoadedAsync();
        firstFetch.SetResult(CreateSampleSymbolMap());
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
        Assert.NotNull(vm.CurrentArchitecture);

        // Once loaded, opening the tab again does not fetch.
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        // Three refresh requests while one runs: the running one plus a single coalesced follow-up.
        var r1 = vm.RefreshAsync();
        var r2 = vm.RefreshAsync();
        var r3 = vm.RefreshAsync();
        secondFetch.SetResult(CreateSampleSymbolMap());
        await Task.WhenAll(r1, r2, r3).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(3, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task ChangesWhileTabInactive_DoNotReproject_UntilActivation()
    {
        var harness = CreateHarness(enableArchDag: true, tabActive: false);
        using var vm = harness.ViewModel;
        int projections = 0;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ArchTabViewModel.ArchitectureGraph)) projections++;
        };

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        vm.RefreshOverlaysAndStagingChips();
        vm.RefreshOverlaysAndStagingChips();
        vm.SetFilterTask();

        Assert.NotNull(vm.CurrentArchitecture);
        Assert.Equal(0, projections);
        Assert.Null(vm.ArchitectureGraph);

        vm.IsTabActive = true;
        Assert.Equal(1, projections);
        Assert.NotNull(vm.ArchitectureGraph);

        // Hiding and showing again with nothing changed in between does not redraw.
        vm.IsTabActive = false;
        vm.IsTabActive = true;
        Assert.Equal(1, projections);

        // While shown, a change redraws at once.
        vm.RefreshOverlaysAndStagingChips();
        Assert.Equal(2, projections);
    }

    [Fact]
    public async Task UnsavedAnchoredFile_ShowsEditedUnsavedCard_AskingTheEditorOncePerPass()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var actions = new StubWorkspaceActions { Connected = true, DirtyFiles = new[] { "C:\\FakeRepo\\src\\Core\\Engine.cs" } };
        var harness = CreateHarness(enableArchDag: true, repo: repo, workspaceActions: actions);
        using var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());

        Assert.Equal(1, actions.ListCalls);
        var step = vm.LastReport.SubsystemResults[coreId].StepResults["step:engine"];
        Assert.Equal(ArchNodeStaleness.Edited, step.Staleness);
        Assert.True(step.IsUnsaved);

        vm.ZoomInSubsystem(coreId);
        var card = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>());
        Assert.Equal("● Unsaved", card.StalenessBadgeText);
        Assert.Equal("● Unsaved", card.StatusBadgeText);
        Assert.Equal(ArchStatusBadgeKind.Unsaved, card.StatusBadgeKind);
    }

    [Fact]
    public async Task UnsavedFiles_AreNotAskedWhenTheEditorIsDisconnectedOrTheFeatureIsOff_AndAFailedAnswerChangesNothing()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();

        // Feature off: no call at all.
        var offActions = new StubWorkspaceActions { Connected = true, DirtyFiles = new[] { "src/Core/Engine.cs" } };
        using (var off = CreateHarness(enableArchDag: false, repo: repo, workspaceActions: offActions).ViewModel)
        {
            await off.EnsureLoadedAsync();
            await off.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        }
        Assert.Equal(0, offActions.ListCalls);

        // Disconnected: no call, the disk state stands.
        var disconnected = new StubWorkspaceActions { Connected = false, DirtyFiles = new[] { "src/Core/Engine.cs" } };
        using (var vm = CreateHarness(enableArchDag: true, repo: repo, workspaceActions: disconnected).ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
            Assert.Equal(0, disconnected.ListCalls);
            Assert.Equal(ArchNodeStaleness.Clean, vm.LastReport.SubsystemResults[coreId].StepResults["step:engine"].Staleness);
        }

        // The call fails: treated as no unsaved files, no failure shown.
        var failing = new StubWorkspaceActions { Connected = true, Throw = true };
        using (var vm = CreateHarness(enableArchDag: true, repo: repo, workspaceActions: failing).ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
            Assert.Equal(1, failing.ListCalls);
            var step = vm.LastReport.SubsystemResults[coreId].StepResults["step:engine"];
            Assert.Equal(ArchNodeStaleness.Clean, step.Staleness);
            Assert.False(step.IsUnsaved);
            Assert.DoesNotContain("failed", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>A repository holding the sample map's record with one Level 1 step anchored on Engine.Run.</summary>
    private async Task<(SpyArchRepo Repo, string CoreId)> SeedRepoWithEngineStepAsync()
    {
        var repo = new SpyArchRepo();
        WorkspaceArchitectureRecord record;
        var map = CreateSampleSymbolMap();
        using (var seed = CreateHarness(enableArchDag: true, repo: repo).ViewModel)
        {
            await seed.RefreshWithSymbolMapAsync(map);
            record = seed.CurrentArchitecture!;
        }

        string coreId = ArchSubsystemMembership.For(record, map).OwnerOf("src/Core/Engine.cs")!;
        var level1 = new ArchLevel1Graph(
            coreId,
            new[]
            {
                new ArchStepNode("step:engine", coreId, "Run engine", "Runs", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty, HashVersion: ArchSymbolUtilities.CurrentHashVersion) })
            },
            Array.Empty<ArchStepEdge>());
        var seeded = record with
        {
            Subsystems = record.Subsystems
                .Select(s => string.Equals(s.Id, coreId, StringComparison.OrdinalIgnoreCase) ? s with { Level1Graph = level1 } : s)
                .ToList()
        };
        await repo.SaveArchitectureAsync(seeded);
        return (repo, coreId);
    }

    private sealed class StubWorkspaceActions : IEditorWorkspaceActions
    {
        private int _listCalls;
        public bool Connected { get; set; }
        public bool Throw { get; set; }
        public IReadOnlyList<string> DirtyFiles { get; set; } = Array.Empty<string>();
        public int ListCalls => Volatile.Read(ref _listCalls);
        public bool IsConnected => Connected;

        public Task<IReadOnlyList<string>> ListDirtyFilesAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _listCalls);
            if (Throw) throw new InvalidOperationException("editor went away");
            return Task.FromResult(DirtyFiles);
        }

        public Task<IReadOnlyList<string>> SaveAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task ShowCommitChangesAsync(ShowCommitChangesPayload payload, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static WorkspaceSymbolMapPayload CreateGroupedSymbolMap()
    {
        static FileSymbolOutline Type(string path, string name, string method) =>
            new(path, new[] { new OutlineSymbol(name, "class", 1, 20, new[] { new OutlineSymbol(method, "method", 3, 9) }) });

        return new WorkspaceSymbolMapPayload(new[]
        {
            Type("src/Acme.Core.A/Engine.cs", "Engine", "Run()"),
            Type("src/Acme.Core.B/Ledger.cs", "Ledger", "Post()"),
            Type("src/Acme.Core.C/Rules.cs", "Rules", "Check()"),
            Type("src/Acme.Ui.Web/Page.cs", "Page", "Show(Engine engine)"),
            Type("src/Acme.Ui.Admin/Panel.cs", "Panel", "Edit(Ledger ledger)"),
            Type("src/Acme.Ui.Mobile/Screen.cs", "Screen", "Draw()"),
            Type("src/Acme.Infra.Db/Store.cs", "Store", "Save(Ledger ledger)"),
            Type("src/Acme.Infra.Queue/Bus.cs", "Bus", "Send()"),
            Type("src/Acme.Infra.Cache/Cache.cs", "Cache", "Get()"),
            Type("src/Acme.Tools/Tool.cs", "Tool", "Main()")
        }, WorkspaceRoot: "C:/FakeRepo");
    }

    [Fact]
    public async Task Auto_group_shows_group_cards_with_aggregated_edges_and_clears_the_ungrouped_hint()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());

        // The first load auto-groups (more than 8 ungrouped projects, no groups yet); ungroup everything to start over.
        foreach (var g in vm.CurrentArchitecture!.SubsystemGroups!.ToList()) vm.Ungroup(g.Id);

        Assert.True(vm.HasUngroupedHint);
        Assert.StartsWith("10 projects ungrouped", vm.UngroupedHintText);
        Assert.Equal(10, vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Count());
        Assert.False(vm.CanRefineSubsystems); // no refine service in this harness: nothing to estimate or send

        vm.AutoGroup();

        Assert.False(vm.HasUngroupedHint);
        var groups = vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().OrderBy(g => g.NodeId).ToList();
        Assert.Equal(new[] { "grp:core", "grp:infra", "grp:ui" }, groups.Select(g => g.NodeId).ToArray());
        Assert.Equal(3, groups[0].MemberCount);
        var standalone = Assert.Single(vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>());
        Assert.Equal("Acme.Tools", standalone.Title);

        var uiToCore = (StagingEdge)vm.ArchitectureGraph.Edges.Single(e =>
            e.Source is ArchGroupVertex { NodeId: "grp:ui" } && e.Target is ArchGroupVertex { NodeId: "grp:core" });
        int expectedRefs = vm.CurrentArchitecture!.SubsystemEdges
            .Where(e => e.SourceId.StartsWith("sub:src/acme.ui.", StringComparison.Ordinal) && e.TargetId.StartsWith("sub:src/acme.core.", StringComparison.Ordinal))
            .Sum(e => e.ReferenceCount);
        Assert.True(expectedRefs >= 2);
        Assert.Equal($"{expectedRefs} refs", uiToCore.ConditionLabel);
        Assert.DoesNotContain(vm.ArchitectureGraph.Edges, e => e.Source == e.Target);
        Assert.Contains(vm.LinearSpecItems, i => i.KindLabel == "Group" && i.Title == "Core");

        // Persisted as an overlay: members keep their ids.
        var record = vm.CurrentArchitecture!;
        Assert.Equal(10, record.Subsystems.Count);
        Assert.Equal(3, record.SubsystemGroups!.Count);
    }

    [Fact]
    public async Task An_open_group_lists_the_foundations_its_projects_use_and_no_others()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        vm.AutoGroup();
        // Acme.Core.A, which the UI's Web uses (the infra group's Db uses only B), becomes a foundation.
        string a = vm.CurrentArchitecture!.Subsystems.Single(s => s.Title == "Acme.Core.A").Id;
        vm.ToggleFoundationTier(a);
        Assert.True(vm.HasFoundations);

        vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:ui").OpenCommand!.Execute(null);
        Assert.True(vm.IsGroupView);
        Assert.True(vm.ShowsProjectStrip);
        Assert.Equal(new[] { "Acme.Core.A" }, vm.FoundationSubsystems.Select(f => f.Title));
        Assert.True(vm.HasFoundations);
        // Test suites stay on the project map.
        Assert.False(vm.HasTestSuites);

        vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>().Single(p => p.TargetSubsystemId == "grp:core").NavigateCommand!.Execute(null);
        vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>().Single(p => p.TargetSubsystemId == "grp:infra").NavigateCommand!.Execute(null);
        Assert.Equal("grp:infra", vm.ActiveGroupId);
        Assert.Empty(vm.FoundationSubsystems);
        Assert.False(vm.HasFoundations);
    }

    [Fact]
    public async Task Open_group_shows_members_and_portals_and_pin_and_ungroup_work_on_the_members()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        vm.AutoGroup();

        var core = vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core");
        core.OpenCommand!.Execute(null);

        Assert.True(vm.IsGroupView);
        Assert.Equal("Core", vm.Breadcrumb[^1].Label);
        var members = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Select(v => v.Title).OrderBy(t => t).ToArray();
        Assert.Equal(new[] { "Acme.Core.A", "Acme.Core.B", "Acme.Core.C" }, members);
        Assert.All(vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>(), v => Assert.NotNull(v.MapLevel1Command));
        var portals = vm.ArchitectureGraph.Vertices.OfType<ArchPortalVertex>().ToList();
        Assert.Equal(new[] { "grp:infra", "grp:ui" }, portals.Select(p => p.TargetSubsystemId).OrderBy(id => id).ToArray());
        Assert.All(portals, p => Assert.True(p.IsIncoming));
        Assert.Equal(3, vm.ArchitectureGraph.Edges.Count()); // Web→A, Admin→B, Db→B through two portals
        Assert.Equal(3, vm.LinearSpecItems.Count);

        // A portal to another group opens that group.
        portals.Single(p => p.TargetSubsystemId == "grp:ui").NavigateCommand!.Execute(null);
        Assert.Equal("grp:ui", vm.ActiveGroupId);

        vm.NavigateToLevel0();
        core = vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core");
        core.TogglePinScopeCommand!.Execute(null);
        var pins = vm.CurrentArchitecture!.SelectedNodeIds!;
        Assert.Equal(3, pins.Count);
        Assert.All(pins, id => Assert.StartsWith("sub:src/acme.core.", id));
        Assert.True(vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core").IsScopePinned);

        // Scope filter keeps working at group level: the pinned group shows, the others become portals.
        vm.SetFilterScope();
        Assert.Equal("grp:core", Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>()).NodeId);
        Assert.NotEmpty(vm.ArchitectureGraph.Vertices.OfType<ArchPortalVertex>());
        vm.SetFilterAll();

        // Rename marks the group user-edited; Auto-group keeps it.
        core = vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core");
        core.Title = "Domain";
        Assert.True(vm.CurrentArchitecture!.SubsystemGroups!.Single(g => g.Id == "grp:core").IsUserEdited);
        vm.AutoGroup();
        Assert.Equal("Domain", vm.CurrentArchitecture!.SubsystemGroups!.Single(g => g.Id == "grp:core").Title);

        core = vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core");
        core.UngroupCommand!.Execute(null);
        Assert.Equal(2, vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Count());
        Assert.Equal(4, vm.ArchitectureGraph.Vertices.OfType<ArchSubsystemVertex>().Count());
        Assert.Equal(3, vm.CurrentArchitecture!.SelectedNodeIds!.Count); // pins are the members' own and stay

        // Navigating to a grouped subsystem opens its group.
        var web = vm.CurrentArchitecture.Subsystems.Single(s => s.Title == "Acme.Ui.Web");
        vm.NavigateToNode(web.Id);
        Assert.True(vm.IsGroupView);
        Assert.Equal("grp:ui", vm.ActiveGroupId);
    }

    [Fact]
    public async Task Groups_cost_nothing_when_the_feature_is_off()
    {
        var harness = CreateHarness(enableArchDag: false);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        vm.AutoGroup();
        await vm.RefineSubsystemsAsync();

        Assert.Null(vm.CurrentArchitecture);
        Assert.Equal(0, harness.Repo.SaveCalls);
        Assert.False(vm.HasUngroupedHint);
    }

    private (ArchTabViewModel ViewModel, StubHostBridge Bridge, SpyArchRepo Repo, StubPeripheral Peripheral) CreateHarness(
        bool enableArchDag,
        IUiDispatcher? dispatcher = null,
        IWorkspaceGit? git = null,
        SpyArchRepo? repo = null,
        bool tabActive = true,
        IEditorWorkspaceActions? workspaceActions = null,
        WonderBuild.Architecture.Llm.ArchLevel1ExtractionService? extraction = null,
        ModelProviderConfig? profile = null)
    {
        // The dialog answers a test set (_confirmation): null, destructive actions run without asking.
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = enableArchDag;
        var bridge = new StubHostBridge { Profile = profile };
        var peripheral = new StubPeripheral();
        var staging = new StubStagingCoordinator();
        var symbolSource = new WorkspaceSymbolContextSource(peripheral);
        repo ??= new SpyArchRepo();

        var vm = new ArchTabViewModel(
            dispatcher ?? new ImmediateDispatcher(),
            settingsMgr,
            bridge,
            staging,
            peripheral,
            symbolSource,
            architectureRepo: repo,
            git: git,
            extractionService: extraction,
            workspaceActions: workspaceActions,
            confirmation: _confirmation);
        vm.IsTabActive = tabActive;

        return (vm, bridge, repo, peripheral);
    }

    private static WorkspaceSymbolMapPayload CreateSampleSymbolMap(string engineMethod = "Run(IDto dto)") =>
        new(
            Outlines: new[]
            {
                new FileSymbolOutline("src/Contracts/IDto.cs", new[] { new OutlineSymbol("IDto", "interface", 1, 5) }),
                new FileSymbolOutline("src/Core/Engine.cs", new[]
                {
                    new OutlineSymbol("Engine : IDto", "class", 1, 20, new[] { new OutlineSymbol(engineMethod, "method", 3, 10) })
                }),
                new FileSymbolOutline("src/Orchestration/Runner.cs", new[]
                {
                    new OutlineSymbol("Runner", "class", 1, 20, new[] { new OutlineSymbol("Execute(Engine engine, IDto dto)", "method", 3, 12) })
                }),
                new FileSymbolOutline("tests/Core.Tests/EngineTests.cs", new[]
                {
                    new OutlineSymbol("EngineTests", "class", 1, 15, new[] { new OutlineSymbol("Runs(Engine engine)", "method", 3, 8) })
                })
            },
            WorkspaceRoot: "C:/FakeRepo");

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public T Invoke<T>(Func<T> func) => func();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task InvokeAsync(Func<Task> action) => action();
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
    }

    /// <summary>A real single UI thread: work posted from other threads runs there, in order.</summary>
    private sealed class DedicatedThreadDispatcher : IUiDispatcher, IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;

        public DedicatedThreadDispatcher()
        {
            _thread = new Thread(() =>
            {
                foreach (var work in _queue.GetConsumingEnumerable()) work();
            }) { IsBackground = true, Name = "Test UI thread" };
            _thread.Start();
        }

        public int ThreadId => _thread.ManagedThreadId;
        private bool CheckAccess() => Thread.CurrentThread == _thread;

        public void Invoke(Action action)
        {
            if (CheckAccess()) { action(); return; }
            InvokeAsync(action).GetAwaiter().GetResult();
        }

        public T Invoke<T>(Func<T> callback) =>
            CheckAccess() ? callback() : InvokeAsync(callback).GetAwaiter().GetResult();

        public Task InvokeAsync(Action action) =>
            InvokeAsync<bool>(() => { action(); return true; });

        public Task<T> InvokeAsync<T>(Func<T> callback)
        {
            if (CheckAccess()) return Task.FromResult(callback());
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _queue.Add(() =>
            {
                try { tcs.SetResult(callback()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            return tcs.Task;
        }

        public void Dispose() => _queue.CompleteAdding();
    }

    /// <summary>Git whose HEAD lookup can be held open, to park a refresh mid-flight.</summary>
    private sealed class GatedGit : IWorkspaceGit
    {
        private volatile TaskCompletionSource? _gate;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Block()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _gate = gate;
            return gate;
        }

        public async Task<string?> GetHeadShaAsync(string workspaceRoot, CancellationToken ct = default)
        {
            await Task.Yield();
            var gate = _gate;
            if (gate != null)
            {
                Entered.TrySetResult();
                await gate.Task.WaitAsync(ct);
            }
            return "0123456789abcdef";
        }

        public Task<string?> GetCurrentBranchAsync(string workspaceRoot, CancellationToken ct = default) => Task.FromResult<string?>("main");

        public Task<GitWorkspaceStatus> GetStatusAsync(string workspaceRoot, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitCommitInfo> CommitAllAsync(string workspaceRoot, string message, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> DescribeChangesAsync(string workspaceRoot, int maxChars, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GitFileChange>> GetCommitFilesAsync(string workspaceRoot, string sha, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitRevertResult> RevertAsync(string workspaceRoot, string sha, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitCommitInfo?> FindRevertOfAsync(string workspaceRoot, string sha, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitPushPreview> GetPushPreviewAsync(string workspaceRoot, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GitPushResult> PushAsync(string workspaceRoot, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class StubModelChoice : ViewModelBase, IModelChoice
    {
        public ObservableCollection<string> AvailableProfiles { get; } = new() { "Default" };
        public ObservableCollection<string> AvailableReasoningLevels { get; } = new() { "None", "Medium" };
        public string? SelectedProfileName { get; set; } = "Default";
        public string SelectedReasoningLevel { get; set; } = "Medium";
        public int ReasoningSliderIndex { get; set; } = 1;
        public ICommand CycleReasoningLevelCommand { get; } = new RelayCommand(() => { });
    }

#pragma warning disable CS0067
    private sealed class StubHostBridge : IArchHostBridge
    {
        private readonly object _gate = new();
        private readonly List<int> _syncThreadIds = new();
        private List<string> _pinned = new();
        private ArchNodeScopeMode _mode = ArchNodeScopeMode.Seeded;
        public event Action? ScopeSelectionChanged;
        public event Action? WorkspaceChanged;
        public void RaiseWorkspaceChanged() => WorkspaceChanged?.Invoke();
        public bool PlanHandoffCalled { get; private set; }
        public IModelChoice ExtractionModelChoice { get; } = new StubModelChoice();
        public string? WorkspaceKey { get; set; } = "ws-test";
        public string? WorkspaceRootPath => "C:/FakeRepo";
        public string ActiveFilePath => string.Empty;
        public IReadOnlyList<string> PinnedArchNodeIds => _pinned;
        public ArchNodeScopeMode PinnedArchScopeMode => _mode;
        public WorkspaceArchitectureRecord? LastArchitecture { get; private set; }

        /// <summary>Managed thread id of every architecture push from the tab.</summary>
        public IReadOnlyList<int> SyncThreadIds { get { lock (_gate) return _syncThreadIds.ToList(); } }

        public ModelProviderConfig? Profile { get; init; }
        public ModelProviderConfig? ResolveProfile(string? profileName) => Profile;
        public IReadOnlyList<WorkspaceScopeDefinition> GetSelectedFolderScopes() => Array.Empty<WorkspaceScopeDefinition>();

        // Like AgentConfigViewModel, a push raises the scope-changed notification back at the tab.
        public void SetPinnedArchNodes(WorkspaceArchitectureRecord architecture, IEnumerable<string> nodeIds, ArchNodeScopeMode? mode = null)
        {
            lock (_gate) _syncThreadIds.Add(Environment.CurrentManagedThreadId);
            LastArchitecture = architecture;
            _pinned = nodeIds.ToList();
            if (mode.HasValue) _mode = mode.Value;
            ScopeSelectionChanged?.Invoke();
        }

        public void SetActiveArchitecture(WorkspaceArchitectureRecord? architecture)
        {
            lock (_gate) _syncThreadIds.Add(Environment.CurrentManagedThreadId);
            LastArchitecture = architecture;
        }

        public WorkspaceSymbolMapPayload? LastSymbolMap { get; private set; }

        public void SetArchSymbolMap(WorkspaceSymbolMapPayload? symbolMap) => LastSymbolMap = symbolMap;

        /// <summary>Simulates the prompt-bar chip changing the pins or the scope mode.</summary>
        public void RaiseHostChange(IEnumerable<string> pins, ArchNodeScopeMode mode)
        {
            _pinned = pins.ToList();
            _mode = mode;
            ScopeSelectionChanged?.Invoke();
        }

        public PlanRecord? ActivePlan { get; set; }
        public PlanRecord? GetActivePlanRecord() => ActivePlan;
        public IReadOnlyList<string>? LastFocusIds { get; private set; }

        public bool TaskHandoffCalled { get; private set; }
        public string? LastSuggestedPrompt { get; private set; }

        public void FocusNextRun(PromptType runType, IReadOnlyList<string> nodeIds, string? suggestedPrompt = null)
        {
            if (runType == PromptType.Task) TaskHandoffCalled = true;
            else PlanHandoffCalled = true;
            LastFocusIds = nodeIds.ToList();
            LastSuggestedPrompt = suggestedPrompt;
        }
        public void Dispose() { }
    }

    private sealed class SpyArchRepo : IWorkspaceArchitectureRepository
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, WorkspaceArchitectureRecord> _store = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<WorkspaceArchitectureRecord> _savedHistory = new();
        private int _getCalls;
        private int _saveCalls;
        private int _inFlight;
        private int _maxInFlight;

        public TimeSpan SaveDelay { get; init; }
        public int GetCalls => Volatile.Read(ref _getCalls);
        public int SaveCalls => Volatile.Read(ref _saveCalls);
        public int MaxConcurrentSaves => Volatile.Read(ref _maxInFlight);
        public IReadOnlyList<WorkspaceArchitectureRecord> SavedHistory { get { lock (_gate) return _savedHistory.ToList(); } }
        public WorkspaceArchitectureRecord? LastSaved { get { lock (_gate) return _savedHistory.LastOrDefault(); } }

        public Task<WorkspaceArchitectureRecord?> GetArchitectureAsync(string workspaceKey, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _getCalls);
            lock (_gate)
            {
                _store.TryGetValue(workspaceKey, out var rec);
                return Task.FromResult(rec);
            }
        }

        public async Task SaveArchitectureAsync(WorkspaceArchitectureRecord record, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _saveCalls);
            int now = Interlocked.Increment(ref _inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
            {
            }

            try
            {
                if (SaveDelay > TimeSpan.Zero) await Task.Delay(SaveDelay, ct);
                lock (_gate)
                {
                    _store[record.WorkspaceKey] = record;
                    _savedHistory.Add(record);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public Task DeleteArchitectureAsync(string workspaceKey, CancellationToken ct = default)
        {
            lock (_gate) _store.Remove(workspaceKey);
            return Task.CompletedTask;
        }
    }

    private sealed class StubPeripheral : IEditorPeripheral
    {
        private int _symbolMapCalls;
        public int SymbolMapCalls => Volatile.Read(ref _symbolMapCalls);
        public bool Connected { get; set; }
        public bool IsConnected => Connected;

        /// <summary>Answers the n-th (1-based) symbol-map request; unset answers with no map.</summary>
        public Func<int, Task<WorkspaceSymbolMapPayload?>>? SymbolMapSource { get; set; }
        public event Action<string, bool>? ConnectionStatusChanged;
        public event Action<string, int>? ActiveFileChanged;
        public event Action<MutationStatusEventPayload>? MutationStatusChanged;
        public event Action<MutationDisarmedEventPayload>? MutationDisarmed;
        public event Action? FocusRequested;
        public event Action? CloseRequested;

        public Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default) => Task.FromResult<ActiveFileData?>(null);
        public Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default) => Task.FromResult<WorkspaceInfoPayload?>(null);
        public Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string)>>(Array.Empty<(string, string)>());
        public Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, CancellationToken ct = default)
        {
            int call = Interlocked.Increment(ref _symbolMapCalls);
            return SymbolMapSource?.Invoke(call) ?? Task.FromResult<WorkspaceSymbolMapPayload?>(null);
        }
        public Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>());
        public Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), Array.Empty<string>()));
        public Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
        public Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) =>
            Task.FromResult(new ApplyMutationResultPayload(false, false, "stub"));
        public Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
        /// <summary>The files the editor was asked to open, in order.</summary>
        public List<string> NavigatedPaths { get; } = new();
        public Task<bool> NavigateAndSelectAsync(string filePath, string searchAnchor, string? targetSymbol = null, bool isFullSymbol = false, string? action = "ReplaceBlock", CancellationToken ct = default)
        {
            NavigatedPaths.Add(filePath);
            return Task.FromResult(false);
        }
        public Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default) => Task.FromResult(false);
        public IpcHealthSnapshot GetHealthSnapshot() => new(false, "stub", 0, 0, 0, 0, 0, null);
    }

    private sealed class StubStagingCoordinator : IStagingAreaCoordinator
    {
        public event Action? OnMutationQueueStateChanged;
        public event Action<string>? RevisionRequested;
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
