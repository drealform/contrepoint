using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests : ArchTabTestBase
{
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
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(30));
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
        await vm.PendingReevaluation.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(ArchForbiddenEdges.IsForbidden(vm.CurrentArchitecture, coreId, orchId));
        Assert.DoesNotContain(vm.Issues, i => i.Kind == ArchIssueKind.NewDependency);
    }

    [Fact]
    public async Task EditMadeWhileRefreshAwaits_SurvivesTheRefresh_AndIsWhatGetsSaved()
    {
        using var dispatcher = new DedicatedThreadDispatcher();
        var git = new FakeWorkspaceGit { HeadSha = "0123456789abcdef", Branch = "main" };
        var harness = CreateHarness(enableArchDag: true, dispatcher, git);
        using var vm = harness.ViewModel;

        var map = CreateSampleSymbolMap();
        await vm.RefreshWithSymbolMapAsync(map);
        string coreId = dispatcher.Invoke(() =>
            vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core")).NodeId);

        var gate = git.BlockHeadLookup();
        var refresh = Task.Run(() => vm.RefreshWithSymbolMapAsync(map));
        await git.HeadLookupEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // The user drags a card and edits its note while the refresh is parked on git.
        dispatcher.Invoke(() =>
        {
            vm.SaveNodePosition(coreId, 321.0, 654.0);
            vm.UpdateNodeMetadata(coreId, invariantNote: "Edited mid-refresh");
        });
        long versionBeforeRefreshCommit = vm.ArchitectureVersion;

        gate.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(vm.ArchitectureVersion > versionBeforeRefreshCommit);
        var arch = vm.CurrentArchitecture!;
        var core = arch.Subsystems.Single(s => s.Id == coreId);
        Assert.Equal(321.0, core.SavedX);
        Assert.Equal(654.0, core.SavedY);
        Assert.Equal("Edited mid-refresh", core.InvariantNote);

        await vm.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var saved = harness.Repo.LastSaved!;
        Assert.Same(arch, saved);
        Assert.Equal(321.0, saved.Subsystems.Single(s => s.Id == coreId).SavedX);
        Assert.Equal("Edited mid-refresh", saved.Subsystems.Single(s => s.Id == coreId).InvariantNote);
    }

    [Fact]
    public async Task PersistQueue_NeverRunsTwoSavesAtOnce_AndWritesTheNewestRecordLast()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repo = new SpyArchRepo
        {
            OnSaveAsync = async (call, _, ct) =>
            {
                if (call == 1)
                {
                    firstEntered.TrySetResult();
                    await firstGate.Task.WaitAsync(ct);
                }
                else if (call == 2)
                {
                    secondEntered.TrySetResult();
                    await secondGate.Task.WaitAsync(ct);
                }
            }
        };
        using var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.Zero);
        var records = Enumerable.Range(0, 40)
            .Select(i => WorkspaceArchitectureRecord.Empty("ws-test") with { UpdatedAtUtc = DateTime.UnixEpoch.AddSeconds(i) })
            .ToList();

        queue.Enqueue(records[0]);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        for (int i = 1; i <= 20; i++) queue.Enqueue(records[i]);
        firstGate.SetResult();

        await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        for (int i = 21; i < records.Count; i++) queue.Enqueue(records[i]);
        secondGate.SetResult();

        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, repo.MaxConcurrentSaves);
        Assert.Same(records[^1], repo.LastSaved);
        Assert.True(repo.SaveCalls < records.Count, "Bursts of edits should be coalesced into fewer saves.");
        var savedOrder = repo.SavedHistory.Select(r => r.UpdatedAtUtc).ToList();
        Assert.Equal(savedOrder.OrderBy(t => t).ToList(), savedOrder);
    }

    [Fact]
    public async Task AFailedSave_FailsTheFlush_AndIsSavedByTheNextFlush()
    {
        bool fail = true;
        var repo = new SpyArchRepo
        {
            OnSaveAsync = (_, _, _) => fail ? Task.FromException(new IOException("disk full")) : Task.CompletedTask
        };
        using var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.Zero);
        var record = WorkspaceArchitectureRecord.Empty("ws-test");

        queue.Enqueue(record);
        var error = await Assert.ThrowsAsync<IOException>(() => queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Contains("disk full", error.Message);
        Assert.Null(repo.LastSaved);

        fail = false;
        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Same(record, repo.LastSaved);
        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30)); // nothing left: no error, no save
        Assert.Single(repo.SavedHistory);
    }

    [Fact]
    public async Task Closing_RetriesASaveThatKeepsFailing_WhileTheTimeAllows()
    {
        int failuresLeft = 3;
        var firstTry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repo = new SpyArchRepo
        {
            OnSaveAsync = (_, _, _) =>
            {
                firstTry.TrySetResult();
                return Interlocked.Decrement(ref failuresLeft) >= 0 ? Task.FromException(new IOException("locked")) : Task.CompletedTask;
            }
        };
        var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.Zero);
        var record = WorkspaceArchitectureRecord.Empty("ws-test");

        queue.Enqueue(record);
        await firstTry.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the save is running (and failing) when the app closes
        queue.Dispose();

        Assert.Same(record, repo.LastSaved);
    }

    [Fact]
    public async Task AFlushDuringAPass_RetriesARecordThatAlreadyFailedInIt()
    {
        bool fail = true;
        var otherEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failing = WorkspaceArchitectureRecord.Empty("ws-failing");
        var other = WorkspaceArchitectureRecord.Empty("ws-other");
        var repo = new SpyArchRepo
        {
            OnSaveAsync = async (_, r, ct) =>
            {
                if (ReferenceEquals(r, failing) && fail) throw new IOException("locked");
                if (ReferenceEquals(r, other))
                {
                    otherEntered.TrySetResult();
                    await otherGate.Task.WaitAsync(ct);
                }
            }
        };
        using var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.Zero);

        queue.Enqueue(failing);
        queue.Enqueue(other);
        await otherEntered.Task.WaitAsync(TimeSpan.FromSeconds(30)); // 'failing' already failed in this pass
        fail = false;
        var flush = queue.FlushAsync();
        otherGate.SetResult();
        await flush.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Contains(repo.SavedHistory, r => ReferenceEquals(r, failing));
        Assert.Contains(repo.SavedHistory, r => ReferenceEquals(r, other));
    }

    [Fact]
    public async Task AFailedSave_DoesNotHoldBackAnotherWorkspacesSave_AndANewerRecordReplacesIt()
    {
        var failing = WorkspaceArchitectureRecord.Empty("ws-failing");
        var repo = new SpyArchRepo
        {
            OnSaveAsync = (_, r, _) => ReferenceEquals(r, failing) ? Task.FromException(new IOException("locked")) : Task.CompletedTask
        };
        using var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.FromSeconds(30));
        var other = WorkspaceArchitectureRecord.Empty("ws-other");

        queue.Enqueue(failing);
        queue.Enqueue(other);
        await Assert.ThrowsAsync<IOException>(() => queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Same(other, Assert.Single(repo.SavedHistory));

        var newer = failing with { UpdatedAtUtc = DateTime.UnixEpoch.AddSeconds(9) };
        queue.Enqueue(newer);
        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Same(newer, repo.LastSaved);
    }

    [Fact]
    public async Task TheLastSaveOfAWorkspace_IsNotDroppedByAnotherWorkspacesSave()
    {
        var repo = new SpyArchRepo();
        using var queue = new ArchitecturePersistQueue(repo, debounce: TimeSpan.FromSeconds(30));
        var previous = WorkspaceArchitectureRecord.Empty("ws-previous");
        var next = WorkspaceArchitectureRecord.Empty("ws-next");
        var nextEdited = next with { UpdatedAtUtc = DateTime.UnixEpoch.AddSeconds(5) };

        // The editor switched within the debounce of the previous workspace's last edit.
        queue.Enqueue(previous);
        queue.Enqueue(next);
        queue.Enqueue(nextEdited);
        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var saved = repo.SavedHistory;
        Assert.Equal(2, saved.Count);
        Assert.Same(previous, saved[0]);
        Assert.Same(nextEdited, saved[1]);
    }

    [Fact]
    public async Task RapidEdits_AreSavedOneAtATime_AndDisposeFlushesTheNewestRecord()
    {
        var editEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var editGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool gateNextSave = false;
        var repo = new SpyArchRepo
        {
            OnSaveAsync = async (_, _, ct) =>
            {
                if (gateNextSave)
                {
                    gateNextSave = false;
                    editEntered.TrySetResult();
                    await editGate.Task.WaitAsync(ct);
                }
            }
        };
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        var vm = harness.ViewModel;

        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        await vm.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var coreId = vm.ArchitectureGraph!.Vertices.OfType<ArchSubsystemVertex>().Single(v => v.Title.Contains("Core")).NodeId;

        gateNextSave = true;
        vm.SaveNodePosition(coreId, 0, 0);
        await editEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        for (int i = 1; i < 6; i++) vm.SaveNodePosition(coreId, i * 10, i * 20);
        editGate.SetResult();
        await vm.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(30));

        for (int i = 6; i < 12; i++) vm.SaveNodePosition(coreId, i * 10, i * 20);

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
        var harness = CreateHarness(enableArchDag: true, dispatcher, new FakeWorkspaceGit { HeadSha = "0123456789abcdef", Branch = "main" });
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

        await vm.FlushPendingSavesAsync().WaitAsync(TimeSpan.FromSeconds(30));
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
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromException<WorkspaceSymbolMapPayload?>(new InvalidOperationException("outline pipe broke"));
        using var vm = harness.ViewModel;

        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("outline pipe broke", vm.StatusMessage);
        Assert.False(vm.IsBusy);

        vm.StatusMessage = string.Empty;
        await vm.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("outline pipe broke", vm.StatusMessage);

        vm.StatusMessage = string.Empty;
        await vm.RefreshCommandAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("outline pipe broke", vm.StatusMessage);
        Assert.Equal(3, harness.Peripheral.SymbolMapCalls);
    }

    // The editor connected to another folder and the tab kept showing the previous folder's map until Re-baseline.
    [Fact]
    public async Task OpeningTheTabAfterAWorkspaceSwitch_LoadsTheNewWorkspacesMap()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        using var vm = harness.ViewModel;
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("ws-test", vm.CurrentArchitecture!.WorkspaceKey);

        harness.Bridge.WorkspaceKey = "ws-other";
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("ws-other", vm.CurrentArchitecture!.WorkspaceKey);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task AWorkspaceSwitchWhileTheTabIsLoaded_RefreshesIt_AndTheSameWorkspaceDoesNot()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        using var vm = harness.ViewModel;
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(30));

        harness.Bridge.RaiseWorkspaceChanged(); // the same workspace: nothing to do
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        harness.Bridge.WorkspaceKey = "ws-other";
        harness.Bridge.RaiseWorkspaceChanged();
        await WaitForWorkspaceAsync(vm, "ws-other");
        Assert.Equal("ws-other", vm.CurrentArchitecture?.WorkspaceKey);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task AWorkspaceSwitchDuringTheFirstLoad_LoadsTheNewWorkspaceWhenThatLoadEnds()
    {
        var git = new WonderBuild.Architecture.Tests.TestSupport.FakeWorkspaceGit { HeadSha = "abc123" };
        var headGate = git.BlockHeadLookup();
        var harness = CreateHarness(enableArchDag: true, git: git);
        harness.Peripheral.IsConnected = true;
        harness.Peripheral.SymbolMapSource = _ => Task.FromResult<WorkspaceSymbolMapPayload?>(CreateSampleSymbolMap());
        using var vm = harness.ViewModel;

        // The first load has read ws-test's key and files when it asks for the commit.
        var first = vm.EnsureLoadedAsync();
        await git.HeadLookupEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        harness.Bridge.WorkspaceKey = "ws-other";
        harness.Bridge.RaiseWorkspaceChanged();
        headGate.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(30));

        await WaitForWorkspaceAsync(vm, "ws-other");
        Assert.Equal("ws-other", vm.CurrentArchitecture?.WorkspaceKey);
        Assert.Equal(2, harness.Peripheral.SymbolMapCalls);
    }

    [Fact]
    public async Task ConcurrentEnsureLoaded_FetchesTheSymbolMapOnce_AndRefreshesDuringARunCoalesce()
    {
        var harness = CreateHarness(enableArchDag: true);
        harness.Peripheral.IsConnected = true;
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
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);
        Assert.NotNull(vm.CurrentArchitecture);

        // Once loaded, opening the tab again does not fetch.
        await vm.EnsureLoadedAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1, harness.Peripheral.SymbolMapCalls);

        // Three refresh requests while one runs: the running one plus a single coalesced follow-up.
        var r1 = vm.RefreshAsync();
        var r2 = vm.RefreshAsync();
        var r3 = vm.RefreshAsync();
        secondFetch.SetResult(CreateSampleSymbolMap());
        await Task.WhenAll(r1, r2, r3).WaitAsync(TimeSpan.FromSeconds(30));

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
        var step = vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:engine"];
        Assert.Equal(ArchNodeStaleness.Edited, step.Staleness);
        Assert.True(step.IsUnsaved);

        vm.ZoomInSubsystem(coreId);
        var card = Assert.Single(vm.ArchitectureGraph!.Vertices.OfType<ArchStepVertex>());
        Assert.Equal("● Unsaved", card.StalenessBadgeText);
        Assert.Equal("● Unsaved", card.StatusBadgeText);
        Assert.Equal(ArchStatusBadgeKind.Unsaved, card.StatusBadgeKind);
    }

    [Fact]
    public async Task A_file_reverted_in_the_editor_loses_its_Unsaved_badge_without_a_refresh()
    {
        var (repo, coreId) = await SeedRepoWithEngineStepAsync();
        var actions = new StubWorkspaceActions { Connected = true, DirtyFiles = new[] { "C:\\FakeRepo\\src\\Core\\Engine.cs" } };
        var harness = CreateHarness(enableArchDag: true, repo: repo, workspaceActions: actions);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
        Assert.True(vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:engine"].IsUnsaved);

        // File: Revert File writes nothing to disk; the editor pushes its unsaved files instead.
        actions.PushDirtyFiles();
        await vm.PendingUnsavedRefresh;

        Assert.Equal(2, actions.ListCalls);
        var step = vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:engine"];
        Assert.False(step.IsUnsaved);
        Assert.Equal(ArchNodeStaleness.Clean, step.Staleness);

        // The same set again (another file's edit settled): nothing to evaluate.
        actions.PushDirtyFiles();
        await vm.PendingUnsavedRefresh;
        Assert.Equal(2, actions.ListCalls);

        // A file becomes unsaved again: the badge comes back.
        actions.PushDirtyFiles("C:\\FakeRepo\\src\\Core\\Engine.cs");
        await vm.PendingUnsavedRefresh;
        Assert.True(vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:engine"].IsUnsaved);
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
            Assert.Equal(ArchNodeStaleness.Clean, vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:engine"].Staleness);
        }

        // The call fails: treated as no unsaved files, no failure shown.
        var failing = new StubWorkspaceActions { Connected = true, Throw = true };
        using (var vm = CreateHarness(enableArchDag: true, repo: repo, workspaceActions: failing).ViewModel)
        {
            await vm.RefreshWithSymbolMapAsync(CreateSampleSymbolMap());
            Assert.Equal(1, failing.ListCalls);
            var step = vm.LastReport.SubsystemResults[coreId].StepResults["step:sub:src/core:engine"];
            Assert.Equal(ArchNodeStaleness.Clean, step.Staleness);
            Assert.False(step.IsUnsaved);
            Assert.DoesNotContain("failed", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }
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
    public async Task A_hidden_groups_portal_on_the_project_map_carries_its_edges_and_Add_to_Scope_pins_the_member()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        vm.AutoGroup();
        vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core").TogglePinScopeCommand!.Execute(null);
        vm.SetFilterScope();

        // Web→A and Admin→B reach Core from the UI group, Db→B from the infra group: one portal per hidden group.
        var graph = vm.ArchitectureGraph!;
        var core = Assert.Single(graph.Vertices.OfType<ArchGroupVertex>());
        var portals = graph.Vertices.OfType<ArchPortalVertex>().ToList();
        Assert.Equal(2, portals.Count);
        Assert.All(portals, p => Assert.Single(graph.Edges, e => e.Source == p && e.Target == core));
        Assert.DoesNotContain(vm.LinearSpecItems, i => i.NodeId is "grp:ui" or "grp:infra"); // hidden groups have no spec item

        // The portal is still the member's: its node id, and Add to Scope pins that member.
        var ui = portals.Single(p => p.TargetSubsystemId.StartsWith("sub:src/acme.ui.", StringComparison.Ordinal));
        string member = ui.TargetSubsystemId;
        Assert.Equal($"portal:{member}", ui.NodeId);
        ui.AddToScopeCommand!.Execute(null);
        Assert.Contains(member, vm.CurrentArchitecture!.SelectedNodeIds!);
        Assert.Equal(2, vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Count());
    }

    [Fact]
    public async Task Add_to_Scope_on_a_hidden_groups_portal_pins_every_member_the_portal_stands_for()
    {
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(CreateGroupedSymbolMap());
        vm.AutoGroup();
        vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:core").TogglePinScopeCommand!.Execute(null);
        vm.SetFilterScope();

        // Web→A and Admin→B: the UI group is reached through two members, folded into one portal.
        var ui = vm.ArchitectureGraph!.Vertices.OfType<ArchPortalVertex>()
            .Single(p => p.TargetSubsystemId.StartsWith("sub:src/acme.ui.", StringComparison.Ordinal));
        string IdOf(string title) => vm.CurrentArchitecture!.Subsystems.Single(s => s.Title == title).Id;
        string web = IdOf("Acme.Ui.Web"), admin = IdOf("Acme.Ui.Admin"), mobile = IdOf("Acme.Ui.Mobile");
        // The portal keeps the first member's node id.
        Assert.Equal($"portal:{ui.TargetSubsystemId}", ui.NodeId);

        ui.AddToScopeCommand!.Execute(null);

        var pins = vm.CurrentArchitecture!.SelectedNodeIds!;
        Assert.Contains(web, pins, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(admin, pins, StringComparer.OrdinalIgnoreCase);
        // Mobile reaches no shown card: the portal does not stand for it.
        Assert.DoesNotContain(mobile, pins, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_hidden_group_reached_both_ways_is_one_portal_with_every_edge()
    {
        static FileSymbolOutline Type(string path, string name, string method) =>
            new(path, new[] { new OutlineSymbol(name, "class", 1, 20, new[] { new OutlineSymbol(method, "method", 3, 9) }) });

        // The grouped map, plus Core.C → Ui.Mobile: UI uses Core (Web→A, Admin→B) and Core uses UI (C→Mobile).
        var map = CreateGroupedSymbolMap();
        map = map with
        {
            Outlines = map.Outlines.Select(f => f.FilePath == "src/Acme.Core.C/Rules.cs" ? Type(f.FilePath, "Rules", "Check(Screen screen)") : f).ToList()
        };
        var harness = CreateHarness(enableArchDag: true);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);
        vm.AutoGroup();
        vm.ArchitectureGraph!.Vertices.OfType<ArchGroupVertex>().Single(g => g.NodeId == "grp:ui").TogglePinScopeCommand!.Execute(null);
        vm.SetFilterScope();

        var graph = vm.ArchitectureGraph!;
        var ui = Assert.Single(graph.Vertices.OfType<ArchGroupVertex>());
        var portal = Assert.Single(graph.Vertices.OfType<ArchPortalVertex>(), p => p.TargetSubsystemId.StartsWith("sub:src/acme.core.", StringComparison.Ordinal));
        // Both directions reach the one portal, so they are drawn as one two-way link (ArchTwoWayLinks).
        var link = Assert.Single(graph.Edges.OfType<StagingEdge>(), e => (e.Source == ui && e.Target == portal) || (e.Source == portal && e.Target == ui));
        Assert.True(link.IsTwoWay);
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
}
