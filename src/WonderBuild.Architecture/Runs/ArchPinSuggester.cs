using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

using WonderBuild.Architecture.Anchors;
namespace WonderBuild.Architecture.Runs;

/// <param name="NodeId">The step or subsystem to pin.</param>
/// <param name="Label">The node title ("Authenticate", or "Core ▸ Authenticate" for a step).</param>
/// <param name="Reason">What in the prompt matched ("`AuthService`", "`Login.cs`").</param>
public sealed record ArchPinSuggestion(string NodeId, string Label, string Reason);

/// <summary>
/// Pin suggestions from the prompt (0 tok): file names and code identifiers the prompt names are matched against Level 1
/// step anchors (file name, type and member names), and whole subsystem titles against the prompt text. Built once per
/// record; <see cref="Suggest"/> is cheap enough to run per keystroke.
/// <list type="bullet">
/// <item>Identifiers match case-sensitively and need 4+ characters, so prose ("run", "core") does not trigger them;
/// file names (with an extension) match case-insensitively.</item>
/// <item>An identifier or file several steps anchor is ambiguous and is skipped.</item>
/// <item>Subsystem titles match as whole words with their exact casing; a subsystem is not suggested when one of its
/// steps is.</item>
/// <item>Nodes already pinned, steps of a pinned subsystem and test suites are never suggested.</item>
/// </list>
/// </summary>
public sealed class ArchPinSuggester
{
    public const int DefaultMax = 3;
    private const int MinIdentifierLength = 4;
    private const int MaxStepsPerToken = 1;

    private static readonly Regex FileToken = new(@"[\w\-./\\]+\.[A-Za-z][A-Za-z0-9]{0,7}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex IdentifierToken = new(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, List<Target>> _byIdentifier = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Target>> _byFileName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Regex Pattern, Target Target)> _subsystemTitles = new();

    private sealed record Target(string NodeId, string SubsystemId, string Label, bool IsStep);

    public ArchPinSuggester(WorkspaceArchitectureRecord? architecture)
    {
        if (architecture == null) return;

        foreach (var sub in architecture.Subsystems)
        {
            if (sub.Tier == ArchSubsystemTier.TestSuite) continue;

            if (sub.Title.Trim().Length >= 3)
            {
                _subsystemTitles.Add((
                    new Regex($@"(?<![\w.]){Regex.Escape(sub.Title.Trim())}(?![\w])", RegexOptions.CultureInvariant),
                    new Target(sub.Id, sub.Id, sub.Title, IsStep: false)));
            }

            foreach (var step in sub.Level1Graph?.Steps ?? Array.Empty<ArchStepNode>())
            {
                var target = new Target(step.Id, sub.Id, $"{sub.Title} ▸ {step.Title}", IsStep: true);
                foreach (var anchor in step.SafeAnchors)
                {
                    string file = Path.GetFileName(anchor.RelativeFilePath.Replace('\\', '/'));
                    if (file.Length > 0) Add(_byFileName, file, target);

                    foreach (var segment in anchor.SymbolPath.Split('.', StringSplitOptions.RemoveEmptyEntries))
                    {
                        string name = ArchSymbolUtilities.StripSignatureParameters(segment).Trim();
                        if (name.Length >= MinIdentifierLength && IdentifierToken.Match(name) is { Success: true } m && m.Length == name.Length)
                        {
                            Add(_byIdentifier, name, target);
                        }
                    }
                }
            }
        }
    }

    public bool IsEmpty => _byIdentifier.Count == 0 && _byFileName.Count == 0 && _subsystemTitles.Count == 0;

    /// <summary>
    /// Up to <paramref name="max"/> suggestions for <paramref name="prompt"/>, most matches first, then in prompt order.
    /// </summary>
    public IReadOnlyList<ArchPinSuggestion> Suggest(
        string? prompt,
        IReadOnlyCollection<string>? pinnedNodeIds,
        int max = DefaultMax,
        IReadOnlyCollection<string>? dismissedNodeIds = null)
    {
        if (string.IsNullOrWhiteSpace(prompt) || IsEmpty || max <= 0) return Array.Empty<ArchPinSuggestion>();

        var pinned = new HashSet<string>(pinnedNodeIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var dismissed = new HashSet<string>(dismissedNodeIds ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        // NodeId -> (target, first match position, hit count, first reason)
        var hits = new Dictionary<string, (Target Target, int Position, int Count, string Reason)>(StringComparer.OrdinalIgnoreCase);

        void Hit(Target target, int position, string reason)
        {
            hits[target.NodeId] = hits.TryGetValue(target.NodeId, out var prior)
                ? (prior.Target, Math.Min(prior.Position, position), prior.Count + 1, prior.Reason)
                : (target, position, 1, reason);
        }

        foreach (Match m in FileToken.Matches(prompt))
        {
            string file = Path.GetFileName(m.Value.Replace('\\', '/'));
            if (_byFileName.TryGetValue(file, out var targets) && targets.Count <= MaxStepsPerToken)
            {
                foreach (var t in targets) Hit(t, m.Index, $"`{file}`");
            }
        }

        foreach (Match m in IdentifierToken.Matches(prompt))
        {
            if (m.Length < MinIdentifierLength) continue;
            if (_byIdentifier.TryGetValue(m.Value, out var targets) && targets.Count <= MaxStepsPerToken)
            {
                foreach (var t in targets) Hit(t, m.Index, $"`{m.Value}`");
            }
        }

        var subsystemsWithStepHits = new HashSet<string>(hits.Values.Select(h => h.Target.SubsystemId), StringComparer.OrdinalIgnoreCase);
        foreach (var (pattern, target) in _subsystemTitles)
        {
            if (subsystemsWithStepHits.Contains(target.NodeId)) continue;
            if (pattern.Match(prompt) is { Success: true } m) Hit(target, m.Index, $"\"{target.Label}\"");
        }

        return hits.Values
            .Where(h => !pinned.Contains(h.Target.NodeId) && !dismissed.Contains(h.Target.NodeId) &&
                        !(h.Target.IsStep && pinned.Contains(h.Target.SubsystemId)))
            .OrderByDescending(h => h.Count)
            .ThenBy(h => h.Position)
            .Take(max)
            .Select(h => new ArchPinSuggestion(h.Target.NodeId, h.Target.Label, h.Reason))
            .ToList();
    }

    private static void Add(Dictionary<string, List<Target>> index, string key, Target target)
    {
        if (!index.TryGetValue(key, out var list)) index[key] = list = new List<Target>();
        if (!list.Any(t => string.Equals(t.NodeId, target.NodeId, StringComparison.OrdinalIgnoreCase))) list.Add(target);
    }
}
