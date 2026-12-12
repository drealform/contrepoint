using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level0;

/// <summary>A proposed group (from Refine Subsystems): title, summary and member subsystem ids.</summary>
public sealed record ArchGroupProposal(string Title, string? Summary, IReadOnlyList<string> MemberIds);

/// <summary>A proposed subsystem rename (from Refine Subsystems).</summary>
public sealed record ArchSubsystemRenameProposal(string Id, string? Title, string? Summary);

/// <summary>What applying a refinement changed and what it dropped.</summary>
public sealed record ArchRefinementOutcome(
    WorkspaceArchitectureRecord Record,
    int AppliedGroups,
    int AppliedRenames,
    IReadOnlyList<string> Dropped);

/// <summary>
/// A group's live badges: the aggregate of its members' staleness, scope, Task/Plan overlays and pins.
/// <see cref="UnmappedFileCount"/> sums the members' new unmapped files (drift without a drifted step).
/// </summary>
public sealed record ArchGroupBadges(
    ArchNodeStaleness Staleness,
    string StalenessText,
    int StagedChangeCount,
    int StagedFileCount,
    IReadOnlyList<int> PlannedTaskNumbers,
    bool IsBlastRadius,
    bool IsActiveFile,
    int InScopeMemberCount,
    bool AllMembersPinned,
    double CardOpacity,
    int UnmappedFileCount = 0)
{
    public string? StagedBadgeText => StagedChangeCount > 0
        ? $"Staged: {StagedChangeCount} {(StagedChangeCount == 1 ? "change" : "changes")} · {StagedFileCount} {(StagedFileCount == 1 ? "file" : "files")}"
        : null;

    public string? PlannedBadgeText => PlannedTaskNumbers.Count > 0
        ? "Planned: " + string.Join(", ", PlannedTaskNumbers.Select(n => $"#{n}"))
        : null;
}

/// <summary>
/// Pure helpers for Level 0 subsystem groups (<see cref="WorkspaceArchitectureRecord.SubsystemGroups"/>): the 0-token
/// Auto-group, applying a validated Refine Subsystems answer, ungroup / rename / pin, pruning on refresh, and the
/// aggregation a grouped Level 0 is drawn with (group edges, group divergences, group badges).
/// <para>
/// Only <see cref="ArchSubsystemTier.Primary"/> subsystems are groupable; Foundations and Test Suites have
/// their own bars. A subsystem is in at most one group (the first group listing it wins) and a group keeps at least
/// <see cref="MinMembers"/> members. Every function is deterministic and returns the same record instance when nothing
/// changes.
/// </para>
/// </summary>
public static partial class ArchSubsystemGrouping
{
    public const int MinMembers = 2;

    /// <summary>More ungrouped Primary subsystems than this and the tab suggests Auto-group.</summary>
    public const int SuggestAutoGroupThreshold = 8;

    private static readonly char[] NameSeparators = ['.', '-', '_'];

    /// <summary>True when <paramref name="sub"/> can be a group member.</summary>
    public static bool IsGroupable(ArchSubsystemNode sub) =>
        sub is { Tier: ArchSubsystemTier.Primary };

    /// <summary>The groups of <paramref name="record"/>, each limited to live groupable members, singletons dropped.</summary>
    public static IReadOnlyList<ArchSubsystemGroup> EffectiveGroups(WorkspaceArchitectureRecord? record)
    {
        if (record?.SubsystemGroups is not { Count: > 0 } groups) return Array.Empty<ArchSubsystemGroup>();
        var groupable = new HashSet<string>(record.Subsystems.Where(IsGroupable).Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        return Prune(groups, groupable);
    }

    /// <summary>Member id → group id, for the effective groups.</summary>
    public static Dictionary<string, string> GroupOfMember(IReadOnlyList<ArchSubsystemGroup> groups)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            foreach (var m in g.MemberIds) map.TryAdd(m, g.Id);
        }
        return map;
    }

    /// <summary>Groupable subsystems that are in no group.</summary>
    public static int UngroupedPrimaryCount(WorkspaceArchitectureRecord? record)
    {
        if (record == null) return 0;
        var grouped = GroupOfMember(EffectiveGroups(record));
        return record.Subsystems.Count(s => IsGroupable(s) && !grouped.ContainsKey(s.Id));
    }

    public static ArchSubsystemGroup? FindGroup(WorkspaceArchitectureRecord? record, string? groupId) =>
        string.IsNullOrWhiteSpace(groupId)
            ? null
            : EffectiveGroups(record).FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Keeps only members in <paramref name="groupableIds"/>, each member in its first group only, and drops groups
    /// left with fewer than <see cref="MinMembers"/> members. Order of groups and members is kept.
    /// </summary>
    public static IReadOnlyList<ArchSubsystemGroup> Prune(IReadOnlyList<ArchSubsystemGroup> groups, IReadOnlySet<string> groupableIds)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ArchSubsystemGroup>();
        bool changed = false;
        foreach (var g in groups)
        {
            if (g == null || string.IsNullOrWhiteSpace(g.Id) || !ids.Add(g.Id)) { changed = true; continue; }
            var members = (g.MemberIds ?? Array.Empty<string>())
                .Where(m => !string.IsNullOrWhiteSpace(m) && groupableIds.Contains(m) && taken.Add(m))
                .ToList();
            if (members.Count < MinMembers)
            {
                foreach (var m in members) taken.Remove(m);
                changed = true;
                continue;
            }

            if (members.Count != (g.MemberIds?.Count ?? 0))
            {
                changed = true;
                result.Add(g with { MemberIds = members });
            }
            else
            {
                result.Add(g);
            }
        }
        return changed ? result : groups;
    }

    /// <summary>
    /// The groups as a refresh keeps them: members that no longer exist or are no longer Primary are dropped, then
    /// groups left with fewer than two members. New subsystems join no group. Null when the record had no groups.
    /// </summary>
    public static IReadOnlyList<ArchSubsystemGroup>? PreserveOnRefresh(
        IReadOnlyList<ArchSubsystemGroup>? previous,
        IReadOnlyList<ArchSubsystemNode> subsystems)
    {
        if (previous == null) return null;
        var groupable = new HashSet<string>(subsystems.Where(IsGroupable).Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        return Prune(previous, groupable).ToList();
    }

    // ------------------------------------------------------------------ Refine

    /// <summary>
    /// Validates and applies a Refine Subsystems answer. Unknown, duplicate and non-groupable ids are dropped, groups left
    /// with fewer than two members are dropped, members of user-edited groups stay where they are, and user-pinned
    /// subsystems (renamed by the user) keep their title and summary. The answer replaces every group that is not
    /// user-edited; applied groups have <see cref="ArchSubsystemGroup.Source"/> <c>llm</c>.
    /// </summary>
    public static ArchRefinementOutcome ApplyRefinement(
        WorkspaceArchitectureRecord record,
        IReadOnlyList<ArchGroupProposal>? groups,
        IReadOnlyList<ArchSubsystemRenameProposal>? renames)
    {
        ArgumentNullException.ThrowIfNull(record);
        var dropped = new List<string>();
        var byId = record.Subsystems.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var existing = EffectiveGroups(record);
        var userEdited = existing.Where(g => g.IsUserEdited).ToList();
        var taken = new HashSet<string>(userEdited.SelectMany(g => g.MemberIds), StringComparer.OrdinalIgnoreCase);
        var usedIds = new HashSet<string>(userEdited.Select(g => g.Id), StringComparer.OrdinalIgnoreCase);
        var previousById = existing.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);

        var result = new List<ArchSubsystemGroup>(userEdited);
        int applied = 0;
        foreach (var proposal in groups ?? Array.Empty<ArchGroupProposal>())
        {
            if (proposal == null) continue;
            string title = (proposal.Title ?? string.Empty).Trim();
            var members = new List<string>();
            foreach (var raw in proposal.MemberIds ?? Array.Empty<string>())
            {
                string id = (raw ?? string.Empty).Trim();
                if (!byId.TryGetValue(id, out var sub)) { dropped.Add($"unknown id '{id}'"); continue; }
                if (!IsGroupable(sub)) { dropped.Add($"'{sub.Id}' is not a Primary subsystem"); continue; }
                if (!taken.Add(sub.Id)) { dropped.Add($"'{sub.Id}' is already in a group"); continue; }
                members.Add(sub.Id);
            }

            if (title.Length == 0 || members.Count < MinMembers)
            {
                foreach (var m in members) taken.Remove(m);
                dropped.Add($"group '{(title.Length == 0 ? "(untitled)" : title)}' has fewer than {MinMembers} valid members");
                continue;
            }

            string gid = UniqueId(ArchSymbolUtilities.CreateSlugId("grp", title), usedIds);
            previousById.TryGetValue(gid, out var prev);
            var (x, y) = prev?.SavedX != null ? (prev.SavedX, prev.SavedY) : InitialPosition(members, byId);
            string? summary = string.IsNullOrWhiteSpace(proposal.Summary) ? null : proposal.Summary.Trim();
            result.Add(new ArchSubsystemGroup(gid, title, summary, members, false, x, y, ArchSubsystemGroup.LlmSource));
            applied++;
        }

        int renamed = 0;
        var subsystems = record.Subsystems.ToList();
        var seenRenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rename in renames ?? Array.Empty<ArchSubsystemRenameProposal>())
        {
            string id = (rename?.Id ?? string.Empty).Trim();
            if (rename == null || !byId.TryGetValue(id, out var sub)) { dropped.Add($"rename of unknown id '{id}'"); continue; }
            if (!IsGroupable(sub)) { dropped.Add($"rename of non-Primary '{sub.Id}'"); continue; }
            if (sub.IsUserPinned) { dropped.Add($"rename of user-pinned '{sub.Id}'"); continue; }
            if (!seenRenames.Add(sub.Id)) continue;
            string newTitle = string.IsNullOrWhiteSpace(rename.Title) ? sub.Title : rename.Title.Trim();
            string newSummary = string.IsNullOrWhiteSpace(rename.Summary) ? sub.Summary : rename.Summary.Trim();
            if (newTitle == sub.Title && newSummary == sub.Summary) continue;
            int idx = subsystems.FindIndex(s => string.Equals(s.Id, sub.Id, StringComparison.OrdinalIgnoreCase));
            subsystems[idx] = sub with { Title = newTitle, Summary = newSummary };
            renamed++;
        }

        var next = record with
        {
            Subsystems = renamed > 0 ? subsystems : record.Subsystems,
            SubsystemGroups = result,
            UpdatedAtUtc = DateTime.UtcNow
        };
        return new ArchRefinementOutcome(next, applied, renamed, dropped);
    }

    // ------------------------------------------------------------------ Edits

    /// <summary>Removes the group; its members become standalone cards again. Same instance when absent.</summary>
    public static WorkspaceArchitectureRecord Ungroup(WorkspaceArchitectureRecord record, string groupId)
    {
        ArgumentNullException.ThrowIfNull(record);
        var groups = record.SubsystemGroups ?? Array.Empty<ArchSubsystemGroup>();
        if (!groups.Any(g => string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase))) return record;
        return WithGroups(record, groups.Where(g => !string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>Renames and/or re-notes a group and marks it user-edited (Auto-group and Refine leave it alone).</summary>
    public static WorkspaceArchitectureRecord Rename(WorkspaceArchitectureRecord record, string groupId, string? title, string? summary)
    {
        ArgumentNullException.ThrowIfNull(record);
        var groups = record.SubsystemGroups ?? Array.Empty<ArchSubsystemGroup>();
        bool changed = false;
        var next = groups.Select(g =>
        {
            if (!string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase)) return g;
            string nextTitle = string.IsNullOrWhiteSpace(title) ? g.Title : title.Trim();
            string? nextSummary = summary == null ? g.Summary : (string.IsNullOrWhiteSpace(summary) ? null : summary.Trim());
            if (nextTitle == g.Title && nextSummary == g.Summary && g.IsUserEdited) return g;
            changed = true;
            return g with { Title = nextTitle, Summary = nextSummary, IsUserEdited = true };
        }).ToList();
        return changed ? WithGroups(record, next) : record;
    }

    /// <summary>
    /// Pins every member of the group into the run scope, or unpins them all when all of them are already pinned.
    /// </summary>
    public static WorkspaceArchitectureRecord TogglePinGroup(WorkspaceArchitectureRecord record, string groupId)
    {
        ArgumentNullException.ThrowIfNull(record);
        var group = FindGroup(record, groupId);
        if (group == null) return record;
        var pins = (record.SelectedNodeIds ?? Array.Empty<string>()).ToList();
        var pinSet = new HashSet<string>(pins, StringComparer.OrdinalIgnoreCase);
        if (group.MemberIds.All(pinSet.Contains))
        {
            var members = new HashSet<string>(group.MemberIds, StringComparer.OrdinalIgnoreCase);
            pins = pins.Where(p => !members.Contains(p)).ToList();
        }
        else
        {
            pins.AddRange(group.MemberIds.Where(m => !pinSet.Contains(m)));
        }
        return record with { SelectedNodeIds = pins, UpdatedAtUtc = DateTime.UtcNow };
    }

    /// <summary>Saves a group card's top-left position. Same instance when the group is absent.</summary>
    public static WorkspaceArchitectureRecord SavePosition(WorkspaceArchitectureRecord record, string groupId, double? x, double? y)
    {
        var groups = record.SubsystemGroups ?? Array.Empty<ArchSubsystemGroup>();
        if (!groups.Any(g => string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase))) return record;
        return WithGroups(record, groups.Select(g =>
            string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase) ? g with { SavedX = x, SavedY = y } : g).ToList());
    }

    /// <summary>
    /// Saves where the user put outside cards in an opened group. Entries for cards the group no longer shows
    /// (<paramref name="shownNodeIds"/>: its outside cards now) are dropped. Same instance when the group is absent.
    /// </summary>
    public static WorkspaceArchitectureRecord SaveOutsidePositions(WorkspaceArchitectureRecord record, string groupId,
        IReadOnlyDictionary<string, (double X, double Y)> moved, IReadOnlyCollection<string> shownNodeIds)
    {
        var groups = record.SubsystemGroups ?? Array.Empty<ArchSubsystemGroup>();
        var group = groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.OrdinalIgnoreCase));
        if (group == null || moved.Count == 0) return record;

        var shown = new HashSet<string>(shownNodeIds, StringComparer.OrdinalIgnoreCase);
        var kept = (group.OutsidePositions ?? Array.Empty<ArchOutsideCardPosition>())
            .Where(p => shown.Contains(p.NodeId) && !moved.ContainsKey(p.NodeId));
        var positions = kept.Concat(moved.Select(m => new ArchOutsideCardPosition(m.Key, m.Value.X, m.Value.Y)))
            .OrderBy(p => p.NodeId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return WithGroups(record, groups.Select(g => ReferenceEquals(g, group) ? g with { OutsidePositions = positions } : g).ToList());
    }

    private static WorkspaceArchitectureRecord WithGroups(WorkspaceArchitectureRecord record, IReadOnlyList<ArchSubsystemGroup> groups) =>
        record with { SubsystemGroups = groups, UpdatedAtUtc = DateTime.UtcNow };

}
