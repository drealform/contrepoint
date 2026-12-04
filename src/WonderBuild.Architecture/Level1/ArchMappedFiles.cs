using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level1;

/// <summary>
/// "Not part of the flow" (0 tok): new files of a project that the user says its flow does not need. They are added to
/// the flow's <see cref="ArchLevel1Graph.MappedFiles"/> (the files the flow has seen), so they stop counting as new and
/// the project stops asking for an Update. Steps, edges and anchors are left as they are; a later anchor in one of
/// these files, or a call into it, is still caught by the usual checks.
/// </summary>
public static class ArchMappedFiles
{
    /// <summary>The record with <paramref name="files"/> added to the project's mapped files, and how many were new.</summary>
    public static (WorkspaceArchitectureRecord Record, int Added) MarkNotInFlow(
        WorkspaceArchitectureRecord record, string subsystemId, IReadOnlyCollection<string> files)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(files);

        int added = 0;
        var subsystems = record.Subsystems.Select(sub =>
        {
            if (!string.Equals(sub.Id, subsystemId, StringComparison.OrdinalIgnoreCase) || sub.Level1Graph is not { } flow) return sub;

            var mapped = (flow.MappedFiles ?? Array.Empty<string>()).ToList();
            var known = new HashSet<string>(mapped.Select(f => ArchSymbolUtilities.NormalizeRelativePath(f)), StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                string normalized = ArchSymbolUtilities.NormalizeRelativePath(file);
                if (normalized.Length == 0 || !known.Add(normalized)) continue;
                mapped.Add(normalized);
                added++;
            }
            return added == 0 ? sub : sub with { Level1Graph = flow with { MappedFiles = mapped } };
        }).ToList();

        return added == 0 ? (record, 0) : (record with { Subsystems = subsystems }, added);
    }
}
