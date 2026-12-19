using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// The phase shown next to the prompt bar's working spinner while the model works. A Task or Bug names its pipeline phase
/// (Hydration / Design / Coding); a consultation answers (after its own hydration, in that Ask mode) and a Plan prompt plans.
/// </summary>
public static class PromptPhaseLabels
{
    public const string Hydration = "Hydration";
    public const string Design = "Design";
    public const string Coding = "Coding";
    public const string Answering = "Answering";
    public const string Planning = "Planning";

    public const string Generating = "Generating";

    /// <summary>The generating run's own phase, marked as background, while it fills a session that is not shown.</summary>
    public static string Background(string? phaseLabel) =>
        $"{(string.IsNullOrEmpty(phaseLabel) ? Generating : phaseLabel)} (background)";

    /// <summary>
    /// The label for a run of <paramref name="promptType"/> whose latest composed phase is <paramref name="phaseId"/>
    /// (null before any phase composed). Null for a phase id this does not know, so the caller keeps its current label.
    /// An Ask in <see cref="AskContextMode.OwnHydration"/> hydrates until its answer's call composes.
    /// A Plan hydrates while its discovery call (the few files it reads) composes, then plans.
    /// </summary>
    public static string? For(PromptType promptType, string? phaseId, AskContextMode? askContextMode = null) => promptType switch
    {
        PromptType.Ask when askContextMode == AskContextMode.OwnHydration && phaseId is (null or PipelinePhases.Discovery) => Hydration,
        PromptType.Ask => Answering,
        PromptType.Plan when phaseId == PipelinePhases.Discovery => Hydration, // the plan reads a few key files first
        PromptType.Plan => Planning,
        _ => phaseId switch
        {
            null or PipelinePhases.Discovery => Hydration,
            PipelinePhases.Design or PipelinePhases.DesignPass2 => Design,
            PipelinePhases.Synthesis => Coding,
            _ => null
        }
    };
}
