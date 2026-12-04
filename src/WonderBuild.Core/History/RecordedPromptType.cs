using System;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

/// <summary>
/// The prompt type a saved task record is shown and journaled as. Builds before Bug ran the task pipeline stored Bug
/// runs as Markdown consultations; those read as <see cref="PromptType.Ask"/> (no data is rewritten).
/// </summary>
/// <remarks>
/// INVARIANT: a Bug record is a task-pipeline run only when it carries <see cref="TaskRecord.RanTaskPipeline"/>, set when
/// the run starts; records saved before that flag existed read it as false.
/// </remarks>
public static class RecordedPromptType
{
    public static PromptType Of(string? storedPromptType, bool ranTaskPipeline)
    {
        var type = PromptTypes.ParseStored(storedPromptType);
        return IsLegacyBugConsultation(type, ranTaskPipeline) ? PromptType.Ask : type;
    }

    public static PromptType Of(TaskRecord task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Of(task.PromptType, task.RanTaskPipeline);
    }

    public static PromptType Of(TaskHeaderRecord header)
    {
        ArgumentNullException.ThrowIfNull(header);
        return Of(header.PromptType, header.RanTaskPipeline);
    }

    /// <summary>A Bug run saved by a build where Bug was a consultation (see the remarks on <see cref="RecordedPromptType"/>).</summary>
    public static bool IsLegacyBugConsultation(PromptType type, bool ranTaskPipeline) =>
        type == PromptType.Bug && !ranTaskPipeline;
}
