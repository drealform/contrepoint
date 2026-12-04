using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level1;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// The inspector's Level 2 sections for a step (0 tok): "Calls" / "Called by" from the editor's call data when the
/// flow has it, else "Uses" / "Used by" from type references (<see cref="ArchStepConnections"/>). Each entry opens the
/// code; its detail names the step that owns the other end. The type index is rebuilt only when the symbol map changes.
/// </summary>
internal sealed class ArchStepConnectionsBuilder
{
    private const int MaxShown = 12;

    private readonly ArchRecordStore _store;
    private readonly IArchNodeActions _actions;
    private readonly Func<string, IReadOnlyList<ArchSymbolCallEdge>?> _exactEdgesOf;
    private WorkspaceSymbolMapPayload? _indexedMap;
    private Dictionary<string, FileSymbolOutline> _outlines = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, string> _uniqueTypes = new Dictionary<string, string>();

    // Per subsystem: the uncovered files its steps reach (CalledUncovered), for the flow, map and call data it was built from.
    private readonly Dictionary<string, (ArchLevel1Graph Graph, WorkspaceSymbolMapPayload? Map, IReadOnlyList<ArchSymbolCallEdge>? Exact, Dictionary<string, string> Reached)> _reachedCache =
        new(StringComparer.OrdinalIgnoreCase);

    public ArchStepConnectionsBuilder(ArchRecordStore store, IArchNodeActions actions, Func<string, IReadOnlyList<ArchSymbolCallEdge>?> exactEdgesOf)
    {
        _store = store;
        _actions = actions;
        _exactEdgesOf = exactEdgesOf;
    }

    public IReadOnlyList<ArchInspectorSection> Build(ArchSubsystemNode parent, ArchStepNode step)
    {
        if (parent.Level1Graph is not { } l1 || step.SafeAnchors.Count == 0) return Array.Empty<ArchInspectorSection>();
        EnsureIndex();

        var list = ArchStepConnections.For(l1, step.Id, _outlines, _uniqueTypes, _exactEdgesOf(parent.Id));
        var sections = new List<ArchInspectorSection>(2);
        string note = list.FromCalls
            ? "From the editor's call data."
            : "Types the anchored code uses. Connect the editor for exact calls.";
        // Call data still lists the code no step covers by type use (it only reaches this flow's anchors): show it apart.
        var calls = list.Outgoing.Where(c => !c.IsTypeUse).ToList();
        var typeUses = list.Outgoing.Where(c => c.IsTypeUse).ToList();
        if (calls.Count > 0) sections.Add(Section(list.FromCalls ? "Calls" : "Uses", calls, note));
        // Type uses are not calls: with no calls above them they get the type note, not the call-data one.
        if (typeUses.Count > 0) sections.Add(Section("Uses", typeUses, sections.Count == 0 ? (list.FromCalls ? "Types the anchored code uses." : note) : null));
        if (list.Incoming.Count > 0) sections.Add(Section(list.FromCalls ? "Called by" : "Used by", list.Incoming, sections.Count == 0 ? note : null));
        return sections;
    }

    /// <summary>
    /// What the step's code calls and what calls it, as the inspector shows it (call data when the flow has it, else
    /// type references); null for a step with no code (no anchors) or a project without a flow.
    /// </summary>
    public ArchStepConnectionList? ConnectionsOf(ArchSubsystemNode parent, ArchStepNode step)
    {
        if (parent.Level1Graph is not { } l1 || step.SafeAnchors.Count == 0) return null;
        EnsureIndex();
        return ArchStepConnections.For(l1, step.Id, _outlines, _uniqueTypes, _exactEdgesOf(parent.Id));
    }

    /// <summary>
    /// Where <paramref name="sourceStepId"/>'s code calls <paramref name="targetStepId"/>'s, from the editor's call data;
    /// null when the flow has no call data yet (only type references), empty when it has some but none for this pair.
    /// </summary>
    public IReadOnlyList<ArchStepConnection>? CallSites(ArchSubsystemNode parent, string sourceStepId, string targetStepId)
    {
        if (parent.Level1Graph is not { } l1) return null;
        EnsureIndex();
        var list = ArchStepConnections.For(l1, targetStepId, _outlines, _uniqueTypes, _exactEdgesOf(parent.Id));
        if (!list.FromCalls) return null;
        return list.Incoming.Where(c => string.Equals(c.StepId, sourceStepId, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Which of <paramref name="files"/> (files of <paramref name="parent"/> no step covers) the mapped steps' code calls
    /// or uses, each with the first step that does (in step order): uncovered code the flow depends on, as opposed to
    /// records and wiring nothing mapped reaches. Empty without a flow.
    /// </summary>
    public IReadOnlyDictionary<string, string> CalledUncovered(ArchSubsystemNode parent, IReadOnlyCollection<string> files)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parent.Level1Graph is not { } l1 || files.Count == 0) return result;
        EnsureIndex();
        var exact = _exactEdgesOf(parent.Id);

        // Every step's connections cost a pass over the flow's call data each: the shell and the inspector ask on every
        // redraw, so the reached files are kept until the flow, the symbol map or the call data changes.
        if (!_reachedCache.TryGetValue(parent.Id, out var cached) ||
            !ReferenceEquals(cached.Graph, l1) || !ReferenceEquals(cached.Map, _indexedMap) || !ReferenceEquals(cached.Exact, exact))
        {
            var reached = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var step in l1.Steps)
            {
                if (step.SafeAnchors.Count == 0) continue;
                foreach (var c in ArchStepConnections.For(l1, step.Id, _outlines, _uniqueTypes, exact).Outgoing)
                {
                    if (c.StepId == null) reached.TryAdd(c.File, step.Title);
                }
            }
            cached = (l1, _indexedMap, exact, reached);
            _reachedCache[parent.Id] = cached;
        }

        foreach (string file in files)
        {
            if (cached.Reached.TryGetValue(file, out var title)) result.TryAdd(file, title);
        }
        return result;
    }

    /// <summary>The file declaring the top-level type <paramref name="typeName"/> when exactly one file does; else null.</summary>
    public string? FileOfType(string typeName)
    {
        EnsureIndex();
        return _uniqueTypes.TryGetValue(ArchSymbolUtilities.StripSignatureParameters(typeName), out var file) ? file : null;
    }

    private ArchInspectorSection Section(string title, IReadOnlyList<ArchStepConnection> connections, string? note)
    {
        var links = connections.Take(MaxShown).Select(c =>
        {
            string file = c.File, symbol = c.Symbol;
            string where = c.Line > 0 ? $"{Path.GetFileName(file)}:{c.Line}" : Path.GetFileName(file);
            string owner = c.StepTitle ?? "not in this flow";
            return new ArchInspectorLink(
                ArchSymbolUtilities.StripSignatureParameters(symbol),
                $"{owner} · {where}",
                new AsyncRelayCommand(() => _actions.LocateAnchorAsync(file, symbol)));
        }).ToList();
        if (connections.Count > MaxShown) note = $"{(note == null ? string.Empty : note + " ")}+{connections.Count - MaxShown} more.";
        return new ArchInspectorSection(title, links, note);
    }

    /// <summary>Drops the outline index and the reached files: they belong to the previous workspace's map and flows.</summary>
    public void ForgetWorkspace()
    {
        _reachedCache.Clear();
        _indexedMap = null;
        _outlines = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
        _uniqueTypes = new Dictionary<string, string>();
    }

    /// <summary>The index or the reached-files cache holds <paramref name="map"/> (test hook).</summary>
    internal bool Holds(WorkspaceSymbolMapPayload map) =>
        ReferenceEquals(_indexedMap, map) || _reachedCache.Values.Any(e => ReferenceEquals(e.Map, map));

    private void EnsureIndex()
    {
        var map = _store.SymbolMap;
        if (ReferenceEquals(map, _indexedMap)) return;
        _indexedMap = map;
        _outlines = new Dictionary<string, FileSymbolOutline>(StringComparer.OrdinalIgnoreCase);
        if (map != null)
        {
            var roots = WorkspaceSymbolFormatter.NormalizeRoots(map.WorkspaceRoot, map.WorkspaceRoots);
            foreach (var outline in map.Outlines)
            {
                string rel = ArchSymbolUtilities.NormalizeRelativePath(outline.FilePath, roots);
                if (rel.Length > 0) _outlines[rel] = outline;
            }
        }
        _uniqueTypes = ArchStepConnections.IndexUniqueTypes(_outlines);
    }
}
