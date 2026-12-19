using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// Configurable <see cref="IEditorPeripheral"/> for tests. Every call has a safe default; set a handler to
/// change one, and use the Raise* methods to send host events.
/// </summary>
internal sealed class FakeEditorPeripheral : IEditorPeripheral
{
    public bool IsConnected { get; set; } = true;

    public event Action<string, bool>? ConnectionStatusChanged;
    public event Action<string, int>? ActiveFileChanged;
    public event Action<MutationStatusEventPayload>? MutationStatusChanged;
    public event Action<MutationDisarmedEventPayload>? MutationDisarmed;
    public event Action? FocusRequested;
    public event Action? CloseRequested;

    public Func<CancellationToken, Task<ActiveFileData?>>? GetActiveEditorContextHandler { get; set; }
    public Func<CancellationToken, Task<WorkspaceInfoPayload?>>? GetWorkspaceInfoHandler { get; set; }
    public Func<IEnumerable<string>, CancellationToken, Task<IReadOnlyList<(string FilePath, string Content)>>>? ReadFilesBatchHandler { get; set; }
    public Func<int, CancellationToken, Task<WorkspaceSymbolMapPayload?>>? GetWorkspaceSymbolMapHandler { get; set; }
    public Func<CancellationToken, Task<IReadOnlyList<WorkspaceKnowledgeFile>>>? GetWorkspaceKnowledgeHandler { get; set; }
    public Func<ReferenceExcerptsRequest, CancellationToken, Task<ReferenceExcerptsPayload>>? GetReferenceExcerptsHandler { get; set; }
    public Func<LocateMutationPayload, CancellationToken, Task<bool>>? LocateMutationHandler { get; set; }
    public Func<LocateMutationPayload, CancellationToken, Task<ApplyMutationResultPayload>>? ApplyMutationHandler { get; set; }
    public Func<DisarmMutationPayload, CancellationToken, Task<bool>>? DisarmMutationHandler { get; set; }
    public Func<string, string, string?, bool, string?, CancellationToken, Task<bool>>? NavigateAndSelectHandler { get; set; }
    public Func<string, CancellationToken, Task<bool>>? ReplaceSelectionHandler { get; set; }
    public Func<IpcHealthSnapshot>? HealthSnapshotHandler { get; set; }

    /// <summary>Workspace answer when no handler is set. Set to null to model an IDE that does not answer.</summary>
    public WorkspaceInfoPayload? WorkspaceInfo { get; set; } = WorkspaceInfoPayload.Empty;

    public void RaiseConnectionStatusChanged(string status, bool connected) => ConnectionStatusChanged?.Invoke(status, connected);
    public void RaiseActiveFileChanged(string path, int version) => ActiveFileChanged?.Invoke(path, version);
    public void RaiseMutationStatusChanged(MutationStatusEventPayload payload) => MutationStatusChanged?.Invoke(payload);
    public void RaiseMutationDisarmed(MutationDisarmedEventPayload payload) => MutationDisarmed?.Invoke(payload);
    public void RaiseFocusRequested() => FocusRequested?.Invoke();
    public void RaiseCloseRequested() => CloseRequested?.Invoke();

    /// <summary>The answers sent to the editor's close requests (window/closeAnswer), in order.</summary>
    public List<bool> CloseAnswers { get; } = new();

    public Task AnswerCloseAsync(bool closing, CancellationToken ct = default)
    {
        CloseAnswers.Add(closing);
        return Task.CompletedTask;
    }

    public Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default)
        => GetActiveEditorContextHandler?.Invoke(ct) ?? Task.FromResult<ActiveFileData?>(null);

    public Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default)
        => GetWorkspaceInfoHandler?.Invoke(ct) ?? Task.FromResult(WorkspaceInfo);

    public Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default)
        => ReadFilesBatchHandler?.Invoke(filePaths, ct)
           ?? Task.FromResult<IReadOnlyList<(string FilePath, string Content)>>(Array.Empty<(string, string)>());

    public Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, int? maxListedFilesPerFolder = null, CancellationToken ct = default)
    {
        LastScopePatterns = scopePatterns;
        LastMaxListedFilesPerFolder = maxListedFilesPerFolder;
        return GetWorkspaceSymbolMapHandler?.Invoke(maxFiles, ct) ?? Task.FromResult<WorkspaceSymbolMapPayload?>(null);
    }

    /// <summary>The scope patterns of the last symbol-map request.</summary>
    public IReadOnlyList<string>? LastScopePatterns { get; private set; }

    /// <summary>The fold limit of the last symbol-map request (null: the editor's default).</summary>
    public int? LastMaxListedFilesPerFolder { get; private set; }

    public Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default)
        => GetWorkspaceKnowledgeHandler?.Invoke(ct)
           ?? Task.FromResult<IReadOnlyList<WorkspaceKnowledgeFile>>(Array.Empty<WorkspaceKnowledgeFile>());

    public Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default)
        => GetReferenceExcerptsHandler?.Invoke(request, ct)
           ?? Task.FromResult(new ReferenceExcerptsPayload(Array.Empty<ReferenceExcerpt>(), Array.Empty<string>()));

    public Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default)
        => LocateMutationHandler?.Invoke(payload, ct) ?? Task.FromResult(true);

    public Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default)
        => ApplyMutationHandler?.Invoke(payload, ct) ?? Task.FromResult(new ApplyMutationResultPayload(true));

    public Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default)
        => DisarmMutationHandler?.Invoke(payload, ct) ?? Task.FromResult(true);

    public Task<bool> NavigateAndSelectAsync(
        string filePath,
        string searchAnchor,
        string? targetSymbol = null,
        bool isFullSymbol = false,
        string? action = "ReplaceBlock",
        CancellationToken ct = default)
        => NavigateAndSelectHandler?.Invoke(filePath, searchAnchor, targetSymbol, isFullSymbol, action, ct)
           ?? Task.FromResult(true);

    public Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default)
        => ReplaceSelectionHandler?.Invoke(text, ct) ?? Task.FromResult(true);

    public IpcHealthSnapshot GetHealthSnapshot()
        => HealthSnapshotHandler?.Invoke() ?? new IpcHealthSnapshot(IsConnected, "FakePipe", 0, 0, 0, 0, 0, DateTime.UtcNow);
}
