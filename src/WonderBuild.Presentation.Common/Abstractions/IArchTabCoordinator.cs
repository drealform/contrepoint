using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Architecture;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Abstractions;

/// <summary>
/// Boundary bridging <c>WonderBuild.Presentation.Staging</c>'s Architecture tab ViewModel to host-owned
/// agent configuration, model profile selection, active plan, and Plan-mode prompt handoff.
/// </summary>
public interface IArchHostBridge : IDisposable
{
    /// <summary>Raised when folder scopes, pinned nodes, or the pinned scope mode change on the host side.</summary>
    event Action? ScopeSelectionChanged;

    /// <summary>Raised when the editor links another workspace (<see cref="WorkspaceKey"/> changed).</summary>
    event Action? WorkspaceChanged;

    IModelChoice ExtractionModelChoice { get; }
    string? WorkspaceKey { get; }
    string? WorkspaceRootPath { get; }
    string ActiveFilePath { get; }
    ModelProviderConfig? ResolveProfile(string? profileName);
    IReadOnlyList<WorkspaceScopeDefinition> GetSelectedFolderScopes();
    IReadOnlyList<string> PinnedArchNodeIds { get; }
    /// <summary>The scope mode the prompt bar applies to the pinned nodes (the chip's Seeded/Strict toggle).</summary>
    ArchNodeScopeMode PinnedArchScopeMode { get; }
    void SetPinnedArchNodes(WorkspaceArchitectureRecord architecture, IEnumerable<string> nodeIds, ArchNodeScopeMode? mode = null);
    void SetActiveArchitecture(WorkspaceArchitectureRecord? architecture);
    /// <summary>The symbol map the map tab built from (null: forgotten), so the prompt bar checks Only these against it.</summary>
    void SetArchSymbolMap(WonderBuild.Core.Ipc.WorkspaceSymbolMapPayload? symbolMap);
    PlanRecord? GetActivePlanRecord();
    /// <summary>
    /// Plan here / Task here: switches the prompt bar to <paramref name="runType"/> (Plan or Task) first, then focuses the
    /// next run of that mode on <paramref name="nodeIds"/> (one-shot, like a pin for that run; never stored), replacing
    /// any earlier focus. An empty prompt is pre-filled with <paramref name="suggestedPrompt"/>, or "In &lt;node&gt;: "
    /// when null; a prompt with text is left as it is. The prompt box then gets keyboard focus. Pins and the scope mode
    /// are not touched.
    /// </summary>
    void FocusNextRun(PromptType runType, IReadOnlyList<string> nodeIds, string? suggestedPrompt = null);
}

/// <summary>
/// Context payload for <c>QuickAskSource.ArchNode</c> (shared across WPF and Godot): the node's text, the files sent
/// in full, and the scope patterns (exact files or folders) whose symbol outline is sent under
/// <paramref name="OutlineHeading"/>, so the question sees the node's own code structure, not the whole scope's.
/// <paramref name="MapText"/> is the node's map data (its project flow, flow in and out, call evidence, Level 0 links);
/// Quick Ask sends it inside the node's block when small, else as a "Flow map" source of its own.
/// </summary>
public sealed record ArchQuickAskContext(
    string NodeId,
    string Title,
    string? Detail,
    string SummaryText,
    IReadOnlyList<string> AnchoredFiles,
    IReadOnlyList<string>? OutlinePatterns = null,
    string? OutlineHeading = null,
    string? MapText = null);

/// <summary>
/// Lazy-loaded Architecture DAG workspace tab coordinator exposed on <c>MainWindowViewModel</c>
/// (shared across WPF and Godot shells).
/// </summary>
public interface IArchTabCoordinator : INotifyPropertyChanged, IDisposable
{
    event Action? ActivationRequested;
    event Action? JumpToStagingRequested;
    event Action<string>? QuickAskNodeRequested;

    /// <summary>
    /// Set by the shell while the Architecture tab is shown; while false, canvas redraws are deferred to the next
    /// activation. Set it on the UI thread.
    /// </summary>
    bool IsTabActive { get; set; }

    /// <summary>
    /// Loads the map on first open (concurrent callers share one load). <c>MainWindowViewModel</c> is its one caller
    /// for both shells. Never faults: failures are shown in the tab's status and logged.
    /// </summary>
    Task EnsureLoadedAsync(CancellationToken ct = default);

    /// <summary>
    /// Applies what is pinned on the workspace's stored map, now and after each switch of the workspace, without building
    /// the map, until the tab loads it (the terminal has no tab). Never faults.
    /// </summary>
    Task FollowStoredMapAsync();

    /// <summary>Single-flight refresh: requests made while one runs coalesce into one follow-up. Never faults.</summary>
    Task RefreshAsync(CancellationToken ct = default);
    void RefreshOverlaysAndStagingChips();
    ArchQuickAskContext? GetQuickAskContext(string nodeId);
}
