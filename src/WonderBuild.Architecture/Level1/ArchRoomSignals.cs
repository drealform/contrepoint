using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Core.Ipc;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
namespace WonderBuild.Architecture.Level1;

/// <summary>
/// What lies behind one step (0 tok): the files no step covers that its code reaches through the reference graph
/// (nearest step wins), their method lines, and a fan-out-weighted mass. <see cref="IsSuggested"/> marks the few steps
/// worth a room of their own; <see cref="Hint"/> is the model's reason when it flagged the step.
/// <see cref="Weight"/> is the step's own code: what its anchors point at.
/// </summary>
public sealed record ArchStepRoomSignal(
    string StepId,
    IReadOnlyList<string> Files,
    int Lines,
    double Mass,
    string? Hint,
    bool IsSuggested,
    ArchStepWeight Weight);

/// <summary>
/// A step's own code (0 tok): the files its anchors are in and the method lines of the anchored symbols (a type counts
/// its methods; a method anchored twice, or inside an anchored type, counts once). An anchor whose symbol is not in the
/// outline (or a file anchor) counts its whole file's method lines, or for a file with no method (a script) as far as its
/// outline reaches. <paramref name="MissingFiles"/>: the anchored files the
/// workspace no longer has (moved or deleted); they count no lines.
/// </summary>
public sealed record ArchStepWeight(int Anchors, IReadOnlyList<string> Files, int Lines, IReadOnlyList<string>? MissingFiles = null)
{
    public static ArchStepWeight None { get; } = new(0, Array.Empty<string>(), 0);

    public IReadOnlyList<string> SafeMissingFiles => MissingFiles ?? Array.Empty<string>();

    /// <summary>Every anchored file is gone: the step's code is not where its anchors point (its line count means nothing).</summary>
    public bool IsCodeGone => Anchors > 0 && Files.Count > 0 && SafeMissingFiles.Count == Files.Count;

    /// <summary>Its files are there but nothing in them could be measured (no symbol in their outline): no line count.</summary>
    public bool IsSizeUnknown => Anchors > 0 && Lines == 0 && !IsCodeGone;
}

/// <summary>
/// A group of files no step covers and no step reaches, connected by references among themselves (else one folder):
/// code the map missed, named after its folder and its biggest type. Mapped on demand as a top-level room.
/// </summary>
public sealed record ArchUnmappedArea(string Id, string Title, IReadOnlyList<string> Files, int Lines);

/// <summary>The room signals of one Level 1 map: per step, the unmapped areas, and the plumbing never sent to the model.</summary>
public sealed record ArchRoomSignalsResult(
    IReadOnlyDictionary<string, ArchStepRoomSignal> Steps,
    IReadOnlyList<ArchUnmappedArea> Areas,
    IReadOnlyList<string> Plumbing,
    IReadOnlyDictionary<string, ArchStepWeight>? RoomWeights = null)
{
    /// <summary>A room's own code (its steps and its inner rooms' steps, each method once), by the room's flow id.</summary>
    public ArchStepWeight RoomWeight(string? flowId) =>
        flowId != null && RoomWeights != null && RoomWeights.TryGetValue(flowId, out var w) ? w : ArchStepWeight.None;

    public static ArchRoomSignalsResult Empty { get; } = new(
        new Dictionary<string, ArchStepRoomSignal>(StringComparer.OrdinalIgnoreCase), Array.Empty<ArchUnmappedArea>(), Array.Empty<string>());

    public ArchStepRoomSignal? For(string? stepId) => stepId != null && Steps.TryGetValue(stepId, out var s) ? s : null;
}

/// <summary>
/// Room suggestions and the unmapped code of a mapped project, from its file reference graph (<see cref="ArchFileReferenceGraph"/>):
/// <list type="bullet">
/// <item>Each step owns the uncovered files its anchored files reach, breadth first (nearest step wins, then step
/// order). Plumbing (files with no method, or used by 3+ files and using none) counts no lines and leads nowhere.</item>
/// <item>A step is suggested when the model flagged it (<see cref="ArchStepNode.RoomHint"/>), or when the map has at
/// least the Big Map Threshold's steps and the step's mass is at least <see cref="MinRoomLines"/> lines and twice the
/// median step's. At most <see cref="MaxSuggestionsPerRoom"/> per room, flagged first, then by mass; never a step that
/// already has a room, nor one in a room at <see cref="MaxRoomDepth"/>.</item>
/// <item>Uncovered behavior files no step reaches are grouped into areas, without what Map the rest leaves out
/// (<see cref="ArchRestFiles.Filter"/>); plumbing is listed apart.</item>
/// </list>
/// </summary>
public static class ArchRoomSignals
{
    public const int MinRoomLines = 200;
    public const int MaxSuggestionsPerRoom = 3;

    /// <summary>The deepest a room may be (lobby 0 → room 1 → room 2); a step in a room this deep gets no room.</summary>
    public const int MaxRoomDepth = 2;

    /// <summary>Areas smaller than this many method lines are left out (stray helpers, not missed behavior).</summary>
    public const int MinAreaLines = 40;

    /// <summary>A file used by 3+ files and using none is plumbing only below this many method lines.</summary>
    public const int MaxPlumbingLines = 80;

    public static ArchRoomSignalsResult Compute(
        ArchLevel1Graph graph,
        IReadOnlyList<(string RelPath, FileSymbolOutline Outline)> projectFiles,
        int bigMapMinSteps) =>
        Compute(graph, ArchRoomProjectIndex.From(projectFiles), bigMapMinSteps);

    /// <summary>
    /// The signals over a prebuilt <see cref="ArchRoomProjectIndex"/>: the index depends only on the project's files, so
    /// a caller keeps it across edits of the map and only this (cheap) walk runs again.
    /// </summary>
    public static ArchRoomSignalsResult Compute(ArchLevel1Graph graph, ArchRoomProjectIndex index, int bigMapMinSteps)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(index);
        var references = index.References;
        var outlines = index.Outlines;
        var lines = index.Lines;
        // Used by many and using nothing counts as plumbing only when small: a large self-contained module (a parser,
        // a retry engine) is real behavior even when it needs nothing else of the project.
        bool IsPlumbing(string file) =>
            lines.GetValueOrDefault(file) == 0 ||
            (references.InDegree(file) >= 3 && references.OutDegree(file) == 0 && lines.GetValueOrDefault(file) < MaxPlumbingLines);

        var covered = new HashSet<string>(
            graph.Steps.SelectMany(s => s.SafeAnchors).Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath)),
            StringComparer.OrdinalIgnoreCase);

        // Breadth first from every step's anchored files at once: a file goes to the first step that reaches it. Its hop
        // count orders a step's files nearest first, so a room call that runs out of budget drops the farthest.
        var owner = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hopOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int hop = 0;
        var frontier = new List<(string File, string Step)>();
        foreach (var step in graph.Steps)
        {
            foreach (var file in step.SafeAnchors.Select(a => ArchSymbolUtilities.NormalizeRelativePath(a.RelativeFilePath)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (outlines.ContainsKey(file)) frontier.Add((file, step.Id));
            }
        }
        while (frontier.Count > 0)
        {
            var next = new List<(string File, string Step)>();
            foreach (var (file, step) in frontier)
            {
                foreach (var target in references.TargetsOf(file).Keys)
                {
                    if (covered.Contains(target) || owner.ContainsKey(target) || !outlines.ContainsKey(target)) continue;
                    owner[target] = step;
                    hopOf[target] = hop + 1;
                    // Plumbing is reached but leads nowhere.
                    if (!IsPlumbing(target)) next.Add((target, step));
                }
            }
            frontier = next;
            hop++;
        }

        double Mass(string file) => IsPlumbing(file) ? 0 : lines.GetValueOrDefault(file) * (1 + Math.Min(references.OutDegree(file), 10) / 10.0);
        var rooms = ArchRoomTree.From(graph);
        var withRoom = new HashSet<string>(graph.SafeFlows.Select(f => f.ParentStepId).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        // A derived door is a room too: the step that hands over to another room already leads somewhere.
        foreach (var room in rooms?.Rooms ?? Array.Empty<ArchRoom>())
        {
            if (room.ParentStepId != null) withRoom.Add(room.ParentStepId);
        }

        var raw = graph.Steps.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Select(step =>
        {
            var files = owner.Where(kv => string.Equals(kv.Value, step.Id, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key)
                .OrderBy(f => hopOf[f]).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            // Plumbing it reaches is not code behind it: it is neither counted nor sent to a room call.
            var behavior = files.Where(f => !IsPlumbing(f)).ToList();
            return (Step: step, Files: behavior, Lines: behavior.Sum(f => lines.GetValueOrDefault(f)), Mass: behavior.Sum(Mass));
        }).ToList();

        var masses = raw.Select(r => r.Mass).OrderBy(m => m).ToList();
        double median = masses.Count == 0 ? 0 : masses[masses.Count / 2];
        bool bigMap = bigMapMinSteps > 0 && graph.Steps.Count >= bigMapMinSteps;
        // A step with no anchors has no code to map a room from (Expand into a room needs one): never suggested.
        bool Eligible(ArchStepNode step) =>
            step.SafeAnchors.Count > 0 && !withRoom.Contains(step.Id) && (rooms?.RoomOfStep(step.Id)?.Depth ?? 0) < MaxRoomDepth;

        var suggested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in raw
                     .Where(r => Eligible(r.Step) &&
                                 (r.Step.RoomHint != null || (bigMap && r.Lines >= MinRoomLines && r.Mass >= 2 * median)))
                     .GroupBy(r => rooms?.RoomOfStep(r.Step.Id)?.FlowId ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var pick in group.OrderByDescending(r => r.Step.RoomHint != null).ThenByDescending(r => r.Mass).Take(MaxSuggestionsPerRoom))
            {
                suggested.Add(pick.Step.Id);
            }
        }

        var steps = raw.ToDictionary(
            r => r.Step.Id,
            r => new ArchStepRoomSignal(r.Step.Id, r.Files, r.Lines, Math.Round(r.Mass, 1), r.Step.RoomHint, suggested.Contains(r.Step.Id),
                WeightOf(r.Step, outlines, lines)),
            StringComparer.OrdinalIgnoreCase);

        // What no step covers or reaches: behavior files grouped into areas, plumbing apart.
        // Areas follow Map the rest's rule (ArchRestFiles.Filter): no file that never holds a step (Migrations, generated,
        // interface-only), and no file an earlier call found no step in until its outline changes.
        var unreached = ArchRestFiles.Filter(
                outlines.Keys.Where(f => !covered.Contains(f) && !owner.ContainsKey(f)),
                graph.NoStepFiles,
                f => outlines.TryGetValue(f, out var o) ? o : null)
            .ToList();
        var plumbing = outlines.Keys.Where(f => !covered.Contains(f) && IsPlumbing(f)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var areas = Areas(unreached.Where(f => !IsPlumbing(f)).ToList(), references, outlines, lines);

        // Each room's own code: its steps' anchors and its inner rooms', together, so a method anchored by two of its
        // steps (or inside a type another step anchors) counts once.
        var roomWeights = new Dictionary<string, ArchStepWeight>(StringComparer.OrdinalIgnoreCase);
        foreach (var room in rooms?.Rooms ?? Array.Empty<ArchRoom>())
        {
            var inside = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { room.FlowId };
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var r in rooms!.Rooms)
                {
                    if (r.ParentFlowId != null && inside.Contains(r.ParentFlowId) && inside.Add(r.FlowId)) grew = true;
                }
            }
            var roomAnchors = graph.Steps
                .Where(s => rooms!.RoomOfStep(s.Id) is { } of && inside.Contains(of.FlowId))
                .SelectMany(s => s.SafeAnchors)
                .ToList();
            roomWeights[room.FlowId] = WeightOf(roomAnchors, outlines, lines);
        }
        return new ArchRoomSignalsResult(steps, areas, plumbing, roomWeights);
    }

    /// <summary>
    /// Behavior files grouped by references among themselves (either direction); a file alone joins the other lone
    /// files of its folder. Named after the folder and the group's biggest type; ordered by size, largest first.
    /// </summary>
    private static IReadOnlyList<ArchUnmappedArea> Areas(
        IReadOnlyList<string> files,
        ArchFileReferenceGraph references,
        IReadOnlyDictionary<string, FileSymbolOutline> outlines,
        IReadOnlyDictionary<string, int> lines)
    {
        var set = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        var neighbors = files.ToDictionary(f => f, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            foreach (var target in references.TargetsOf(file).Keys.Where(set.Contains))
            {
                neighbors[file].Add(target);
                neighbors[target].Add(file);
            }
        }

        var groups = new List<List<string>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(file)) continue;
            var group = new List<string> { file };
            for (int i = 0; i < group.Count; i++)
            {
                foreach (var n in neighbors[group[i]]) if (seen.Add(n)) group.Add(n);
            }
            groups.Add(group);
        }

        // Lone files of one folder make one area.
        var merged = groups.Where(g => g.Count > 1).ToList();
        foreach (var byFolder in groups.Where(g => g.Count == 1).GroupBy(g => FolderOf(g[0]), StringComparer.OrdinalIgnoreCase))
        {
            merged.Add(byFolder.SelectMany(g => g).ToList());
        }

        return merged
            .Select(g => (Files: g.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(), Lines: g.Sum(f => lines.GetValueOrDefault(f))))
            .Where(g => g.Lines >= MinAreaLines)
            .OrderByDescending(g => g.Lines)
            .ThenBy(g => g.Files[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => new ArchUnmappedArea($"area:{g.Files[0]}", AreaTitle(g.Files, outlines, lines), g.Files, g.Lines))
            .ToList();
    }

    private static string AreaTitle(IReadOnlyList<string> files, IReadOnlyDictionary<string, FileSymbolOutline> outlines, IReadOnlyDictionary<string, int> lines)
    {
        string folder = files.Select(FolderOf).GroupBy(f => f, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First().Key;
        string leaf = folder.Length == 0 ? "(root)" : folder[(folder.LastIndexOf('/') + 1)..];
        var biggest = files.OrderByDescending(f => lines.GetValueOrDefault(f)).First();
        string? type = ArchSymbolUtilities.EnumerateTopLevelTypes(outlines[biggest].Symbols).FirstOrDefault()?.Name;
        type = type == null ? null : ArchSymbolUtilities.StripSignatureParameters(type);
        return type == null || string.Equals(type, leaf, StringComparison.OrdinalIgnoreCase) ? leaf : $"{leaf} · {type}";
    }

    private static string FolderOf(string file)
    {
        int slash = file.LastIndexOf('/');
        return slash > 0 ? file[..slash] : string.Empty;
    }

    /// <summary>The step's own code: see <see cref="ArchStepWeight"/>.</summary>
    public static ArchStepWeight WeightOf(
        ArchStepNode step,
        IReadOnlyDictionary<string, FileSymbolOutline> outlines,
        IReadOnlyDictionary<string, int> lines)
    {
        ArgumentNullException.ThrowIfNull(step);
        return WeightOf(step.SafeAnchors, outlines, lines);
    }

    /// <summary>The code of a set of anchors (a step's, or every step's of a room), each method counted once.</summary>
    public static ArchStepWeight WeightOf(
        IReadOnlyList<ArchAnchor> anchors,
        IReadOnlyDictionary<string, FileSymbolOutline> outlines,
        IReadOnlyDictionary<string, int> lines)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        if (anchors.Count == 0) return ArchStepWeight.None;

        var files = new List<string>();
        var wholeFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // By reference: two overloads with the same name and lines are still two methods.
        var methods = new HashSet<OutlineSymbol>(ReferenceEqualityComparer.Instance);
        var plain = new HashSet<OutlineSymbol>(ReferenceEqualityComparer.Instance);
        foreach (var anchor in anchors)
        {
            string file = ArchSymbolUtilities.NormalizeRelativePath(anchor.RelativeFilePath);
            if (file.Length == 0) continue;
            if (!files.Contains(file, StringComparer.OrdinalIgnoreCase)) files.Add(file);
            if (!outlines.TryGetValue(file, out var outline)) continue;
            var symbols = string.IsNullOrWhiteSpace(anchor.SymbolPath)
                ? Array.Empty<OutlineSymbol>()
                : ArchSymbolUtilities.ResolveAnchorSymbols(outline, anchor.SymbolPath);
            if (symbols.Count == 0)
            {
                wholeFiles.Add(file);
                continue;
            }
            foreach (var symbol in symbols)
            {
                // A symbol with no method in it (an enum, a record with only properties) counts its own lines.
                if (ContainsMethod(symbol)) CollectMethods(symbol, methods);
                else plain.Add(symbol);
            }
        }

        // A file with no method (a script of top-level code) counts as far as its outline reaches.
        int total = wholeFiles.Sum(f => lines.GetValueOrDefault(f) is > 0 and var methodLines ? methodLines : OutlineReach(outlines[f].Symbols));
        foreach (var file in files.Where(f => !wholeFiles.Contains(f) && outlines.ContainsKey(f)))
        {
            total += SpansIn(outlines[file].Symbols, methods, plain);
        }
        var missing = files.Where(f => !outlines.ContainsKey(f)).ToList();
        return new ArchStepWeight(anchors.Count, files, total, missing.Count > 0 ? missing : null);
    }

    /// <summary>The last line any symbol of a file reaches: the size of a script with no method (0 for no symbol).</summary>
    private static int OutlineReach(IReadOnlyList<OutlineSymbol>? symbols) =>
        (symbols ?? Array.Empty<OutlineSymbol>()).Select(s => Math.Max(s.EndLine, OutlineReach(s.Children))).DefaultIfEmpty(0).Max();

    private static void CollectMethods(OutlineSymbol symbol, HashSet<OutlineSymbol> into)
    {
        int span = Math.Max(1, symbol.EndLine - symbol.StartLine + 1);
        if (ArchSymbolUtilities.IsMethodKind(symbol.Kind) || IsCallableBinding(symbol, span))
        {
            into.Add(symbol);
            return;
        }
        foreach (var child in symbol.Children ?? Array.Empty<OutlineSymbol>()) CollectMethods(child, into);
    }

    private static bool ContainsMethod(OutlineSymbol symbol)
    {
        var probe = new HashSet<OutlineSymbol>(ReferenceEqualityComparer.Instance);
        CollectMethods(symbol, probe);
        return probe.Count > 0;
    }

    /// <summary>The lines of the picked symbols of one file: methods by their span, a plain symbol by its own span.</summary>
    private static int SpansIn(IReadOnlyList<OutlineSymbol>? symbols, HashSet<OutlineSymbol> methods, HashSet<OutlineSymbol> plain)
    {
        int total = 0;
        foreach (var symbol in symbols ?? Array.Empty<OutlineSymbol>())
        {
            if (methods.Contains(symbol) || plain.Contains(symbol)) total += Math.Max(1, symbol.EndLine - symbol.StartLine + 1);
            else total += SpansIn(symbol.Children, methods, plain);
        }
        return total;
    }

    /// <summary>Lines of the file's methods (functions, constructors), looking through types and namespaces.</summary>
    internal static int MethodLines(IReadOnlyList<OutlineSymbol>? symbols)
    {
        int total = 0;
        foreach (var symbol in symbols ?? Array.Empty<OutlineSymbol>())
        {
            int span = Math.Max(1, symbol.EndLine - symbol.StartLine + 1);
            if (ArchSymbolUtilities.IsMethodKind(symbol.Kind) || IsCallableBinding(symbol, span)) total += span;
            else if (symbol.Children is { Count: > 0 } children) total += MethodLines(children);
        }
        return total;
    }

    /// <summary>
    /// A multi-line constant or variable: in JS/TS an arrow function or a React component (<c>export const Handler =
    /// () =&gt; { … }</c>) is outlined this way, so it counts as code. A long literal (a config object) counts too; that
    /// overcount is cheaper than losing every function of a function-first project.
    /// </summary>
    private static bool IsCallableBinding(OutlineSymbol symbol, int span) =>
        span >= MinCallableBindingLines && symbol.Kind.ToLowerInvariant() is "constant" or "variable";

    /// <summary>The fewest lines a constant or variable needs to count as code (a one-line value never does).</summary>
    public const int MinCallableBindingLines = 3;
}

/// <summary>
/// The project-wide inputs of <see cref="ArchRoomSignals"/>: the file reference graph, each file's outline and its method
/// lines. Built from the project's files only (no map), so it is reused while the map is edited.
/// </summary>
public sealed class ArchRoomProjectIndex
{
    private ArchRoomProjectIndex(
        ArchFileReferenceGraph references,
        IReadOnlyDictionary<string, FileSymbolOutline> outlines,
        IReadOnlyDictionary<string, int> lines)
    {
        References = references;
        Outlines = outlines;
        Lines = lines;
    }

    public ArchFileReferenceGraph References { get; }
    public IReadOnlyDictionary<string, FileSymbolOutline> Outlines { get; }
    public IReadOnlyDictionary<string, int> Lines { get; }

    public static ArchRoomProjectIndex From(IReadOnlyList<(string RelPath, FileSymbolOutline Outline)> projectFiles)
    {
        ArgumentNullException.ThrowIfNull(projectFiles);
        var outlines = projectFiles.GroupBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Outline, StringComparer.OrdinalIgnoreCase);
        var lines = outlines.ToDictionary(kv => kv.Key, kv => ArchRoomSignals.MethodLines(kv.Value.Symbols), StringComparer.OrdinalIgnoreCase);
        return new ArchRoomProjectIndex(ArchFileReferenceGraph.From(projectFiles), outlines, lines);
    }
}
