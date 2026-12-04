using System;
using System.Collections.Generic;
using System.Linq;

using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
namespace WonderBuild.Architecture.Level1;

/// <summary>How the trace reached a step.</summary>
public enum ArchTraceVia
{
    /// <summary>The step the trace starts at.</summary>
    Start,

    /// <summary>A transition of the same flow.</summary>
    Transition,

    /// <summary>The step's code calls (or uses) code another project's step is tied to.</summary>
    Code,

    /// <summary>A hop the flow's map names into another project, followed where the path ends.</summary>
    Hop
}

/// <param name="Depth">How many links from the start (0 for the start).</param>
/// <param name="ViaText">What the link was: a transition's condition, the symbol called, a hop's label (may be empty).</param>
/// <param name="FromCalls">For <see cref="ArchTraceVia.Code"/>: an exact call (the editor's call data), not a type use.</param>
public sealed record ArchTraceEntry(
    string SubsystemId,
    string SubsystemTitle,
    string StepId,
    string StepTitle,
    int Depth,
    ArchTraceVia Via,
    string ViaText,
    bool FromCalls = false);

/// <summary>
/// A process followed from one step across projects (pure, 0 tok): the step's transitions in its flow, the calls its
/// code makes into code another project's step is tied to, and, where a path ends, the hops its flow's map names into
/// other projects. Depth first, so a branch is read to its end before the next; each step once; at most
/// <c>max</c> steps (<see cref="IsTruncated"/> then). Only mapped projects take part: a call into code no step covers
/// leads nowhere.
/// </summary>
public sealed record ArchProcessTrace(IReadOnlyList<ArchTraceEntry> Entries, bool IsTruncated)
{
    public const int DefaultMax = 30;

    /// <summary>The projects the trace passes through, the start's first.</summary>
    public IReadOnlyList<string> SubsystemIds => Entries.Select(e => e.SubsystemId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>True when the trace leaves the start's project.</summary>
    public bool CrossesProjects => SubsystemIds.Count > 1;

    /// <param name="outgoingOf">What a step's code calls or uses (<see cref="ArchStepConnections"/>), or null for none.</param>
    public static ArchProcessTrace Build(
        WorkspaceArchitectureRecord record,
        string subsystemId,
        string stepId,
        Func<ArchSubsystemNode, ArchStepNode, ArchStepConnectionList?> outgoingOf,
        int max = DefaultMax)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(outgoingOf);

        var mapped = record.Subsystems.Where(s => s.Level1Graph != null).ToList();
        var byId = mapped.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var entries = new List<ArchTraceEntry>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool truncated = false;

        ArchStepNode? StepOf(ArchSubsystemNode sub, string? id) =>
            id == null ? null : sub.Level1Graph!.Steps.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

        // A flow entered with no step named starts at a step nothing leads to (its entry), else its first step.
        ArchStepNode? EntryOf(ArchSubsystemNode sub)
        {
            var l1 = sub.Level1Graph!;
            var targets = new HashSet<string>(l1.Edges.Select(e => e.TargetStepId), StringComparer.OrdinalIgnoreCase);
            return l1.Steps.FirstOrDefault(s => !targets.Contains(s.Id)) ?? l1.Steps.FirstOrDefault();
        }

        void Visit(ArchSubsystemNode sub, ArchStepNode step, int depth, ArchTraceVia via, string viaText, bool fromCalls = false)
        {
            if (!visited.Add($"{sub.Id}|{step.Id}")) return;
            if (entries.Count >= max)
            {
                truncated = true;
                return;
            }
            entries.Add(new ArchTraceEntry(sub.Id, sub.Title, step.Id, step.Title, depth, via, viaText, fromCalls));
            var l1 = sub.Level1Graph!;

            var next = l1.Edges.Where(e => string.Equals(e.SourceStepId, step.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var edge in next)
            {
                if (StepOf(sub, edge.TargetStepId) is { } target) Visit(sub, target, depth + 1, ArchTraceVia.Transition, edge.ConditionLabel ?? string.Empty);
            }

            var connections = outgoingOf(sub, step);
            foreach (var call in connections?.Outgoing ?? Array.Empty<ArchStepConnection>())
            {
                if (call.StepId != null) continue;   // a step of this flow: its transitions carry the path
                // A type use names the type ("Engine"), not a member: it lands on the step anchoring the type or one of its members.
                bool typeUse = call.IsTypeUse || !connections!.FromCalls;
                foreach (var other in mapped)
                {
                    if (string.Equals(other.Id, sub.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    string? hit = typeUse
                        ? ArchStalenessEvaluator.MatchStepForTypeUse(other.Level1Graph!.Steps, call.File, call.Symbol)
                        : ArchStalenessEvaluator.MatchStepForCallSite(other.Level1Graph!.Steps, call.File, call.Symbol);
                    if (StepOf(other, hit) is { } target)
                    {
                        Visit(other, target, depth + 1, ArchTraceVia.Code, ArchSymbolUtilities.StripSignatureParameters(call.Symbol), connections!.FromCalls && !call.IsTypeUse);
                        break;
                    }
                }
            }

            // Where the path ends in this flow, its outgoing hops carry it on (as the map draws them, from the flow's end).
            // An error handler's end is not where the process goes on: the hop waits for the path's normal end.
            if (next.Count > 0 || step.Kind == ArchStepKind.ErrorHandler) return;
            foreach (var portal in (l1.Portals ?? Array.Empty<ArchExternalPortal>()).Where(p => !p.IsIncoming))
            {
                if (!byId.TryGetValue(portal.TargetSubsystemId, out var other) || string.Equals(other.Id, sub.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if ((StepOf(other, portal.TargetStepId) ?? EntryOf(other)) is { } target)
                {
                    Visit(other, target, depth + 1, ArchTraceVia.Hop, portal.Label);
                }
            }
        }

        if (byId.TryGetValue(subsystemId, out var start) && StepOf(start, stepId) is { } first)
        {
            Visit(start, first, 0, ArchTraceVia.Start, string.Empty);
        }
        return new ArchProcessTrace(entries, truncated);
    }
}
