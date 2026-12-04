using System;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Services;

/// <summary>Where planning answers come from, and how a re-plan is asked for. <see cref="PromptPipelineCoordinator"/> implements it.</summary>
public interface IPlanDraftSource
{
    /// <summary>A Plan prompt's planning call answered (accepted or rejected).</summary>
    event Action<PlanDraftReceived>? PlanDrafted;

    /// <summary>Runs a re-plan; false when another task is running. Its answer arrives through <see cref="PlanDrafted"/>.</summary>
    Task<bool> RunRevisionAsync(PlanRevisionRun run);
}
