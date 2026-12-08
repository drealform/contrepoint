namespace WonderBuild.Presentation.Architecture;

/// <summary>
/// Status badge colours of the architecture canvas that no theme accent covers (hex, shared by every front end; drawn
/// through <see cref="ArchThemeColors.ForTheme"/>). Broken uses the theme's danger accent; facts that ask for no action
/// (blast radius, split scope) use its secondary text colour, so amber keeps one meaning.
/// </summary>
public static class ArchStatusColors
{
    /// <summary>
    /// Work in progress: a step whose change is unsaved (filled badge) or uncommitted (outlined badge). Fuchsia: no step
    /// kind, edge, flow or other status uses it, so it reads at a glance.
    /// </summary>
    public const string InProgress = "#E879F9";

    /// <summary>
    /// Out of date: a drifted step, and (as <see cref="ArchEdgeColors.Divergence"/>) a call the map does not show. Amber
    /// means only this on the canvas.
    /// </summary>
    public const string Stale = ArchEdgeColors.Divergence;

    /// <summary>
    /// Waiting in the Staging Area: a step with staged changes ("1 staged"). Lime: far from the teal of the flow's
    /// arrows (<see cref="ArchEdgeColors.Normal"/>), which the theme's success accent used to match.
    /// </summary>
    public const string Staged = "#A3E635";
}
