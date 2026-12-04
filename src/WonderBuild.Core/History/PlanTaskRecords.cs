using System;

namespace WonderBuild.Core.History;

public static class PlanTaskRecords
{
    /// <summary>The planning call of a Plan prompt: it names its plan but is not one of the plan's tasks.</summary>
    public static bool IsPlanningCall(TaskRecord task) => IsPlanPrompt(task.PromptType);

    /// <inheritdoc cref="IsPlanningCall(TaskRecord)"/>
    public static bool IsPlanningCall(TaskHeaderRecord header) => IsPlanPrompt(header.PromptType);

    private static bool IsPlanPrompt(string? promptType) =>
        string.Equals(promptType, nameof(Llm.PromptType.Plan), StringComparison.OrdinalIgnoreCase);
}
