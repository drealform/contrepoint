using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Context;

namespace WonderBuild.Core.Ipc;

public interface IEditorPeripheral
{
    bool IsConnected { get; }

    /// <summary>The connected editor and its features (host/getInfo); the legacy VS Code assumption when unknown.</summary>
    HostInfoPayload HostInfo => HandsProtocol.LegacyVsCodeHost;

    // Inbound host event delegates
    event Action<string, bool>? ConnectionStatusChanged;
    event Action<string, int>? ActiveFileChanged;
    event Action<MutationStatusEventPayload>? MutationStatusChanged;
    event Action<MutationDisarmedEventPayload>? MutationDisarmed;
    event Action? FocusRequested;
    event Action? CloseRequested;

    Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default);
    Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default);
    Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default);
    /// <param name="scopePatterns">
    /// The selected scopes' folder patterns: the editor outlines those files first, so a cut at
    /// <paramref name="maxFiles"/> drops files outside them. Null or empty keeps plain path order.
    /// </param>
    Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default);
    Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default);
    /// <summary>
    /// Batched LSP/Roslyn call edges for Architecture DAG L1-Exact Reflexion Divergence, bounded by the request's
    /// <see cref="ArchCallEdgesRequest.BudgetMs"/>; a <see cref="ArchCallEdgesPayload.Truncated"/> answer is partial.
    /// Cancelling <paramref name="ct"/> stops the wait at once.
    /// </summary>
    Task<ArchCallEdgesPayload> GetSymbolCallEdgesAsync(ArchCallEdgesRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>()));
    /// <exception cref="MutationConflictException">The editor refused: the code the change replaces was edited since.</exception>
    Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default);
    Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default);
    Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default);
    Task<bool> NavigateAndSelectAsync(
        string filePath,
        string searchAnchor,
        string? targetSymbol = null,
        bool isFullSymbol = false,
        string? action = "ReplaceBlock",
        CancellationToken ct = default);
    Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default);
    Task<bool> ActivateWindowAsync(string activationToken, CancellationToken ct = default) => Task.FromResult(false);
    Task<bool> SupportsWindowActivationAsync(CancellationToken ct = default) => Task.FromResult(false);
    IpcHealthSnapshot GetHealthSnapshot();
}
