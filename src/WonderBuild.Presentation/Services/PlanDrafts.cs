using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Plans before they run: turning planning answers into drafts and revisions, saving the user's edits, and reading a
/// plan back. Running an approved plan is <see cref="PlanCoordinator"/>'s job.
/// </summary>
public sealed class PlanDrafts
{
    private readonly IPlanRepository _plans;
    private readonly PlanCoordinator _coordinator;

    public PlanDrafts(IPlanRepository plans, PlanCoordinator coordinator)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>A saved plan; the running plan's live copy when that is the one asked for.</summary>
    public async Task<PlanRecord?> GetAsync(Guid planId, CancellationToken ct = default) =>
        _coordinator.ActivePlan is { } active && active.Id == planId ? active : await _plans.GetPlanAsync(planId, ct);

    /// <summary>Saves a draft (from the planning call, or edited by the user). A draft never runs until approved.</summary>
    public Task SaveAsync(PlanRecord draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.State != PlanState.Draft)
        {
            throw new InvalidOperationException($"Plan {draft.Id} is {draft.State}; only a draft can be saved as one.");
        }

        return _plans.SavePlanAsync(draft with { UpdatedAtUtc = DateTime.UtcNow }, ct);
    }

    /// <summary>
    /// Turns an accepted planning answer into a saved draft of the session. A re-plan's answer becomes the revision of
    /// its plan (decision 19): pinned tasks restored, linked to the plan it revises, which is retired as Corrected.
    /// </summary>
    public async Task<PlanRecord> CreateAsync(PlanDraftReceived received, Guid sessionId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(received);
        if (received.Revision is not { } run)
        {
            var draft = PlanDraftMapper.ToDraft(received, sessionId, DateTime.UtcNow);
            await SaveAsync(draft, ct);
            return draft;
        }

        var previous = await GetAsync(run.PreviousPlanId, ct)
            ?? throw new InvalidOperationException($"Plan {run.PreviousPlanId} to revise was not found.");
        var revision = PlanRevision.Apply(PlanDraftMapper.ToDraft(received, sessionId, DateTime.UtcNow, previous.Id), previous, run);
        if (revision.State != PlanState.Draft)
        {
            throw new InvalidOperationException($"Plan {revision.Id} is {revision.State}; only a draft can be saved as one.");
        }

        revision = revision with { UpdatedAtUtc = DateTime.UtcNow };
        await _coordinator.RetireAsync(previous, revision, ct);
        return revision;
    }
}
