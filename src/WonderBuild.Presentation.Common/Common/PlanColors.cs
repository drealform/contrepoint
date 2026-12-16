using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// The Plan feature's colours, named once (docs/plan-feature.md, decision 32): the plan is purple, its tasks indigo, so
/// a task never reads as a second plan root. View models and the Godot shell read these; the WPF shell has the same
/// values as resources in Themes/Colors.xaml (the "Plan" block), which must change together with this file.
/// </summary>
public static class PlanColors
{
    /// <summary>The plan's accent: its root card, its edges in the graph, its band in the task strip, the Plan prompt mode.</summary>
    public const string Accent = "#A855F7";

    /// <summary>A lighter accent for text and rings on dark backgrounds, and for a completed plan's node.</summary>
    public const string AccentSoft = "#C084FC";

    /// <summary>The dark fill behind accent text (badges, the main plan buttons).</summary>
    public const string AccentBackground = "#1E0B33";

    /// <summary>A planned task's accent.</summary>
    public const string TaskAccent = "#818CF8";

    /// <summary>A planned task's card fill.</summary>
    public const string TaskBackground = "#11132A";

    /// <summary>The task number on its accent-coloured badge.</summary>
    public const string TaskNumberText = "#0B0D1F";

    /// <summary>
    /// A task's status text, coloured by what it means: applied green, failed or rejected red, waiting on the user amber,
    /// running in the task accent, pending and cancelled muted. The same values as the shells' AccentSuccess, AccentDanger,
    /// AccentWarning and TextMuted. A stale task (decision 43) is loud: danger red. A task whose run changed no file is
    /// amber, not green: it settled, but the user should check that nothing was the right answer.
    /// </summary>
    public static string StatusText(PlanTaskStatus status, bool holdsPlan, bool isStale = false, bool ranWithoutChanges = false) =>
        holdsPlan || ranWithoutChanges ? "#E5C07B" : isStale ? "#F14C4C" : status switch
    {
        PlanTaskStatus.Applied => "#4EC9B0",
        PlanTaskStatus.Failed or PlanTaskStatus.Rejected => "#F14C4C",
        PlanTaskStatus.Staged or PlanTaskStatus.Completed or PlanTaskStatus.Paused => "#E5C07B",
        PlanTaskStatus.Generating => TaskAccent,
        _ => "#858585"
    };

    /// <summary>
    /// <see cref="StatusText"/> on a light theme. Those colours are made for dark panels: on a light one (the plan task
    /// card's #EEF2FF) amber and green fall under 2:1. The same hue is darkened as a light status chip's text is
    /// (<see cref="StatusChipColors.ForLightTheme"/>), so it reads on the pale panels.
    /// </summary>
    public static string StatusTextOnLight(PlanTaskStatus status, bool holdsPlan, bool isStale = false, bool ranWithoutChanges = false) =>
        StatusChipColors.ForLightTheme(StatusText(status, holdsPlan, isStale, ranWithoutChanges)).Text;
}
