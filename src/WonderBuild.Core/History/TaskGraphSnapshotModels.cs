using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.History;

public sealed record TaskGraphSnapshot(
    // Saved history names it "Plan" (from before "change set"): the JSON key stays, see TaskSnapshotSerializer.
    [property: JsonPropertyName("Plan")] ChangeSet ChangeSet,
    string RawAgentResponse,
    string? SelectedAlternativeId,
    IReadOnlyList<string> ExpandedAlternativeIds,
    bool IsAlternativesHubExpanded,
    IReadOnlyList<MutationOverlay> Mutations,
    IReadOnlyList<ScopedMutationId> ActiveQueue
)
{
    /// <summary>
    /// The task's changes without those of an alternative the user did not choose. A change applied before another
    /// alternative was chosen stays: it is in the file.
    /// </summary>
    public IEnumerable<MutationOverlay> ChosenMutations()
    {
        var queue = new HashSet<ScopedMutationId>(ActiveQueue ?? Array.Empty<ScopedMutationId>());
        return (Mutations ?? Array.Empty<MutationOverlay>()).Where(m =>
            m.State == MutationState.Applied
            || queue.Contains(new ScopedMutationId(m.ScopeId, m.MutationId))
            || string.Equals(m.ScopeId, SelectedAlternativeId, StringComparison.OrdinalIgnoreCase)
            || ChangeSet?.Alternatives?.Any(a => string.Equals(a.Id, m.ScopeId, StringComparison.OrdinalIgnoreCase)) != true);
    }

    // Parameterless constructor for LiteDB BsonMapper & System.Text.Json
    public TaskGraphSnapshot() : this(
        new ChangeSet(
            string.Empty,
            string.Empty,
            false,
            "None",
            Array.Empty<PlanChallenge>(),
            Array.Empty<PlanAlternative>(),
            Array.Empty<MutationTarget>()),
        string.Empty,
        null,
        Array.Empty<string>(),
        true,
        Array.Empty<MutationOverlay>(),
        Array.Empty<ScopedMutationId>())
    {
    }

    /// <summary>What the models produced for this Task and what the tool changed in it; null for older history.</summary>
    public TaskModelOutput? ModelOutput { get; init; }

    /// <summary>
    /// The graph orientation the user picked for this task ("LeftToRight" or "TopDown"); null when the user never
    /// picked one (and in older history), and the view then chooses what fits.
    /// </summary>
    public string? LayoutOrientation { get; init; }

    /// <summary>The change the user bookmarked in this task when no plan was shown; null when none (and in older history).</summary>
    public ScopedMutationId? BookmarkedChange { get; init; }
}

public sealed record MutationOverlay(
    string ScopeId,
    string MutationId,
    MutationState State,
    MutationAction Action,
    string SearchAnchor,
    string? ReplacementCode,
    bool IsRejected,
    string? ErrorMessage
)
{
    // Parameterless constructor for LiteDB BsonMapper & System.Text.Json
    public MutationOverlay() : this(
        string.Empty,
        string.Empty,
        MutationState.Pending,
        MutationAction.ReplaceBlock,
        string.Empty,
        null,
        false,
        null)
    {
    }

    /// <summary>
    /// The user marked the change done instead of applying it: it counts as applied, but the tool never checked the
    /// file, which may hold other code or none. False in history saved before it was recorded.
    /// </summary>
    public bool IsMarkedDone { get; init; }

    /// <summary>
    /// The code the change replaces or deletes, as the editor found it when it located or applied the change (Inspection
    /// Focus's Before/After); null until then, for an insertion, or from an editor or history without it.
    /// </summary>
    public string? ReplacedText { get; init; }

    /// <summary>
    /// The step of a Manual change the user marked to continue from, starting at 1; null when none is marked, for any
    /// other change, and in older history.
    /// </summary>
    public int? ResumeStep { get; init; }
}