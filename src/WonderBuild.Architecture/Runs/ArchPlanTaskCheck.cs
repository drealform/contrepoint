using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
namespace WonderBuild.Architecture.Runs;

/// <summary>
/// The one architecture hint a plan task card shows, muted (never a stopper); <see cref="IsRule"/> is about an avoid
/// rule, otherwise about the pinned scope.
/// </summary>
public sealed record ArchPlanTaskWarning(string Text, bool IsRule);

/// <summary>
/// Plan-time architecture check for one drafted task (0 tok), from the files it expects to touch or create:
/// <list type="bullet">
/// <item><b>Rule:</b> its files sit in both subsystems of a dependency to avoid, so the change may add it.</item>
/// <item><b>Scope:</b> nodes are pinned and some of its files resolve to none of them.</item>
/// </list>
/// Both are muted hints. The rule hint wins; null when there is nothing to say (also when nothing is mapped).
/// </summary>
public static class ArchPlanTaskCheck
{
    public static ArchPlanTaskWarning? Check(
        WorkspaceArchitectureRecord architecture,
        IReadOnlyList<(string File, IReadOnlyList<ArchContextChip> Chips)> files,
        IReadOnlyCollection<string>? pinnedNodeIds)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        if (files.Count == 0) return null;

        var touched = new HashSet<string>(files.SelectMany(f => f.Chips).Select(c => c.SubsystemId), StringComparer.OrdinalIgnoreCase);
        foreach (var rule in ArchForbiddenEdges.Describe(architecture))
        {
            if (touched.Contains(rule.SourceId) && touched.Contains(rule.TargetId))
            {
                return new ArchPlanTaskWarning($"Hint: touches both sides of \"{rule.Text}\"; prefer not adding that dependency", IsRule: true);
            }
        }

        if (pinnedNodeIds is { Count: > 0 })
        {
            var pins = new HashSet<string>(pinnedNodeIds, StringComparer.OrdinalIgnoreCase);
            int outside = files.Count(f => !f.Chips.Any(c => pins.Contains(c.SubsystemId) || (c.StepId != null && pins.Contains(c.StepId))));
            if (outside > 0)
            {
                return new ArchPlanTaskWarning(
                    outside == files.Count
                        ? "All its files are outside the pinned scope"
                        : $"{outside} of {files.Count} files outside the pinned scope",
                    IsRule: false);
            }
        }
        return null;
    }

    /// <summary>
    /// The invariant notes of the nodes a task's chips point at, steps before their subsystem, each once:
    /// "Core ▸ Run: never block the UI thread", "Core: stays UI-free". Empty when none carries a note.
    /// </summary>
    public static IReadOnlyList<string> Invariants(WorkspaceArchitectureRecord architecture, IEnumerable<ArchContextChip> chips)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        var subById = new Dictionary<string, ArchSubsystemNode>(StringComparer.OrdinalIgnoreCase);
        var stepById = new Dictionary<string, ArchStepNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var sub in architecture.Subsystems)
        {
            subById.TryAdd(sub.Id, sub);
            foreach (var step in sub.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>()) stepById.TryAdd(step.Id, step);
        }

        var lines = new List<string>();
        void Add(string label, string? note)
        {
            if (string.IsNullOrWhiteSpace(note)) return;
            string line = $"{label}: {note.Trim()}";
            if (!lines.Contains(line)) lines.Add(line);
        }

        foreach (var chip in chips)
        {
            if (!subById.TryGetValue(chip.SubsystemId, out var sub)) continue;
            if (chip.StepId != null && stepById.TryGetValue(chip.StepId, out var step)) Add($"{sub.Title} ▸ {step.Title}", step.InvariantNote);
            Add(sub.Title, sub.InvariantNote);
        }
        return lines;
    }

    /// <summary>
    /// One line for the whole plan: the subsystems its tasks touch, most touched first, with how many tasks touch each,
    /// and how many tasks carry a hint: "Touches ▣ Core (3 tasks) · ▣ Ui (1 task) · 1 hint". At most
    /// <paramref name="maxSubsystems"/> are named, the rest counted. Null when no task maps anywhere.
    /// </summary>
    public static string? ImpactSummary(IReadOnlyList<(IReadOnlyList<ArchContextChip> Chips, bool HasHint)> tasks, int maxSubsystems = 4)
    {
        var ranked = ImpactRanking(tasks.Select(t => t.Chips).ToList());
        if (ranked.Count == 0) return null;

        var parts = ranked.Take(maxSubsystems).Select(s => $"▣ {s.Title} ({s.TaskIndexes.Count} {(s.TaskIndexes.Count == 1 ? "task" : "tasks")})").ToList();
        if (ImpactTail(ranked.Count, tasks.Count(t => t.HasHint), maxSubsystems) is { } tail) parts.Add(tail);
        return "Touches " + string.Join(" · ", parts);
    }

    /// <summary>
    /// The subsystems a plan's tasks touch, most touched first (ties keep first-seen order), each with the indexes (into
    /// <paramref name="taskChips"/>) of the tasks touching it. The one ranking behind the impact line and its chips.
    /// </summary>
    public static IReadOnlyList<(string SubsystemId, string Title, IReadOnlyList<int> TaskIndexes)> ImpactRanking(
        IReadOnlyList<IReadOnlyList<ArchContextChip>> taskChips)
    {
        var bySub = new Dictionary<string, (string Title, List<int> Tasks, int Order)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < taskChips.Count; i++)
        {
            foreach (var chip in taskChips[i].GroupBy(c => c.SubsystemId, StringComparer.OrdinalIgnoreCase).Select(g => g.First()))
            {
                if (!bySub.TryGetValue(chip.SubsystemId, out var entry))
                {
                    entry = (chip.SubsystemTitle, new List<int>(), bySub.Count);
                    bySub[chip.SubsystemId] = entry;
                }
                entry.Tasks.Add(i);
            }
        }

        return bySub
            .OrderByDescending(kv => kv.Value.Tasks.Count)
            .ThenBy(kv => kv.Value.Order)
            .Select(kv => (kv.Key, kv.Value.Title, (IReadOnlyList<int>)kv.Value.Tasks))
            .ToList();
    }

    /// <summary>The end of the impact line after the named subsystems: "+2 more · 1 hint"; null when there is none.</summary>
    public static string? ImpactTail(int subsystemCount, int hintCount, int maxSubsystems = 4)
    {
        var parts = new List<string>();
        if (subsystemCount > maxSubsystems) parts.Add($"+{subsystemCount - maxSubsystems} more");
        if (hintCount > 0) parts.Add(hintCount == 1 ? "1 hint" : $"{hintCount} hints");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }
}
