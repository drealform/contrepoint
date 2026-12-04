using System;
using System.Collections.Generic;
using System.Linq;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Architecture;

/// <summary>A step's process followed across projects in the inspector (0 tok).</summary>
internal sealed partial class ArchInspectorBuilder
{
    /// <summary>The most trace entries the section lists; the rest are counted.</summary>
    private const int MaxTraceShown = 15;

    public const string TraceSectionTitle = "Process across projects";

    /// <summary>
    /// "Process across projects": the process from <paramref name="step"/> (<see cref="ArchProcessTrace"/>), listed in
    /// the order it is followed, each entry going to that step. Shown only when the process leaves the step's project;
    /// inside one project the flow itself shows it.
    /// </summary>
    private IReadOnlyList<ArchInspectorSection> TraceSection(WorkspaceArchitectureRecord arch, ArchSubsystemNode parent, ArchStepNode step)
    {
        var trace = ArchProcessTrace.Build(arch, parent.Id, step.Id,
            (sub, s) => _connections.ConnectionsOf(sub, s));
        if (!trace.CrossesProjects) return Array.Empty<ArchInspectorSection>();

        var links = trace.Entries.Take(MaxTraceShown).Select(e =>
        {
            string stepId = e.StepId, subId = e.SubsystemId;
            string indent = new string(' ', Math.Min(e.Depth, 6) * 2);
            string how = e.Via switch
            {
                ArchTraceVia.Start => "start",
                ArchTraceVia.Transition => e.ViaText.Length > 0 ? $"then, if {e.ViaText}" : "then",
                ArchTraceVia.Code => e.FromCalls ? $"calls {e.ViaText}" : $"uses {e.ViaText}",
                _ => e.ViaText.Length > 0 ? $"hands over: {e.ViaText}" : "hands over"
            };
            return new ArchInspectorLink(
                $"{indent}{e.SubsystemTitle} › {e.StepTitle}",
                how,
                new RelayCommand(() => _navigation.NavigateToNode(stepId, subId, activateTab: false)));
        }).ToList();

        int projects = trace.SubsystemIds.Count;
        string note = $"{ArchGraphProjector.Plural(trace.Entries.Count, "step")} in {projects} projects, from transitions, what the code calls " +
                      "or uses in other projects' steps, and the hops a flow names. Only mapped projects take part.";
        int hidden = trace.Entries.Count - links.Count;
        if (hidden > 0) note += $" +{hidden} more.";
        if (trace.IsTruncated) note += $" Cut at {ArchProcessTrace.DefaultMax} steps.";
        return new[] { new ArchInspectorSection(TraceSectionTitle, links, note) };
    }
}
