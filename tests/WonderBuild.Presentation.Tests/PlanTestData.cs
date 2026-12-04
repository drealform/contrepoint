using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Tests;

/// <summary>Builds <see cref="PlannedTask"/>s and <see cref="PlanRecord"/>s for plan tests; only what a test cares about needs naming.</summary>
internal static class PlanTestData
{
    /// <summary>A task with a fresh id; <paramref name="needs"/> become its DependsOn (null leaves it unset, as a task with no needs).</summary>
    public static PlannedTask Task(int order = 0, string prompt = "prompt", PlanTaskStatus status = PlanTaskStatus.Pending,
        IEnumerable<PlannedTask>? needs = null, Guid? taskRecordId = null, string? title = null, string? challengeLevel = null,
        bool pinned = false, bool holdsForErrors = false) =>
        new(Guid.NewGuid(), order, prompt, null, null, needs?.Select(n => n.Id).ToList(), false, null, null, status, taskRecordId,
            Title: title, ChallengeLevel: challengeLevel, IsPinned: pinned, HoldsForErrors: holdsForErrors);

    /// <summary>A plan with a fresh id over <paramref name="tasks"/>; the session is a fresh one unless given.</summary>
    public static PlanRecord Plan(IReadOnlyList<PlannedTask> tasks, string goal = "Goal", Guid? sessionId = null,
        PlanState state = PlanState.Draft, string? profile = null, string? reasoning = null) =>
        new(Guid.NewGuid(), sessionId ?? Guid.NewGuid(), goal, DateTime.UtcNow, DateTime.UtcNow, profile, reasoning, false, tasks, State: state);
}
