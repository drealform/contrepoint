using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.PromptCache.Sources;
using WonderBuild.Core.Prompts;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Segments;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>
/// Shared base class for <see cref="ArchTabViewModel"/> test classes so independent test classes can run in parallel
/// under xUnit without duplicating harness plumbing or fake implementations.
/// </summary>
public abstract class ArchTabTestBase : IDisposable
{
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), $"WB_ArchTab_{Guid.NewGuid():N}");

    /// <summary>The dialog the next harness's view model asks; null means destructive actions run without asking.</summary>
    protected StubConfirmation? _confirmation;

    protected static readonly ModelProviderConfig TestProfile = new()
    {
        ProfileName = "TestProfile",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key"
    };

    /// <summary>An answer of the fake model that makes the call fail instead.</summary>
    protected const string FailAnswer = "<fail>";

    protected const string RunFlow = "flow:sub:core:run";
    protected const string PlanFlow = "flow:sub:core:plan";

    protected ArchTabTestBase()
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

    protected (ArchTabViewModel ViewModel, StubHostBridge Bridge, SpyArchRepo Repo, FakeArchPeripheral Peripheral) CreateHarness(
        bool enableArchDag,
        IUiDispatcher? dispatcher = null,
        IWorkspaceGit? git = null,
        SpyArchRepo? repo = null,
        bool tabActive = true,
        IEditorWorkspaceActions? workspaceActions = null,
        ArchLevel1ExtractionService? extraction = null,
        ModelProviderConfig? profile = null,
        IHostDockingService? hostDocking = null)
    {
        var settingsMgr = new UserSettingsManager(_settingsDir);
        settingsMgr.Current.EnableArchitectureDag = enableArchDag;
        var bridge = new StubHostBridge { Profile = profile };
        var peripheral = new FakeArchPeripheral();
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
            hostDocking: hostDocking,
            confirmation: _confirmation);
        vm.IsTabActive = tabActive;

        return (vm, bridge, repo, peripheral);
    }

    protected static WorkspaceSymbolMapPayload CreateSampleSymbolMap(string engineMethod = "Run(IDto dto)") =>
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

    protected static WorkspaceSymbolMapPayload CreateGroupedSymbolMap()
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

    /// <summary>Builds the map's record once, edits it (with the Core subsystem's id) and stores it in a fresh repository.</summary>
    protected async Task<(SpyArchRepo Repo, string CoreId)> SeedAsync(
        WorkspaceSymbolMapPayload map,
        Func<WorkspaceArchitectureRecord, string, WorkspaceArchitectureRecord> edit)
    {
        var repo = new SpyArchRepo();
        WorkspaceArchitectureRecord record;
        using (var seed = CreateHarness(enableArchDag: true, repo: repo).ViewModel)
        {
            await seed.RefreshWithSymbolMapAsync(map);
            record = seed.CurrentArchitecture!;
        }

        string coreId = ArchSubsystemMembership.For(record, map).OwnerOf("src/Core/Engine.cs")!;
        await repo.SaveArchitectureAsync(edit(record, coreId));
        return (repo, coreId);
    }

    /// <summary>A repository holding the sample map's record with one Level 1 step anchored on Engine.Run.</summary>
    protected Task<(SpyArchRepo Repo, string CoreId)> SeedRepoWithEngineStepAsync() =>
        SeedAsync(CreateSampleSymbolMap(), (record, coreId) => WithLevel1(record, coreId, new ArchLevel1Graph(
            coreId,
            new[]
            {
                new ArchStepNode("step:sub:src/core:engine", coreId, "Run engine", "Runs", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty, HashVersion: ArchSymbolUtilities.CurrentHashVersion) })
            },
            Array.Empty<ArchStepEdge>())));

    protected static WorkspaceArchitectureRecord WithLevel1(WorkspaceArchitectureRecord record, string subsystemId, ArchLevel1Graph graph) =>
        record with
        {
            Subsystems = record.Subsystems
                .Select(s => string.Equals(s.Id, subsystemId, StringComparison.OrdinalIgnoreCase) ? s with { Level1Graph = graph } : s)
                .ToList()
        };

    protected static ArchLevel1ExtractionService ExtractionReplying(List<string> calls, string reply) =>
        new((profile, _, _, _, _) =>
        {
            lock (calls) calls.Add(profile.ProfileName ?? string.Empty);
            return Task.FromResult<(string, TokenUsageInfo?)>((reply, null));
        }, new FakePromptCatalog());

    protected static string[] Labels(IEnumerable<ArchActionItem> actions) => actions.Select(a => a.Label).ToArray();

    /// <summary>The rows of one group of the inspector's Coverage section (from its heading to the next).</summary>
    protected static IReadOnlyList<ArchInspectorLink> CoverageGroup(ArchInspectorModel inspector, string group)
    {
        var rows = new List<ArchInspectorLink>();
        string? current = null;
        foreach (var link in inspector.Sections.Single(s => s.Title == ArchInspectorBuilder.CoverageSectionTitle).Links)
        {
            current = link.GroupHeading ?? current;
            if (current == group) rows.Add(link);
        }
        return rows;
    }

    /// <summary>The lobby's crumb: the one whose ▾ goes to any room of the project.</summary>
    protected static ArchBreadcrumbItem LobbyCrumb(ArchTabViewModel vm) =>
        vm.Breadcrumb.Single(c => c.MenuButtonToolTip == "Go to any room of this project");

    protected static WorkspaceSymbolMapPayload RoomsMap() => new(new[]
    {
        new FileSymbolOutline("src/Core/Engine.cs", new[]
        {
            new OutlineSymbol("Engine", "class", 1, 12, new[] { new OutlineSymbol("Run(RetryMachine machine)", "method", 3, 10) })
        }),
        new FileSymbolOutline("src/Core/RetryMachine.cs", new[]
        {
            new OutlineSymbol("RetryMachine", "class", 1, 402, new[] { new OutlineSymbol("Retry()", "method", 2, 201), new OutlineSymbol("Backoff()", "method", 202, 401) })
        }),
        new FileSymbolOutline("src/Core/Audio/Player.cs", new[]
        {
            new OutlineSymbol("Player", "class", 1, 82, new[] { new OutlineSymbol("Play(Mixer mixer)", "method", 2, 81) })
        }),
        new FileSymbolOutline("src/Core/Audio/Mixer.cs", new[]
        {
            new OutlineSymbol("Mixer", "class", 1, 62, new[] { new OutlineSymbol("Mix()", "method", 2, 61) })
        }),
        // Plumbing: a record with no behavior.
        new FileSymbolOutline("src/Core/Dto.cs", new[] { new OutlineSymbol("Dto", "record", 1, 4) })
    }, WorkspaceRoot: "C:/FakeRepo");

    protected Task<(ArchTabViewModel Vm, string CoreId, List<string> Prompts)> ExpandHarnessAsync(params string[] answers) =>
        ExpandHarnessAsync(core => (
            new[] { new ArchStepNode("step:sub:src/core:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", "Engine.Run", "method", string.Empty) }, SavedX: 10, SavedY: 20) },
            Array.Empty<ArchStepEdge>()), answers);

    protected async Task<(ArchTabViewModel Vm, string CoreId, List<string> Prompts)> ExpandHarnessAsync(
        Func<string, (ArchStepNode[] Steps, ArchStepEdge[] Edges)> flow, params string[] answers)
    {
        var map = RoomsMap();
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            flow(core).Steps,
            flow(core).Edges,
            MappedFiles: map.Outlines.Select(o => o.FilePath).ToList(),
            LayoutVersion: ArchLevel1Layout.Version)));

        var prompts = new List<string>();
        var extraction = new ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            prompts.Add(string.Join("\n", messages.Select(m => m.Content)));
            string answer = answers[Math.Min(prompts.Count, answers.Length) - 1];
            return answer == FailAnswer
                ? Task.FromException<(string, TokenUsageInfo?)>(new InvalidOperationException("model unavailable"))
                : Task.FromResult<(string, TokenUsageInfo?)>((answer, null));
        }, new FakePromptCatalog());
        var harness = CreateHarness(enableArchDag: true, repo: repo, extraction: extraction, profile: TestProfile);
        await harness.ViewModel.RefreshWithSymbolMapAsync(map);
        return (harness.ViewModel, coreId, prompts);
    }

    /// <summary>Awaits the view model finishing an async workspace switch without polling sleeps.</summary>
    protected static async Task WaitForWorkspaceAsync(ArchTabViewModel vm, string expectedWorkspaceKey, TimeSpan? timeout = null)
    {
        if (vm.CurrentArchitecture?.WorkspaceKey == expectedWorkspaceKey) return;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (vm.CurrentArchitecture?.WorkspaceKey == expectedWorkspaceKey) tcs.TrySetResult();
        }

        vm.PropertyChanged += OnPropertyChanged;
        try
        {
            if (vm.CurrentArchitecture?.WorkspaceKey == expectedWorkspaceKey) return;
            await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
        }
        finally
        {
            vm.PropertyChanged -= OnPropertyChanged;
        }
    }

    protected sealed class StubWorkspaceActions : IEditorWorkspaceActions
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

        public event Action<IReadOnlyList<string>>? DirtyFilesChanged;

        /// <summary>The editor pushes its unsaved files (workspace/dirtyFilesChanged).</summary>
        public void PushDirtyFiles(params string[] files)
        {
            DirtyFiles = files;
            DirtyFilesChanged?.Invoke(files);
        }

        public Task<IReadOnlyList<string>> SaveAllAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task ShowCommitChangesAsync(ShowCommitChangesPayload payload, CancellationToken ct = default) => throw new NotSupportedException();
    }

    protected sealed class ImmediateDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public T Invoke<T>(Func<T> func) => func();
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        public Task InvokeAsync(Func<Task> action) => action();
        public Task<T> InvokeAsync<T>(Func<T> func) => Task.FromResult(func());
    }

    /// <summary>A real single UI thread: work posted from other threads runs there, in order.</summary>
    protected sealed class DedicatedThreadDispatcher : IUiDispatcher, IDisposable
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

    protected sealed class StubModelChoice : ViewModelBase, IModelChoice
    {
        public ObservableCollection<string> AvailableProfiles { get; } = new() { "Default" };
        public ObservableCollection<string> AvailableReasoningLevels { get; } = new() { "None", "Medium" };
        public string? SelectedProfileName { get; set; } = "Default";
        public string SelectedReasoningLevel { get; set; } = "Medium";
        public int ReasoningSliderMaximum => AvailableReasoningLevels.Count - 1;
        public int ReasoningSliderIndex { get; set; } = 1;
        public ICommand CycleReasoningLevelCommand { get; } = new RelayCommand(() => { });
    }

#pragma warning disable CS0067
    protected sealed class StubHostBridge : IArchHostBridge
    {
        private readonly object _gate = new();
        private readonly List<int> _syncThreadIds = new();
        private List<string> _pinned = new();
        private ArchNodeScopeMode _mode = ArchNodeScopeMode.Seeded;

        public event Action? ScopeSelectionChanged;
        public event Action? WorkspaceChanged;
        public void RaiseWorkspaceChanged() => WorkspaceChanged?.Invoke();

        public bool PlanHandoffCalled { get; private set; }
        public bool TaskHandoffCalled { get; private set; }
        public string? LastSuggestedPrompt { get; private set; }
        public IReadOnlyList<string>? LastFocusIds { get; private set; }
        public IModelChoice ExtractionModelChoice { get; } = new StubModelChoice();
        public string? WorkspaceKey { get; set; } = "ws-test";
        public string? WorkspaceRootPath => "C:/FakeRepo";
        public string ActiveFilePath => string.Empty;
        public IReadOnlyList<string> PinnedArchNodeIds => _pinned;
        public ArchNodeScopeMode PinnedArchScopeMode => _mode;
        public WorkspaceArchitectureRecord? LastArchitecture { get; private set; }
        public WorkspaceSymbolMapPayload? LastSymbolMap { get; private set; }
        public ModelProviderConfig? Profile { get; init; }
        public PlanRecord? ActivePlan { get; set; }

        /// <summary>Managed thread id of every architecture push from the tab.</summary>
        public IReadOnlyList<int> SyncThreadIds { get { lock (_gate) return _syncThreadIds.ToList(); } }

        public ModelProviderConfig? ResolveProfile(string? profileName) => Profile;
        public IReadOnlyList<WorkspaceScopeDefinition> GetSelectedFolderScopes() => Array.Empty<WorkspaceScopeDefinition>();
        public PlanRecord? GetActivePlanRecord() => ActivePlan;
        public void SetArchSymbolMap(WorkspaceSymbolMapPayload? symbolMap) => LastSymbolMap = symbolMap;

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

        public void RaiseHostChange(IEnumerable<string> pins, ArchNodeScopeMode mode)
        {
            _pinned = pins.ToList();
            _mode = mode;
            ScopeSelectionChanged?.Invoke();
        }

        public void FocusNextRun(PromptType runType, IReadOnlyList<string> nodeIds, string? suggestedPrompt = null)
        {
            if (runType == PromptType.Task) TaskHandoffCalled = true;
            else PlanHandoffCalled = true;
            LastFocusIds = nodeIds.ToList();
            LastSuggestedPrompt = suggestedPrompt;
        }

        public void Dispose() { }
    }

    protected sealed class SpyArchRepo : IWorkspaceArchitectureRepository
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, WorkspaceArchitectureRecord> _store = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<WorkspaceArchitectureRecord> _savedHistory = new();
        private int _getCalls;
        private int _saveCalls;
        private int _inFlight;
        private int _maxInFlight;

        /// <summary>Optional async hook invoked inside each save before committing to the store (for deterministic concurrency gates).</summary>
        public Func<int, WorkspaceArchitectureRecord, CancellationToken, Task>? OnSaveAsync { get; set; }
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
            int callNumber = Interlocked.Increment(ref _saveCalls);
            int now = Interlocked.Increment(ref _inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
            {
            }

            try
            {
                if (OnSaveAsync != null) await OnSaveAsync(callNumber, record, ct);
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

    protected sealed class StubStagingCoordinator : IStagingAreaCoordinator
    {
        public Task RetryFailedMutationsAsync() => Task.CompletedTask;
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
        public void OfferNext(bool isOffered) { }
        public bool CanFocusFirstMutation() => false;
        public Task<IMutationVertexProjection?> PrepareFirstAvailableMutationAsync(CancellationToken ct = default) => Task.FromResult<IMutationVertexProjection?>(null);
        public Guid? SelectedRunId => null;
        public RunDisplayState SelectedDisplay => new();
        public IStagingRunTarget BeginRun(Guid runId, Guid? planTaskId, bool inOwnSession) => throw new NotImplementedException();
        public IStagingRunTarget? ForRun(Guid runId) => null;
        public bool SelectRun(Guid runId) => false;
        public void RemoveRun(Guid runId) { }
        public void ClearAndReleaseRun() { }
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

    /// <summary>Prompts that are their own ids: enough to build and estimate a request.</summary>
    protected sealed class FakePromptCatalog : IPromptCatalog
    {
        public bool IsLoaded => true;
        public string Get(string id) => id;
        public string Format(string id, params (string Name, string Value)[] values) =>
            id + " " + string.Join(" ", values.Select(v => v.Value));
        public event EventHandler? Reloaded { add { } remove { } }
    }

    /// <summary>Answers each ChooseAsync with the next queued index and records the questions.</summary>
    protected sealed class StubConfirmation : IUserConfirmationService
    {
        public Queue<int> Answers { get; } = new();
        public List<(string Title, string Message, IReadOnlyList<string> Choices)> Asked { get; } = new();

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Asked.Add((title, message, choices));
            return Task.FromResult(Answers.Dequeue());
        }
    }

    protected sealed class PlanStub : IPlanGraphSource
    {
        public Guid? PlanId => null;
        public IReadOnlyList<IPlanTaskNode> TaskNodes => Array.Empty<IPlanTaskNode>();
        public IReadOnlyList<PlanChallenge> RootChallenges => Array.Empty<PlanChallenge>();
        public void OnChallengeChosen(PlanChallenge challenge) { }
        public event Action? StructureChanged { add { } remove { } }
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }

    protected sealed class TaskNodeStub(int number) : IPlanTaskNode
    {
        public Guid Id { get; } = Guid.NewGuid();
        public int Number => number;
        public string Title => $"Task {number}";
        public IReadOnlyList<Guid> NeedIds => Array.Empty<Guid>();
        public Guid? TaskRecordId => null;
        public bool IsActive => false;
        public bool HasSettledRun => false;
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }
}
