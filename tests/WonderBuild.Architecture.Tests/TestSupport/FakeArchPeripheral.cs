using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests.TestSupport;

/// <summary>
/// Configurable in-memory <see cref="IEditorPeripheral"/> fake for architecture staleness, call-edge budget,
/// and ViewModel tests.
/// </summary>
public sealed class FakeArchPeripheral : IEditorPeripheral
{
    private int _symbolMapCalls;
    private int _callEdgeRequests;

    public FakeArchPeripheral(bool isConnected = false)
    {
        IsConnected = isConnected;
    }

    public bool IsConnected { get; set; }
    public int SymbolMapCalls => Volatile.Read(ref _symbolMapCalls);
    public int CallEdgeRequests => Volatile.Read(ref _callEdgeRequests);
    public ArchCallEdgesRequest? LastCallEdgesRequest { get; private set; }
    public List<string> NavigatedPaths { get; } = new();

    /// <summary>Answers the n-th (1-based) symbol-map request; unset answers with no map.</summary>
    public Func<int, Task<WorkspaceSymbolMapPayload?>>? SymbolMapSource { get; set; }

    /// <summary>Synchronous handler for <see cref="GetSymbolCallEdgesAsync"/>.</summary>
    public Func<ArchCallEdgesRequest, ArchCallEdgesPayload>? CallEdgesHandler { get; set; }

    /// <summary>Async handler for <see cref="GetSymbolCallEdgesAsync"/> (takes precedence over <see cref="CallEdgesHandler"/>).</summary>
    public Func<ArchCallEdgesRequest, CancellationToken, Task<ArchCallEdgesPayload>>? CallEdgesAsyncHandler { get; set; }

#pragma warning disable CS0067
    public event Action<string, bool>? ConnectionStatusChanged;
    public event Action<string, int>? ActiveFileChanged;
    public event Action<MutationStatusEventPayload>? MutationStatusChanged;
    public event Action<MutationDisarmedEventPayload>? MutationDisarmed;
    public event Action? FocusRequested;
    public event Action? CloseRequested;
#pragma warning restore CS0067

    public Task<ArchCallEdgesPayload> GetSymbolCallEdgesAsync(ArchCallEdgesRequest request, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _callEdgeRequests);
        LastCallEdgesRequest = request;
        if (CallEdgesAsyncHandler != null)
        {
            return CallEdgesAsyncHandler(request, ct);
        }
        if (CallEdgesHandler != null)
        {
            return Task.FromResult(CallEdgesHandler(request));
        }
        return Task.FromResult(new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>()));
    }

    public Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(
        int maxFiles = WorkspaceOutlineLimits.MaxFiles,
        IReadOnlyList<string>? customExcludes = null,
        IReadOnlyList<string>? activeReferenceRuleIds = null,
        IReadOnlyList<string>? scopePatterns = null,
        int? maxListedFilesPerFolder = null,
        CancellationToken ct = default)
    {
        int call = Interlocked.Increment(ref _symbolMapCalls);
        return SymbolMapSource?.Invoke(call) ?? Task.FromResult<WorkspaceSymbolMapPayload?>(null);
    }

    public Task<bool> NavigateAndSelectAsync(
        string filePath,
        string searchAnchor,
        string? targetSymbol = null,
        bool isFullSymbol = false,
        string? action = "ReplaceBlock",
        CancellationToken ct = default)
    {
        NavigatedPaths.Add(filePath);
        return Task.FromResult(false);
    }

    public Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default) => Task.FromResult<ActiveFileData?>(null);
    public Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default) => Task.FromResult<WorkspaceInfoPayload?>(null);
    public Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<(string, string)>>(Array.Empty<(string, string)>());
    public Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>());
    public Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), Array.Empty<string>()));
    public Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
    public Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) =>
        Task.FromResult(new ApplyMutationResultPayload(false, false, "stub"));
    public Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default) => Task.FromResult(false);
    public Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default) => Task.FromResult(false);
    public IpcHealthSnapshot GetHealthSnapshot() => new(false, "stub", 0, 0, 0, 0, 0, null);
}
