using WonderBuild.Contracts.Workspace;

namespace WonderBuild.Core.Ipc;

/// <summary>
/// How many source files the workspace outline (the symbol map) holds, and the notice when the editor found more.
/// The editor looks at every source file and outlines the files under the selected scopes first, so a cut drops files
/// outside them unless the scopes alone hold more than the limit.
/// </summary>
public static class WorkspaceOutlineLimits
{
    /// <summary>
    /// The most files a symbol-map request asks the editor for. Warm requests cost little more for a larger cap (the
    /// editor caches each file's outline and warms them when it starts); a cold one grows with the file count.
    /// </summary>
    public const int MaxFiles = 3000;

    /// <summary>
    /// The notice for a map the editor cut at <paramref name="maxFiles"/> in a way that hides files the task may need;
    /// null when it holds every file it found, when the editor does not report how many it found, or when the selected
    /// <paramref name="scopePatterns"/> all fit (only files outside them were left out, and those the model is not
    /// offered anyway). Files left out cannot be seen or requested by the model.
    /// </summary>
    public static string? CutNotice(WorkspaceSymbolMapPayload? map, int maxFiles = MaxFiles, IReadOnlyList<string>? scopePatterns = null)
    {
        if (map?.MatchedFileCount is not int found || found <= maxFiles) return null;

        if (scopePatterns is { Count: > 0 })
        {
            // In-scope files are outlined first, so one outlined file outside the scopes means all of theirs fit.
            var inScope = ScopePatterns.MatchAny(scopePatterns);
            var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
            if (map.Outlines.Any(o => !inScope(WorkspaceSymbolFormatter.ToDisplayPath(o.FilePath, roots)))) return null;

            return $"The selected scopes hold more than the {maxFiles:N0} source files one outline covers (the workspace has {found:N0}); " +
                   "the rest cannot be seen or requested by the model. Choose narrower scopes, or add exclusions.";
        }

        return $"The workspace outline holds {maxFiles:N0} of {found:N0} source files; {found - maxFiles:N0} are left out, so the model cannot see or request them. " +
               "Choose scopes for the task (their files are outlined first), or add exclusions for folders the tasks never need.";
    }
}
