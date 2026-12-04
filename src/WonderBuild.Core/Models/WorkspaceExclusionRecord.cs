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
    public DateTime UpdatedAtUtc { get; init; } = DateTime.UtcNow;
}
