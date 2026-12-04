using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level0;

/// <summary>What a manual grouping did: the record (the same instance when nothing changed) and a line for the user.</summary>
public sealed record ArchGroupingEdit(WorkspaceArchitectureRecord Record, string Message, string? GroupId = null);

public static partial class ArchSubsystemGrouping
{
    /// <summary>
    /// "Group with…": puts project <paramref name="projectId"/> together with <paramref name="targetId"/>. A group target
    /// (or a project inside one) takes the project in; a standalone project forms a new group with it. The project
    /// leaves any group it was in, and a group left with one project dissolves. INVARIANT: every group this creates or
    /// changes is user-edited, so Auto-group, Refine and the oversized regroup leave it alone.
    /// </summary>
    public static ArchGroupingEdit GroupWith(WorkspaceArchitectureRecord record, string projectId, string targetId)
    {
        ArgumentNullException.ThrowIfNull(record);
        var byId = record.Subsystems.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        if (!byId.TryGetValue(projectId, out var project) || !IsGroupable(project))
        {
            return new(record, "Only a project (not a foundation, test suite or planned project) can be grouped.");
        }

        var groups = EffectiveGroups(record).ToList();
        var groupOf = GroupOfMember(groups);
        string? targetGroupId = FindGroup(record, targetId)?.Id
                                ?? (groupOf.TryGetValue(targetId, out var g) ? g : null);

        if (targetGroupId == null)
        {
            if (!byId.TryGetValue(targetId, out var other) || !IsGroupable(other) ||
                string.Equals(other.Id, project.Id, StringComparison.OrdinalIgnoreCase))
            {
                return new(record, "Pick another project or a group.");
            }

            var rest = WithoutMember(groups, project.Id);
            var used = new HashSet<string>(rest.Select(x => x.Id), StringComparer.OrdinalIgnoreCase);
            string title = NewGroupTitle(project, other);
            string id = UniqueId(ArchSymbolUtilities.CreateSlugId("grp", title), used);
            var members = new List<string> { other.Id, project.Id };
            var (x0, y0) = InitialPosition(members, byId);
            rest.Add(new ArchSubsystemGroup(id, title, null, members, IsUserEdited: true, x0, y0));
            return new(WithGroups(record, rest), $"Grouped {other.Title} and {project.Title} as '{title}' · Rename group… to name it.", id);
        }

        if (groupOf.TryGetValue(project.Id, out var current) && string.Equals(current, targetGroupId, StringComparison.OrdinalIgnoreCase))
        {
            return new(record, $"{project.Title} is already in that group.", targetGroupId);
        }

        var next = WithoutMember(groups, project.Id).Select(x =>
            string.Equals(x.Id, targetGroupId, StringComparison.OrdinalIgnoreCase)
                ? x with { MemberIds = x.MemberIds.Append(project.Id).ToList(), IsUserEdited = true }
                : x).ToList();
        string groupTitle = next.First(x => string.Equals(x.Id, targetGroupId, StringComparison.OrdinalIgnoreCase)).Title;
        return new(WithGroups(record, next), $"{project.Title} added to '{groupTitle}'.", targetGroupId);
    }

    /// <summary>
    /// "Remove from group": <paramref name="projectId"/> becomes a standalone card; the group stays (user-edited) unless
    /// it is left with one project, which then dissolves. The same record when the project is in no group.
    /// </summary>
    public static ArchGroupingEdit RemoveFromGroup(WorkspaceArchitectureRecord record, string projectId)
    {
        ArgumentNullException.ThrowIfNull(record);
        var groups = EffectiveGroups(record).ToList();
        var group = groups.FirstOrDefault(x => x.MemberIds.Contains(projectId, StringComparer.OrdinalIgnoreCase));
        if (group == null) return new(record, "That project is in no group.");

        string title = ArchSubsystemGrouping.TitleOfProject(record, projectId);
        var next = WithoutMember(groups, projectId);
        bool dissolved = !next.Any(x => string.Equals(x.Id, group.Id, StringComparison.OrdinalIgnoreCase));
        return new(WithGroups(record, next),
            dissolved ? $"{title} removed; '{group.Title}' had one project left, so it was ungrouped." : $"{title} removed from '{group.Title}'.");
    }

    /// <summary>The group of <paramref name="projectId"/> among the effective groups, or null.</summary>
    public static ArchSubsystemGroup? GroupContaining(WorkspaceArchitectureRecord? record, string? projectId) =>
        string.IsNullOrWhiteSpace(projectId)
            ? null
            : EffectiveGroups(record).FirstOrDefault(x => x.MemberIds.Contains(projectId, StringComparer.OrdinalIgnoreCase));

    // Takes the project out of its group; that group is user-edited from now on, or dropped below MinMembers.
    private static List<ArchSubsystemGroup> WithoutMember(IReadOnlyList<ArchSubsystemGroup> groups, string projectId)
    {
        var result = new List<ArchSubsystemGroup>(groups.Count);
        foreach (var x in groups)
        {
            if (!x.MemberIds.Contains(projectId, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(x);
                continue;
            }
            var members = x.MemberIds.Where(m => !string.Equals(m, projectId, StringComparison.OrdinalIgnoreCase)).ToList();
            if (members.Count >= MinMembers) result.Add(x with { MemberIds = members, IsUserEdited = true });
        }
        return result;
    }

    // The name segments the two share ("WonderBuild.Brain" for Brain.Wpf and Brain.Godot), else "A + B".
    private static string NewGroupTitle(ArchSubsystemNode a, ArchSubsystemNode b)
    {
        var tokens = new List<List<string>> { NameTokens(a), NameTokens(b) };
        int shared = CommonPrefixLength(tokens);
        return shared > 0 ? string.Join(".", tokens[0].Take(shared)) : $"{a.Title} + {b.Title}";
    }

    private static string TitleOfProject(WorkspaceArchitectureRecord record, string projectId) =>
        record.Subsystems.FirstOrDefault(s => string.Equals(s.Id, projectId, StringComparison.OrdinalIgnoreCase))?.Title ?? projectId;
}
