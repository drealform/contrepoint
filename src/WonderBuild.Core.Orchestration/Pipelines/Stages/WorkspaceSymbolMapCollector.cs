using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.PromptCache.Sources;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Collects the workspace symbol map from the editor within the workspace's outline scope. Used by Phase 0
/// (<see cref="DiscoveryStage"/>, <see cref="QuestionContextDiscovery"/>) and by an Ask on the selected task's context.
/// </summary>
internal static class WorkspaceSymbolMapCollector
{
    public const int MaxOutlineFiles = WorkspaceOutlineLimits.MaxFiles;
    public const string EmptyWorkspaceLog = "[PHASE 0] The workspace has no source files to outline; file discovery is skipped and the run starts with no workspace files.";

    /// <summary>A map from a workspace with no source files in the outline scope (see <see cref="CollectAsync"/>).</summary>
    public static bool IsEmptyWorkspace(WorkspaceSymbolMapPayload symbolMap) =>
        symbolMap.Outlines.Count == 0 && symbolMap.MatchedFileCount == 0;

    /// <summary>
    /// The symbol map; throws when the editor cannot provide one, so no run goes on with incomplete context.
    /// INVARIANT: no outlines is accepted only when the editor reports it found no source files (an empty workspace);
    /// files found but not outlined, or an editor that does not report the count, still throws.
    /// A usable <paramref name="precomputed"/> map (the run's large-outline check fetched it) is returned without a
    /// second request; an unusable one is requested again. <paramref name="scopePatterns"/> are outlined first.
    /// </summary>
    public static async Task<WorkspaceSymbolMapPayload> CollectAsync(
        IEditorPeripheral peripheral,
        WorkspaceSymbolContextSource astSource,
        CancellationToken ct,
        WorkspaceSymbolMapPayload? precomputed = null,
        IReadOnlyList<string>? scopePatterns = null)
    {
        ArgumentNullException.ThrowIfNull(peripheral);
        ArgumentNullException.ThrowIfNull(astSource);

        if (precomputed?.Outlines is { Count: > 0 }) return precomputed;
        if (precomputed is { Outlines: not null } && IsEmptyWorkspace(precomputed))
        {
            Serilog.Log.Information(EmptyWorkspaceLog);
            return precomputed;
        }

        WorkspaceSymbolMapPayload? symbolMap;
        try
        {
            // INVARIANT: no cap of its own. The editor request's timeout (HandsBridgeClient, 120 s) is sized for a cold
            // window: Hands waits up to 60 s for its language servers, then outlines. A shorter cap here gave up first.
            var (excludes, referenceRuleIds) = await astSource.ResolveSymbolMapScopeAsync(ct);
            symbolMap = await peripheral.GetWorkspaceSymbolMapAsync(MaxOutlineFiles, excludes, referenceRuleIds, scopePatterns, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Error(ex, "[PHASE 0 ERROR] LSP symbol collection failed.");
            throw new InvalidOperationException($"LSP workspace symbol collection failed: {ex.Message}. Prompt execution stopped to prevent incomplete context.", ex);
        }

        if (symbolMap?.Outlines is null)
        {
            throw new InvalidOperationException("Workspace symbol outline could not be retrieved from the editor peripheral. Prompt execution stopped to prevent incomplete context.");
        }

        if (symbolMap.Outlines.Count > 0) return symbolMap;

        if (IsEmptyWorkspace(symbolMap))
        {
            Serilog.Log.Information(EmptyWorkspaceLog);
            return symbolMap;
        }

        throw new InvalidOperationException(symbolMap.MatchedFileCount is > 0
            ? $"The editor found {symbolMap.MatchedFileCount} source file(s) but outlined none; the language server may not be ready. Prompt execution stopped to prevent incomplete context."
            : "Workspace symbol outline could not be retrieved from the editor peripheral. Prompt execution stopped to prevent incomplete context.");
    }
}
