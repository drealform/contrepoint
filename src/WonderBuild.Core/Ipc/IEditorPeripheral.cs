using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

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

    /// <summary>
    /// Tells the editor what came of its close request (window/closeAnswer): true when the Brain is closing, false when
    /// the user cancelled. Hands waits 10 s for it and otherwise stops listening, leaving the Brain open.
    /// </summary>
    Task AnswerCloseAsync(bool closing, CancellationToken ct = default) => Task.CompletedTask;

    Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default);
    Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default);
    Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(IEnumerable<string> filePaths, CancellationToken ct = default);
    /// <param name="scopePatterns">
    /// The selected scopes' folder patterns: the editor outlines those files first, so a cut at
    /// <paramref name="maxFiles"/> drops files outside them. Null or empty keeps plain path order.
    /// </param>
    /// <param name="maxListedFilesPerFolder">
    /// The workspace's "fold folders over N path-only files" (<see cref="WorkspaceSymbolMapRequest.MaxListedFilesPerFolder"/>);
    /// null leaves the editor's default (500).
    /// </param>
    Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, int? maxListedFilesPerFolder = null, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default);
    /// <summary>The usages of the request's symbols. Throws <see cref="System.NotSupportedException"/> when the editor has no such request.</summary>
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

    /// <summary>
    /// The code the change would replace or delete as the file is now, read without showing, selecting or arming anything
    /// (Inspection Focus's Before/After before the change is armed); null when not found or the editor cannot say.
    /// </summary>
    Task<string?> ReadReplacedTextAsync(LocateMutationPayload payload, CancellationToken ct = default) => Task.FromResult<string?>(null);

    /// <summary>
    /// As <see cref="LocateMutationAsync"/>, with the code the change replaces or deletes as the editor found it
    /// (Inspection Focus's Before/After). An editor or fake that does not send it answers without it.
    /// </summary>
    /// <exception cref="MutationConflictException">The editor refused: the code the change replaces was edited since.</exception>
    async Task<LocateMutationResultPayload> LocateMutationWithTextAsync(LocateMutationPayload payload, CancellationToken ct = default) =>
        new(await LocateMutationAsync(payload, ct).ConfigureAwait(false));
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
    Task<bool> ActivateWindowAsync(string? activationToken, CancellationToken ct = default) => Task.FromResult(false);
    Task<bool> SupportsWindowActivationAsync(CancellationToken ct = default) => Task.FromResult(false);

    /// <summary>
    /// Asks the editor to bring its own tab or pane forward in the window the app just raised (Neovim in a terminal
    /// multiplexer or a terminal tab: <c>editor/reveal</c>). False when it did not, or offers no such thing.
    /// </summary>
    Task<bool> RevealEditorAsync(CancellationToken ct = default) => Task.FromResult(false);
    IpcHealthSnapshot GetHealthSnapshot();
}
