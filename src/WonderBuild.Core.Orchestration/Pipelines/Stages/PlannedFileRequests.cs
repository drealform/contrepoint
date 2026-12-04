using System;
using System.Collections.Generic;
using System.IO;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>
/// Files the code generator asks for that this run itself brings into being: a file a change creates, or a file named
/// after a type a change provides. They are not in the workspace yet and the generator already has their plan, so they
/// are neither loaded nor a reason to stop the run.
/// </summary>
internal static class PlannedFileRequests
{
    /// <summary>A change of <paramref name="targets"/> creates the file at <paramref name="request"/>.</summary>
    public static bool IsCreatedBy(string request, IReadOnlyList<TargetChangeItem> targets)
    {
        string req = Normalize(request);
        if (req.Length == 0) return false;

        foreach (var target in targets)
        {
            if (target.Action != MutationAction.CreateFile) continue;
            string path = Normalize(target.FilePath);
            if (path.Length == 0) continue;
            if (string.Equals(req, path, StringComparison.OrdinalIgnoreCase)
                || req.EndsWith("/" + path, StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/" + req, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The file name of <paramref name="request"/> (without extension) is the last part of a name a change of
    /// <paramref name="targets"/> provides, e.g. "FilterRejectionReason.cs" for "App.FilterRejectionReason", and
    /// "order_total.py" for "billing::OrderTotal" (any language's separators and file naming style).
    /// </summary>
    public static bool IsDeclaredBy(string request, IReadOnlyList<TargetChangeItem> targets)
    {
        string name = Comparable(Path.GetFileNameWithoutExtension(Normalize(request)));
        if (name.Length == 0) return false;

        foreach (var target in targets)
        {
            if (target.Provides == null) continue;
            foreach (string provided in target.Provides)
            {
                if (string.IsNullOrWhiteSpace(provided)) continue;
                int separator = provided.LastIndexOfAny(NameSeparators);
                string last = Comparable(separator < 0 ? provided : provided[(separator + 1)..]);
                if (string.Equals(name, last, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    // Qualified names use '.', '::' or a path; snake_case and kebab-case file names drop the word breaks.
    private static readonly char[] NameSeparators = { '.', ':', '/', '\\' };

    private static string Comparable(string name) => name.Trim().Replace("_", string.Empty).Replace("-", string.Empty);

    private static string Normalize(string? path)
    {
        string p = (path ?? string.Empty).Replace('\\', '/').Trim();
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimStart('/');
    }
}
