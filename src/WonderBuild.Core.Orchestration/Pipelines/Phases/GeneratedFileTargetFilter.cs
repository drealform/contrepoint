using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Core.Orchestration.Pipelines.Phases;

/// <summary>
/// Generated files are shown to the planner so it knows where types live, but they are rewritten by the build: a planned
/// change to one is dropped (its source change carries it), and nothing keeps waiting on it. A change that edits a symbol
/// only generated code declares (e.g. through a file that re-exports it) is dropped the same way.
/// </summary>
public static class GeneratedFileTargetFilter
{
    public static IReadOnlyList<string> GeneratedPaths(WorkspaceSymbolMapPayload? symbolMap) =>
        symbolMap?.Outlines?.Where(o => o.IsGenerated).Select(o => o.FilePath).ToList() ?? new List<string>();

    public static TaskOutlineSchema DropGeneratedTargets(TaskOutlineSchema outline, IReadOnlyList<string> generatedPaths, out IReadOnlyList<TargetChangeItem> dropped)
    {
        ArgumentNullException.ThrowIfNull(generatedPaths);
        return Drop(outline, t => IsGenerated(t.FilePath, generatedPaths), out dropped);
    }

    /// <summary>
    /// Drops changes to generated files, and changes that edit an existing symbol which, among files with the target's
    /// extension, only generated files declare.
    /// </summary>
    public static TaskOutlineSchema DropGeneratedTargets(TaskOutlineSchema outline, WorkspaceSymbolMapPayload? symbolMap, out IReadOnlyList<TargetChangeItem> dropped)
    {
        var generatedPaths = GeneratedPaths(symbolMap);
        return Drop(outline, t => IsGenerated(t.FilePath, generatedPaths) || DeclaredOnlyInGeneratedCode(t, symbolMap), out dropped);
    }

    /// <summary>
    /// Drops changes without a file path: nothing can apply them, and staging groups changes by file. A model that put
    /// another shape into the change list (e.g. an option object, {"id","options","changes"}) parses into one.
    /// A Manual change needs no file: the user does it, wherever that is.
    /// </summary>
    public static TaskOutlineSchema DropTargetsWithoutPath(TaskOutlineSchema outline, out IReadOnlyList<TargetChangeItem> dropped) =>
        Drop(outline, t => string.IsNullOrWhiteSpace(t.FilePath) && !t.Action.IsManual(), out dropped);

    private static TaskOutlineSchema Drop(TaskOutlineSchema outline, Func<TargetChangeItem, bool> isDropped, out IReadOnlyList<TargetChangeItem> dropped)
    {
        ArgumentNullException.ThrowIfNull(outline);

        var all = (outline.TargetChanges ?? Array.Empty<TargetChangeItem>())
            .Concat((outline.Alternatives ?? Array.Empty<AlternativeOption>()).SelectMany(a => a.TargetChanges ?? Array.Empty<TargetChangeItem>()));
        var droppedList = all.Where(isDropped).ToList();
        dropped = droppedList;
        if (droppedList.Count == 0) return outline;

        // Ids are unique only within one list (the direct targets or one alternative), so each list is pruned on its own.
        IReadOnlyList<TargetChangeItem>? Keep(IReadOnlyList<TargetChangeItem>? targets)
        {
            if (targets == null) return null;

            var droppedIds = new HashSet<string>(
                targets.Where(t => droppedList.Any(d => ReferenceEquals(d, t))).Select(t => t.Id),
                StringComparer.OrdinalIgnoreCase);
            if (droppedIds.Count == 0) return targets;

            return targets
                .Where(t => !droppedList.Any(d => ReferenceEquals(d, t)))
                .Select(t => t.DependsOn is { Count: > 0 } deps && deps.Any(droppedIds.Contains)
                    ? t with { DependsOn = deps.Where(d => !droppedIds.Contains(d)).ToList() }
                    : t)
                .ToList();
        }

        return outline with
        {
            TargetChanges = Keep(outline.TargetChanges),
            Alternatives = outline.Alternatives?.Select(a => a with { TargetChanges = Keep(a.TargetChanges) ?? Array.Empty<TargetChangeItem>() }).ToList()
        };
    }

    private static bool IsGenerated(string filePath, IReadOnlyList<string> generatedPaths) =>
        !string.IsNullOrWhiteSpace(filePath) && generatedPaths.Any(g => WorkspaceHydrationPhase.IsSameFile(g, filePath));

    /// <summary>
    /// The change edits an existing symbol, a generated file with the target's extension declares it, and no hand-written
    /// file with that extension does (the target file included, when the map knows it).
    /// </summary>
    private static bool DeclaredOnlyInGeneratedCode(TargetChangeItem target, WorkspaceSymbolMapPayload? symbolMap)
    {
        if (symbolMap?.Outlines is not { Count: > 0 } outlines) return false;
        if (target.Action is not (MutationAction.ReplaceSymbol or MutationAction.DeleteSymbol or MutationAction.ReplaceBlock or MutationAction.DeleteBlock)) return false;
        if (string.IsNullOrWhiteSpace(target.FilePath) || string.IsNullOrWhiteSpace(target.TargetSymbol)) return false;

        string extension = Path.GetExtension(target.FilePath);
        if (extension.Length == 0) return false;

        string name = ChangeSetSoftValidator.ToDeclaredName(target.TargetSymbol);
        int dot = name.LastIndexOf('.');
        if (dot >= 0) name = name[(dot + 1)..];
        if (name.Length == 0) return false;

        bool declaredInGenerated = false;
        foreach (var file in outlines)
        {
            if (!string.Equals(Path.GetExtension(file.FilePath), extension, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Declares(file.Symbols, name)) continue;
            if (!file.IsGenerated) return false;
            declaredInGenerated = true;
        }

        return declaredInGenerated;
    }

    private static bool Declares(IReadOnlyList<OutlineSymbol>? symbols, string name) =>
        symbols != null && symbols.Any(s =>
            (!string.IsNullOrWhiteSpace(s.Name) && string.Equals(ChangeSetSoftValidator.ToDeclaredName(s.Name), name, StringComparison.Ordinal))
            || Declares(s.Children, name));
}
