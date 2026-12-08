using System;
using System.Linq;
using System.Threading;
using WonderBuild.Architecture;

using WonderBuild.Architecture.Level1;
namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// When a Level 1 graph is big enough to need decluttering: <see cref="MinSteps"/> or more steps in two or more flows.
/// Only then does All flows hide the edges between flows and the condition labels until a step they touch is
/// selected. (Flow colours and rooms apply to every multi-flow graph; see <see cref="WonderBuild.Architecture.Level1.ArchRoomTree"/>.)
/// </summary>
internal static class ArchFlowDeclutter
{
    /// <summary>The default of <c>UserSettings.ArchitectureDeclutterMinSteps</c>.</summary>
    public const int DefaultMinSteps = 12;

    /// <summary>The highest the setting goes (Settings > General shows 0 to this).</summary>
    public const int MaxMinSteps = 500;

    private static int _minSteps = DefaultMinSteps;

    /// <summary>
    /// The fewest steps a graph needs before any of this applies; 0 turns it off. Set by the Architecture tab from
    /// <c>UserSettings.ArchitectureDeclutterMinSteps</c> (one value for the whole app, like the setting).
    /// </summary>
    public static int MinSteps
    {
        get => Volatile.Read(ref _minSteps);
        set => Volatile.Write(ref _minSteps, Math.Clamp(value, 0, MaxMinSteps));
    }

    // Distinct from the step kinds' accents (Decision gold, Boundary periwinkle, Error handler coral; the periwinkle sits near this blue, but marks a step kind, not a flow) and readable on the
    // dark canvas.
    internal static readonly string[] Palette =
    {
        "#7AA2F7", "#BB9AF7", "#9ECE6A", "#FF9E64", "#F7768E", "#73DACA", "#E0AF68", "#C0CAF5"
    };

    public static bool IsActive(ArchLevel1Graph? graph) => IsActive(graph, MinSteps);

    /// <summary>Whether <paramref name="graph"/> has at least <paramref name="minSteps"/> steps in two or more flows (0: never).</summary>
    public static bool IsActive(ArchLevel1Graph? graph, int minSteps) =>
        minSteps > 0 && graph != null && graph.Steps.Count >= minSteps && graph.SafeFlows.Count >= 2;

    /// <summary>
    /// The colour of <paramref name="flowId"/> (by its place in the graph's flows); null for a graph of one flow or a
    /// step in no flow. Every multi-flow graph is coloured: its flows are rooms, and doors carry their room's colour.
    /// </summary>
    public static string? ColorOf(ArchLevel1Graph? graph, string? flowId)
    {
        if (flowId == null || graph == null || graph.SafeFlows.Count < 2) return null;
        var flows = graph!.SafeFlows;
        int index = flows.ToList().FindIndex(f => string.Equals(f.Id, flowId, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : Palette[index % Palette.Length];
    }
}
