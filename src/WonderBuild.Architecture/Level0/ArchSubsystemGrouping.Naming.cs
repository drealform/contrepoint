using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level0;

/// <summary>Auto-group naming and folder heuristics of <see cref="ArchSubsystemGrouping"/>.</summary>
public static partial class ArchSubsystemGrouping
{
    // ------------------------------------------------------------------ Auto-group

    /// <summary>
    /// 0-token deterministic grouping. User-edited and Refine (<c>llm</c>) groups are kept and their members left alone;
    /// earlier <c>auto</c> groups are recomputed. The remaining groupable subsystems are grouped by the first segment of
    /// their project name (split on <c>.</c>, <c>-</c>, <c>_</c>) after the product name is removed, titled by the
    /// longest segment prefix the members share. The product name is the name prefix most projects share (the family,
    /// see <see cref="FindFamily"/>), so a few projects of another name at the repository root do not stop it being
    /// removed (which put the whole product into one group). With such outsiders, a family project without a partner
    /// stays on its own card and the outsiders go into one <see cref="OtherGroupTitle"/> group (outsiders that share a
    /// first segment get their own group first); without outsiders, projects without a partner fall back to a shared
    /// parent folder (unless every project shares it). No singleton groups; ids are <c>grp:&lt;slug&gt;</c>.
    /// </summary>
    public static WorkspaceArchitectureRecord AutoGroup(WorkspaceArchitectureRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var groupable = record.Subsystems.Where(IsGroupable)
            .OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .ToList();
        var existing = EffectiveGroups(record);
        var kept = existing.Where(g => g.IsUserEdited || !string.Equals(g.Source, ArchSubsystemGroup.AutoSource, StringComparison.OrdinalIgnoreCase)).ToList();
        var keptMembers = new HashSet<string>(kept.SelectMany(g => g.MemberIds), StringComparer.OrdinalIgnoreCase);
        var candidates = groupable.Where(s => !keptMembers.Contains(s.Id)).ToList();

        var proposals = ComputeAutoGroups(groupable, candidates);

        var usedIds = new HashSet<string>(kept.Select(g => g.Id), StringComparer.OrdinalIgnoreCase);
        var previousAuto = existing.Where(g => !kept.Contains(g)).ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
        var byId = record.Subsystems.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var result = new List<ArchSubsystemGroup>(kept);
        foreach (var (key, title, summary, members) in proposals)
        {
            string id = UniqueId(ArchSymbolUtilities.CreateSlugId("grp", key), usedIds);
            previousAuto.TryGetValue(id, out var prev);
            var (x, y) = prev?.SavedX != null ? (prev.SavedX, prev.SavedY) : InitialPosition(members, byId);
            result.Add(new ArchSubsystemGroup(id, title, summary, members, false, x, y, ArchSubsystemGroup.AutoSource));
        }

        return ReferenceEquals(existing, record.SubsystemGroups) && SameGroups(existing, result) ? record : WithGroups(record, result);
    }

    private static bool SameGroups(IReadOnlyList<ArchSubsystemGroup> a, IReadOnlyList<ArchSubsystemGroup> b) =>
        a.Count == b.Count && a.Zip(b).All(p =>
            string.Equals(p.First.Id, p.Second.Id, StringComparison.Ordinal) &&
            string.Equals(p.First.Title, p.Second.Title, StringComparison.Ordinal) &&
            string.Equals(p.First.Source, p.Second.Source, StringComparison.Ordinal) &&
            p.First.MemberIds.SequenceEqual(p.Second.MemberIds, StringComparer.Ordinal));

    private static List<(string Key, string Title, string Summary, List<string> Members)> ComputeAutoGroups(
        IReadOnlyList<ArchSubsystemNode> allGroupable,
        IReadOnlyList<ArchSubsystemNode> candidates)
    {
        var result = new List<(string, string, string, List<string>)>();
        if (candidates.Count < MinMembers) return result;

        var tokensById = allGroupable.ToDictionary(s => s.Id, s => NameTokens(s), StringComparer.OrdinalIgnoreCase);
        var (family, shared) = FindFamily(allGroupable, tokensById);
        var outsiders = candidates.Where(s => !family.Contains(s.Id)).ToList();
        if (outsiders.Count > 0) candidates = candidates.Where(s => family.Contains(s.Id)).ToList();

        // 1. By the first meaningful name segment.
        var byName = new SortedDictionary<string, List<ArchSubsystemNode>>(StringComparer.OrdinalIgnoreCase);
        var leftovers = new List<ArchSubsystemNode>();
        foreach (var sub in candidates)
        {
            var tokens = tokensById[sub.Id];
            if (tokens.Count <= shared) { leftovers.Add(sub); continue; }
            string key = tokens[shared];
            if (!byName.TryGetValue(key, out var list)) byName[key] = list = new List<ArchSubsystemNode>();
            list.Add(sub);
        }

        foreach (var (key, members) in byName)
        {
            if (members.Count < MinMembers) { leftovers.AddRange(members); continue; }
            var memberTokens = members.Select(m => tokensById[m.Id].Skip(shared).ToList()).ToList();
            int common = Math.Max(1, CommonPrefixLength(memberTokens));
            // A group of exactly one project and its sub-projects (Core, Core.Llm) is still named by the shared prefix.
            string title = string.Join(".", memberTokens[0].Take(common));
            result.Add((title.ToLowerInvariant(), title,
                $"Auto-grouped by name prefix '{title}' · {members.Count} projects",
                members.Select(m => m.Id).ToList()));
        }

        if (outsiders.Count > 0)
        {
            // Family projects without a partner stay on their own cards (Contracts, Persistence: often key ones); the
            // projects outside the family are grouped by their own first segment, and the rest go into Other.
            AddOutsiderGroups(outsiders, tokensById, result);
            return Sorted(result);
        }

        // 2. Leftovers by shared parent folder, unless every project shares it (e.g. src/).
        var parentOfAll = allGroupable.Select(s => ParentFolder(s.RootPath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? universalParent = parentOfAll.Count == 1 ? parentOfAll[0] : null;
        foreach (var bucket in leftovers
                     .GroupBy(s => ParentFolder(s.RootPath), StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (bucket.Key == "." || string.Equals(bucket.Key, universalParent, StringComparison.OrdinalIgnoreCase)) continue;
            var members = bucket.OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();
            if (members.Count < MinMembers) continue;
            string leaf = bucket.Key.Contains('/') ? bucket.Key[(bucket.Key.LastIndexOf('/') + 1)..] : bucket.Key;
            result.Add((bucket.Key.ToLowerInvariant(), leaf,
                $"Auto-grouped by folder '{bucket.Key}/' · {members.Count} projects",
                members.Select(m => m.Id).ToList()));
        }

        return Sorted(result);
    }

    /// <summary>The title of the auto group that holds the projects outside the product's name family.</summary>
    public const string OtherGroupTitle = "Other";

    /// <summary>The least share of the groupable projects a name prefix needs to be the product's family.</summary>
    private const double FamilyShare = 0.5;

    /// <summary>
    /// The product's name family: the projects whose names start with the first segment most projects share (at least
    /// <see cref="FamilyShare"/> of them and <see cref="MinMembers"/>), and how many leading segments they all share
    /// (removed before grouping). Without such a segment, every project and the prefix all of them share.
    /// </summary>
    private static (HashSet<string> Family, int Shared) FindFamily(
        IReadOnlyList<ArchSubsystemNode> allGroupable,
        Dictionary<string, List<string>> tokensById)
    {
        var all = new HashSet<string>(allGroupable.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        int sharedByAll = CommonPrefixLength(allGroupable.Select(s => tokensById[s.Id]).ToList());
        if (sharedByAll > 0 || allGroupable.Count == 0) return (all, sharedByAll);

        var top = allGroupable
            .Where(s => tokensById[s.Id].Count > 0)
            .GroupBy(s => tokensById[s.Id][0], StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (top == null || top.Count() < MinMembers || top.Count() < allGroupable.Count * FamilyShare) return (all, 0);

        var members = top.ToList();
        return (new HashSet<string>(members.Select(s => s.Id), StringComparer.OrdinalIgnoreCase),
            CommonPrefixLength(members.Select(s => tokensById[s.Id]).ToList()));
    }

    /// <summary>Outsiders that share a first segment get a group each; the rest go into one Other group.</summary>
    private static void AddOutsiderGroups(
        IReadOnlyList<ArchSubsystemNode> outsiders,
        Dictionary<string, List<string>> tokensById,
        List<(string, string, string, List<string>)> result)
    {
        var other = new List<ArchSubsystemNode>();
        foreach (var bucket in outsiders
                     .GroupBy(s => tokensById[s.Id].Count > 0 ? tokensById[s.Id][0] : string.Empty, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var members = bucket.ToList();
            if (bucket.Key.Length == 0 || members.Count < MinMembers) { other.AddRange(members); continue; }
            int common = Math.Max(1, CommonPrefixLength(members.Select(m => tokensById[m.Id]).ToList()));
            string title = string.Join(".", tokensById[members[0].Id].Take(common));
            result.Add((title.ToLowerInvariant(), title,
                $"Auto-grouped by name prefix '{title}' · {members.Count} projects",
                members.Select(m => m.Id).ToList()));
        }

        if (other.Count < MinMembers) return;
        result.Add(("other", OtherGroupTitle,
            $"Projects outside the main name family · {other.Count} projects",
            other.Select(m => m.Id).ToList()));
    }

    private static List<(string, string, string, List<string>)> Sorted(List<(string, string, string, List<string>)> result) =>
        result
            .Select(r => (r.Item1, r.Item2, r.Item3, r.Item4.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderBy(r => r.Item1, StringComparer.Ordinal)
            .ToList();

    /// <summary>The share of the groupable projects one auto group may hold before a saved map is regrouped once.</summary>
    public const double OversizedAutoGroupShare = 0.6;

    /// <summary>
    /// True when every group is an unedited <c>auto</c> group and one of them holds more than
    /// <see cref="OversizedAutoGroupShare"/> of the groupable projects (with at least <see cref="SuggestAutoGroupThreshold"/>
    /// of them): the whole product in one card, as the grouping did before it found the name family. Regrouping such a
    /// map loses nothing the user made, and a regroup that changes nothing returns the same record.
    /// </summary>
    public static bool HasOversizedAutoGroup(WorkspaceArchitectureRecord? record)
    {
        var groups = EffectiveGroups(record);
        if (groups.Count == 0 || groups.Any(g => g.IsUserEdited || !string.Equals(g.Source, ArchSubsystemGroup.AutoSource, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        int groupable = record!.Subsystems.Count(IsGroupable);
        int largest = groups.Max(g => g.MemberIds.Count);
        return largest > SuggestAutoGroupThreshold && largest > groupable * OversizedAutoGroupShare;
    }

    /// <summary>The project name's segments: the leaf of the root path (or the title for the workspace root).</summary>
    private static List<string> NameTokens(ArchSubsystemNode sub)
    {
        string root = (sub.RootPath ?? string.Empty).Replace('\\', '/').TrimEnd('/');
        string leaf = root.Length == 0 || root == "." ? sub.Title : root[(root.LastIndexOf('/') + 1)..];
        return leaf.Split(NameSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static int CommonPrefixLength(IReadOnlyList<List<string>> lists)
    {
        if (lists.Count == 0) return 0;
        int min = lists.Min(l => l.Count);
        int i = 0;
        for (; i < min; i++)
        {
            string first = lists[0][i];
            if (!lists.All(l => string.Equals(l[i], first, StringComparison.OrdinalIgnoreCase))) break;
        }
        return i;
    }

    private static string ParentFolder(string? rootPath)
    {
        string root = (rootPath ?? string.Empty).Replace('\\', '/').Trim('/');
        int slash = root.LastIndexOf('/');
        return slash > 0 ? root[..slash] : ".";
    }

    private static string UniqueId(string baseId, HashSet<string> used)
    {
        string id = baseId;
        for (int n = 2; !used.Add(id); n++) id = $"{baseId}-{n.ToString(CultureInfo.InvariantCulture)}";
        return id;
    }

    /// <summary>A new group card starts where its first positioned member was.</summary>
    private static (double? X, double? Y) InitialPosition(IEnumerable<string> memberIds, Dictionary<string, ArchSubsystemNode> byId)
    {
        foreach (var id in memberIds)
        {
            if (byId.TryGetValue(id, out var s) && s.SavedX.HasValue && s.SavedY.HasValue) return (s.SavedX, s.SavedY);
        }
        return (null, null);
    }

}
