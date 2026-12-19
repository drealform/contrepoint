using System;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Core.Orchestration.Plans;

/// <summary>
/// A planning call's answer together with the run it came from: the history record of the call, the plan id chosen
/// for it up front, the goal as typed and the profile it ran on (the plan's defaults). The large-outline question is
/// asked before the planning call, which sends the same outline; a yes is kept so the plan's tasks do not ask again.
/// </summary>
public sealed record PlanDraftReceived(
    Guid PlanningTaskId,
    Guid PlanId,
    string Goal,
    string? ProfileName,
    string? ReasoningLevel,
    PlanDraftOutcome Outcome,
    bool LargeOutlineConfirmed = false,

    // Set when the call re-planned an existing plan: the answer becomes its revision.
    PlanRevisionRun? Revision = null,

    // How the planner wrote the task prompts; kept on the plan so a re-plan writes them the same way.
    PlanTaskPromptStyle TaskPromptStyle = PlanTaskPromptStyle.Direction);
