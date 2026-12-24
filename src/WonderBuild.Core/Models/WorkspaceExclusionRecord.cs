using System;
using System.Collections.Generic;

namespace WonderBuild.Core.Models;

public sealed record WorkspaceScopeDefinition
{
    public string Name { get; init; } = string.Empty;
    public List<string> FolderPatterns { get; init; } = new();
}

public sealed record WorkspaceExclusionRecord
{
    /// <summary>Workspace AST size (tokens) above which a prompt asks before it runs.</summary>
    public const int DefaultLargeAstTokenThreshold = 25_000;

    /// <summary>The default until 2026-11; stored records still holding it are moved to the current default once.</summary>
    public const int PreviousDefaultLargeAstTokenThreshold = 10_000;

    public string Id { get; init; } = string.Empty;
    public string? WorkspaceRoot { get; init; }
    public List<string> Exclusions { get; init; } = new();
    public List<WorkspaceScopeDefinition> Scopes { get; init; } = new();
    public List<string> SelectedScopeNames { get; init; } = new();
    public List<string> ActiveReferenceRuleIds { get; init; } = new() { "xaml-bindings", "xaml-types", "xaml-resources", "tscn-scripts", "tscn-node-paths" };
    public int LargeAstTokenThreshold { get; init; } = DefaultLargeAstTokenThreshold;
    public int LargeAstTokenLimit { get; init; } = 20_000;

    /// <summary>The outline's fold limit by default: maxListedFilesPerFolder in the file-kind table (fileKinds.json).</summary>
    public const int DefaultMaxListedFilesPerFolder = 500;

    /// <summary>The fewest path-only files a folder may be folded over: below it, ordinary folders would fold.</summary>
    public const int MinMaxListedFilesPerFolder = 50;

    /// <summary>The most: above it the editor's 100,000-file safety cap per kind is reached first.</summary>
    public const int MaxMaxListedFilesPerFolder = 100_000;

    /// <summary>
    /// "Fold folders over N path-only files": a folder holding more listed files (neither code nor markup, subfolders
    /// included) is shown as one line in the outline. Sent with every symbol-map request; an older editor folds at 500.
    /// </summary>
    public int MaxListedFilesPerFolder { get; init; } = DefaultMaxListedFilesPerFolder;

    /// <summary><paramref name="value"/> within the allowed range; the default when it is not positive (an older record).</summary>
    public static int ClampMaxListedFilesPerFolder(int value) =>
        value <= 0 ? DefaultMaxListedFilesPerFolder : Math.Clamp(value, MinMaxListedFilesPerFolder, MaxMaxListedFilesPerFolder);

    /// <summary>
    /// The core knowledge files the user listed (Settings, Workspace), relative to the workspace: sent in full with every
    /// prompt, next to CONTREPOINT.md, AGENTS.md and PROJECT.md, which are found by themselves.
    /// </summary>
    public List<string> CoreKnowledgeFiles { get; init; } = new();

    /// <summary>
    /// The workspace folder is part of a larger git repository and the user chose, in an editor whose Hands runs in the
    /// app, to send the knowledge files at the repository root too (VS Code keeps this in its own workspace state).
    /// </summary>
    public bool UseRepositoryKnowledge { get; init; }

    /// <summary>The user chose not to be told again that the workspace folder is part of a larger repository.</summary>
    public bool RepositoryWarningOff { get; init; }

    /// <summary>The user chose not to be told again that an agent harness file stands in for CONTREPOINT.md.</summary>
    public bool HarnessKnowledgeNoticeDismissed { get; init; }

    /// <summary>
    /// "Don't ask again for this workspace" on Usages Unavailable: the projects (workspace-relative, as the editor
    /// reported them) that were not loaded when the user chose it. A task whose usages are missing only because of these
    /// runs without them unasked; a project that stops loading later is asked about again. Null: always ask.
    /// </summary>
    public List<string>? UsageGapSkippedProjects { get; init; }

    public DateTime UpdatedAtUtc { get; init; } = DateTime.UtcNow;
}
