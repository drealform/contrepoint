using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using WonderBuild.Contracts.Workspace;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Level0;

/// <summary>
/// The one answer to "which Level 0 subsystem owns this file". Every consumer (the Level 0 builder's file counts,
/// edges and tiers; the staleness evaluator's type owners, unmapped files and Level 0 divergence; scope coverage; the
/// reverse anchor index; the Level 1 extraction prompt) reads ownership from here instead of glob-matching
/// <see cref="ArchSubsystemNode.FolderPatterns"/> on its own.
/// <para>
/// <b>Membership is a partition.</b> A workspace-relative file belongs to at most one subsystem: the most specific one
/// whose <see cref="ArchSubsystemNode.FolderPatterns"/> match it. Specificity is the length of the matching pattern's
/// literal prefix (the text before its first <c>*</c>; a pattern without <c>*</c> is the folder <c>pattern/</c>), so a
/// project nested inside another project, or any project under a workspace-root project (<c>**</c>), takes its files
/// away from the enclosing one. Equal specificity goes to the subsystem whose <see cref="ArchSubsystemNode.Id"/> sorts
/// first (ordinal, case-insensitive).
/// </para>
/// <para>
/// <b>TestSuite</b> subsystems own their files like any other tier, so a test project never leaks its files into an
/// enclosing project; but they take no part in the Level 0 reference topology (type ownership, cross-subsystem edges,
/// fan-in tiering, Level 0 divergence) in the builder or the evaluator alike, see
/// <see cref="IsLevel0TopologyParticipant"/>.
/// </para>
/// Build it once per pass (<see cref="For"/> caches per architecture snapshot and symbol map) and pass it around.
/// It is immutable and safe to share across threads.
/// </summary>
public sealed class ArchSubsystemMembership
{
    private static readonly ConditionalWeakTable<IReadOnlyList<ArchSubsystemNode>, CacheSlot> Cache = new();

    private readonly Dictionary<string, List<Rule>> _folderRules;
    private readonly List<Rule> _globRules;
    private readonly Dictionary<string, string> _ownerByFile;
    private readonly Dictionary<string, IReadOnlyList<string>> _filesBySubsystem;
    private readonly HashSet<string> _memberSubsystemIds;

    private sealed record Rule(string SubsystemId, int Specificity, Func<string, bool>? Glob);

    /// <summary>
    /// Per subsystem-list cache. The map-less membership (the reverse anchor index has no symbol map) is kept apart from
    /// the map-backed one, so alternating callers do not evict each other and rebuild every time.
    /// </summary>
    private sealed class CacheSlot
    {
        public ArchSubsystemNode[]? Snapshot;
        public WorkspaceSymbolMapPayload? Map;
        public ArchSubsystemMembership? Value;
        public ArchSubsystemNode[]? MaplessSnapshot;
        public ArchSubsystemMembership? MaplessValue;
    }

    /// <summary>Test hook: memberships built on this thread (<see cref="For"/> misses and direct builds).</summary>
    [ThreadStatic]
    private static int t_buildCount;

    internal static int BuildCountOnThisThread => t_buildCount;

    private ArchSubsystemMembership(IReadOnlyList<ArchSubsystemNode> subsystems, IEnumerable<string> relativePaths)
    {
        t_buildCount++;
        _folderRules = new Dictionary<string, List<Rule>>(StringComparer.OrdinalIgnoreCase);
        _globRules = new List<Rule>();
        _memberSubsystemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sub in subsystems)
        {
            if (sub.FolderPatterns is not { Count: > 0 }) continue;
            _memberSubsystemIds.Add(sub.Id);

            foreach (var raw in sub.FolderPatterns)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string p = NormalizePattern(raw);

                if (TryGetFolderPrefix(p, out var folder))
                {
                    if (!_folderRules.TryGetValue(folder, out var list))
                    {
                        list = new List<Rule>(1);
                        _folderRules[folder] = list;
                    }
                    list.Add(new Rule(sub.Id, folder.Length == 0 ? 0 : folder.Length + 1, null));
                }
                else
                {
                    int star = p.IndexOf('*');
                    _globRules.Add(new Rule(sub.Id, star >= 0 ? star : p.Length, ScopePatterns.Matcher(p)));
                }
            }
        }

        _ownerByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var filesBySub = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in relativePaths)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(path);
            if (rel.Length == 0 || _ownerByFile.ContainsKey(rel)) continue;

            string? owner = ResolveOwner(rel);
            if (owner == null) continue;

            _ownerByFile[rel] = owner;
            if (!filesBySub.TryGetValue(owner, out var files))
            {
                files = new List<string>();
                filesBySub[owner] = files;
            }
            files.Add(rel);
        }

        _filesBySubsystem = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, files) in filesBySub)
        {
            files.Sort(StringComparer.OrdinalIgnoreCase);
            _filesBySubsystem[id] = files;
        }
    }

    /// <summary>Workspace-relative files indexed at build time that some subsystem owns.</summary>
    public IReadOnlyCollection<string> OwnedFiles => _ownerByFile.Keys;

    /// <summary>
    /// Builds the partition of <paramref name="relativePaths"/> (workspace-relative, already normalized against the
    /// symbol map's roots) over <paramref name="subsystems"/>.
    /// </summary>
    public static ArchSubsystemMembership Build(IReadOnlyList<ArchSubsystemNode> subsystems, IEnumerable<string>? relativePaths)
    {
        ArgumentNullException.ThrowIfNull(subsystems);
        return new ArchSubsystemMembership(subsystems, relativePaths ?? Array.Empty<string>());
    }

    /// <summary>Builds the partition of the symbol map's files (normalized against its roots) over <paramref name="subsystems"/>.</summary>
    public static ArchSubsystemMembership Build(IReadOnlyList<ArchSubsystemNode> subsystems, WorkspaceSymbolMapPayload? symbolMap)
    {
        ArgumentNullException.ThrowIfNull(subsystems);
        return new ArchSubsystemMembership(subsystems, EnumerateRelativePaths(symbolMap));
    }

    /// <summary>
    /// The membership for this architecture snapshot and symbol map, built once and reused while both stay the same
    /// instances (the evaluator, scope coverage and reverse index of one refresh share it).
    /// </summary>
    public static ArchSubsystemMembership For(WorkspaceArchitectureRecord architecture, WorkspaceSymbolMapPayload? symbolMap)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        var subsystems = architecture.Subsystems ?? Array.Empty<ArchSubsystemNode>();
        var slot = Cache.GetValue(subsystems, _ => new CacheSlot());
        lock (slot)
        {
            if (symbolMap == null)
            {
                if (slot.MaplessValue != null && IsSameSnapshot(slot.MaplessSnapshot, subsystems))
                {
                    return slot.MaplessValue;
                }

                var mapless = Build(subsystems, symbolMap);
                slot.MaplessSnapshot = subsystems.ToArray();
                slot.MaplessValue = mapless;
                return mapless;
            }

            if (slot.Value != null && ReferenceEquals(slot.Map, symbolMap) && IsSameSnapshot(slot.Snapshot, subsystems))
            {
                return slot.Value;
            }

            var built = Build(subsystems, symbolMap);
            slot.Snapshot = subsystems.ToArray();
            slot.Map = symbolMap;
            slot.Value = built;
            return built;
        }
    }

    /// <summary>
    /// Seeds <see cref="For"/>'s cache with a membership the caller already built over exactly the record's file-owning
    /// subsystems (same ids and folder patterns) and every file of <paramref name="symbolMap"/>, so the Level 0 builder's
    /// partition is reused by the evaluator, scope coverage and extraction of the same refresh.
    /// </summary>
    internal static void Prime(WorkspaceArchitectureRecord architecture, WorkspaceSymbolMapPayload symbolMap, ArchSubsystemMembership membership)
    {
        ArgumentNullException.ThrowIfNull(architecture);
        ArgumentNullException.ThrowIfNull(symbolMap);
        ArgumentNullException.ThrowIfNull(membership);
        var subsystems = architecture.Subsystems ?? Array.Empty<ArchSubsystemNode>();
        var slot = Cache.GetValue(subsystems, _ => new CacheSlot());
        lock (slot)
        {
            slot.Snapshot = subsystems.ToArray();
            slot.Map = symbolMap;
            slot.Value = membership;
        }
    }

    /// <summary>
    /// True for subsystems that take part in the Level 0 reference topology: type ownership, cross-subsystem edges,
    /// fan-in tiering and Level 0 divergence. TestSuite subsystems do not.
    /// </summary>
    public static bool IsLevel0TopologyParticipant(ArchSubsystemNode subsystem)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        return subsystem.Tier != ArchSubsystemTier.TestSuite;
    }

    /// <summary>
    /// The id of the subsystem that owns <paramref name="relativePath"/>, or null when none does. Works for any path,
    /// also one that was not indexed at build time (e.g. a planned new file).
    /// </summary>
    public string? OwnerOf(string relativePath)
    {
        string rel = ArchSymbolUtilities.NormalizeRelativePath(relativePath);
        if (rel.Length == 0) return null;
        return _ownerByFile.TryGetValue(rel, out var owner) ? owner : ResolveOwner(rel);
    }

    /// <summary>True when <paramref name="subsystemId"/> owns <paramref name="relativePath"/>.</summary>
    public bool Owns(string subsystemId, string relativePath) =>
        string.Equals(OwnerOf(relativePath), subsystemId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The indexed files <paramref name="subsystemId"/> owns, sorted (ordinal, case-insensitive).</summary>
    public IReadOnlyList<string> FilesOf(string subsystemId) =>
        _filesBySubsystem.TryGetValue(subsystemId, out var files) ? files : Array.Empty<string>();

    /// <summary>True when this membership knows <paramref name="subsystemId"/> as a file-owning subsystem.</summary>
    public bool Contains(string subsystemId) => _memberSubsystemIds.Contains(subsystemId);

    /// <summary>
    /// A file test for <paramref name="subsystem"/>: ownership through <paramref name="membership"/>. A subsystem the
    /// membership was not built with (not yet in the record) falls back to its own patterns.
    /// </summary>
    public static Func<string, bool> FileFilterFor(ArchSubsystemNode subsystem, ArchSubsystemMembership membership)
    {
        ArgumentNullException.ThrowIfNull(subsystem);
        ArgumentNullException.ThrowIfNull(membership);
        if (membership.Contains(subsystem.Id))
        {
            string id = subsystem.Id;
            return rel => membership.Owns(id, rel);
        }
        return ScopePatterns.MatchAny(subsystem.FolderPatterns);
    }

    internal static IEnumerable<string> EnumerateRelativePaths(WorkspaceSymbolMapPayload? symbolMap)
    {
        if (symbolMap?.Outlines is not { Count: > 0 } outlines) yield break;
        var normalizedRoots = WorkspaceSymbolFormatter.NormalizeRoots(symbolMap.WorkspaceRoot, symbolMap.WorkspaceRoots);
        foreach (var outline in outlines)
        {
            string rel = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, normalizedRoots);
            if (rel.Length > 0) yield return rel;
        }
    }

    private string? ResolveOwner(string rel)
    {
        string? bestId = null;
        int bestSpecificity = -1;

        void Consider(Rule rule)
        {
            if (rule.Specificity > bestSpecificity ||
                (rule.Specificity == bestSpecificity && StringComparer.OrdinalIgnoreCase.Compare(rule.SubsystemId, bestId) < 0))
            {
                bestId = rule.SubsystemId;
                bestSpecificity = rule.Specificity;
            }
        }

        if (_folderRules.Count > 0)
        {
            // The path itself (a folder pattern also names one file) and every ancestor folder, then the workspace root.
            string candidate = rel;
            while (true)
            {
                if (_folderRules.TryGetValue(candidate, out var rules))
                {
                    foreach (var rule in rules) Consider(rule);
                }

                if (candidate.Length == 0) break;
                int slash = candidate.LastIndexOf('/');
                candidate = slash > 0 ? candidate[..slash] : string.Empty;
            }
        }

        foreach (var rule in _globRules)
        {
            if (rule.Specificity < bestSpecificity) continue;
            if (rule.Glob!(rel)) Consider(rule);
        }

        return bestId;
    }

    private static string NormalizePattern(string raw)
    {
        string p = raw.Trim().Replace('\\', '/');
        if (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p;
    }

    /// <summary>
    /// Patterns that mean "this folder and everything under it" (<c>**</c>, <c>a/b/**</c>, or a plain <c>a/b</c>), which
    /// resolve by folder lookup instead of a regex per file.
    /// </summary>
    private static bool TryGetFolderPrefix(string pattern, out string folder)
    {
        if (pattern == "**")
        {
            folder = string.Empty;
            return true;
        }

        string body = pattern.EndsWith("/**", StringComparison.Ordinal) ? pattern[..^3] : pattern;
        if (body.IndexOf('*') >= 0)
        {
            folder = string.Empty;
            return false;
        }

        folder = body.Trim('/');
        return folder.Length > 0;
    }

    private static bool IsSameSnapshot(ArchSubsystemNode[]? snapshot, IReadOnlyList<ArchSubsystemNode> current)
    {
        if (snapshot == null || snapshot.Length != current.Count) return false;
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (!ReferenceEquals(snapshot[i], current[i])) return false;
        }
        return true;
    }
}
