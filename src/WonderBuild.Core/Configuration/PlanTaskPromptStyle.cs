using System;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// How Plan mode writes each task's prompt (the prompt bar's "Tasks:" choice in Plan mode; kept on the plan, so a
/// re-plan writes its tasks the same way). Stored by name: in the settings (<see cref="UserSettings.LastPlanTaskPromptStyle"/>)
/// and on the plan (<c>PlanRecord.TaskPromptStyle</c>).
/// </summary>
public enum PlanTaskPromptStyle
{
    /// <summary>The step's goal and the design choices that matter; the task finds and reads its files itself (plan.rules.direction).</summary>
    Direction,

    /// <summary>Self-contained prompts naming the types, members and files each task relies on (plan.rules.exact).</summary>
    Exact
}

public static class PlanTaskPromptStyles
{
    /// <summary>The style a stored name gives; null when there is none or it is not a style (a plan from before the choice existed).</summary>
    public static PlanTaskPromptStyle? TryParse(string? stored) =>
        !string.IsNullOrWhiteSpace(stored)
        && !int.TryParse(stored, out _)
        && Enum.TryParse<PlanTaskPromptStyle>(stored.Trim(), ignoreCase: true, out var style)
        && Enum.IsDefined(style)
            ? style
            : null;

    /// <summary>The style a stored name gives, else <see cref="PlanTaskPromptStyle.Direction"/> (the default).</summary>
    public static PlanTaskPromptStyle ParseOrDefault(string? stored) => TryParse(stored) ?? PlanTaskPromptStyle.Direction;
}
