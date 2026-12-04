using WonderBuild.Core.History;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Tests;

/// <summary>Builds <see cref="ChangeSet"/>s for staging tests; only the parts a test cares about need setting.</summary>
internal sealed class PlanBuilder
{
    private string _challengeLevel = "Moderate";
    private string _notes = "Test Notes";
    private readonly List<PlanChallenge> _challenges = new();
    private readonly List<PlanAlternative> _alternatives = new();
    private readonly List<MutationTarget> _directTargets = new();

    /// <summary>A ReplaceBlock target on <paramref name="file"/> whose symbol and anchor follow from <paramref name="name"/>.</summary>
    public static MutationTarget Target(string id, string file, string name, params string[] dependsOn) =>
        new(id, file, $"Block {name}", $"Method{name}", MutationAction.ReplaceBlock, $"anchor{name}",
            DependsOn: dependsOn.Length > 0 ? dependsOn : null);

    /// <summary>Two alternatives: alt1 (recommended, m1 in FileA.cs) and alt2 (m2 in FileB.cs).</summary>
    public static PlanBuilder TwoAlternatives(string alt1Id = "alt1", string alt2Id = "alt2") => new PlanBuilder()
        .WithAlternative(alt1Id, isRecommended: true, Target("m1", "FileA.cs", "A"))
        .WithAlternative(alt2Id, isRecommended: false, Target("m2", "FileB.cs", "B"));

    public PlanBuilder WithChallengeLevel(string level) { _challengeLevel = level; return this; }
    public PlanBuilder WithNotes(string notes) { _notes = notes; return this; }
    public PlanBuilder WithChallenge(string category, string description, string severity) { _challenges.Add(new PlanChallenge(category, description, severity)); return this; }
    public PlanBuilder WithDirectTargets(params MutationTarget[] targets) { _directTargets.AddRange(targets); return this; }

    public PlanBuilder WithAlternative(string id, bool isRecommended, params MutationTarget[] targets)
    {
        _alternatives.Add(new PlanAlternative(id, $"Approach {id}", $"Desc {id}", isRecommended, targets));
        return this;
    }

    public ChangeSet Build() => new(
        ChallengeLevel: _challengeLevel,
        ArchitecturalNotes: _notes,
        HasIncompleteContext: false,
        MissingFilesSummary: string.Empty,
        Challenges: _challenges.ToArray(),
        Alternatives: _alternatives.ToArray(),
        DirectTargets: _directTargets.ToArray());
}

/// <summary>Builds a <see cref="TaskGraphSnapshot"/> of a plan as history would have stored it.</summary>
internal sealed class SnapshotBuilder
{
    private readonly ChangeSet _plan;
    private string? _selectedAlternativeId;
    private readonly List<string> _expandedAlternativeIds = new();
    private readonly List<MutationOverlay> _overlays = new();
    private readonly List<ScopedMutationId> _activeQueue = new();

    public SnapshotBuilder(ChangeSet plan) => _plan = plan;

    public SnapshotBuilder WithSelectedAlternative(string id) { _selectedAlternativeId = id; return this; }
    public SnapshotBuilder WithExpandedAlternatives(params string[] ids) { _expandedAlternativeIds.AddRange(ids); return this; }

    /// <summary>Adds a Pending ReplaceBlock overlay; the id also joins the active queue when <paramref name="queued"/>.</summary>
    public SnapshotBuilder WithMutation(string scopeId, string mutationId, string anchor, string? code, bool queued = false)
    {
        _overlays.Add(new MutationOverlay(scopeId, mutationId, MutationState.Pending, MutationAction.ReplaceBlock, anchor, code, false, null));
        if (queued)
        {
            _activeQueue.Add(new ScopedMutationId(scopeId, mutationId));
        }
        return this;
    }

    public TaskGraphSnapshot Build() => new(
        ChangeSet: _plan,
        RawAgentResponse: "raw response",
        SelectedAlternativeId: _selectedAlternativeId,
        ExpandedAlternativeIds: _expandedAlternativeIds.ToArray(),
        IsAlternativesHubExpanded: _plan.Alternatives.Count > 0,
        Mutations: _overlays.ToArray(),
        ActiveQueue: _activeQueue.ToArray());
}
