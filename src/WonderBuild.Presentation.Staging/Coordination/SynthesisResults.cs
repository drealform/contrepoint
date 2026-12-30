#nullable enable
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// Puts generated code (or its failure) onto the change nodes, and generates the code for active changes that have none
/// yet. Results can arrive from any thread; nodes are only touched on the UI thread.
/// </summary>
public sealed class SynthesisResults
{
    private readonly TaskStagingSession _session;
    private readonly StagingStatus _status;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action _graphChanged;

    public SynthesisResults(TaskStagingSession session, StagingStatus status, IUiDispatcher dispatcher, Action graphChanged)
    {
        _session = session;
        _status = status;
        _dispatcher = dispatcher;
        _graphChanged = graphChanged;
    }

    public void Apply(MutationCodeResult result)
    {
        if (result == null || string.IsNullOrWhiteSpace(result.TargetId)) return;

        _dispatcher.Invoke(() =>
        {
            var scopedId = ScopedMutationId.Parse(result.TargetId);
            var vertex = _session.ActiveQueue.FirstOrDefault(m =>
                             string.Equals(m.Id, result.TargetId, StringComparison.OrdinalIgnoreCase) || m.ScopedId.Equals(scopedId))
                         ?? _session.Queue.Find(scopedId);
            if (vertex == null) return;

            string code = result.ReplacementCode ?? string.Empty;
            if (!result.Succeeded || (string.IsNullOrWhiteSpace(code) && !vertex.IsDeleteAction))
            {
                Fail(vertex, result.Succeeded ? "Synthesis returned empty replacement code." : result.ErrorMessage ?? "Synthesis failed.");
                _session.NotifyChanged();
                return;
            }

            vertex.ReplacementCode = string.IsNullOrWhiteSpace(code) ? string.Empty : code;
            vertex.ResumeStep = null; // the mark was on a step of the old text
            vertex.IsSynthesizing = false;
            vertex.ErrorMessage = null;
            vertex.ValidationWarning = result.Warning;
            // New code made from the current file (a retry after an error, a regenerate after a conflict) is pending again.
            if (vertex.State is MutationState.Error or MutationState.Conflict) vertex.State = MutationState.Pending;
            if (!string.IsNullOrWhiteSpace(result.SearchAnchor)) vertex.SearchAnchor = result.SearchAnchor.Trim();

            var branch = _session.Alternatives().FirstOrDefault(a => a.MutationVertices.Contains(vertex));
            if (branch != null && branch.MutationVertices.All(m => !m.IsSynthesizing && m.IsLoaded))
            {
                branch.IsLoading = false;
                branch.NotifyLoadedChanged();
            }

            _session.SyncEngine();
            _session.RefreshCompletion();
            _session.NotifyChanged();
        });
    }

    public void MarkError(ScopedMutationId id, string errorMessage) =>
        _dispatcher.Invoke(() =>
        {
            if (_session.Find(id) is { } vertex) Fail(vertex, errorMessage);
        });

    public void SetState(ScopedMutationId id, MutationState state)
    {
        if (_session.Queue.Find(id) is not { } vertex) return;

        _dispatcher.Invoke(() =>
        {
            vertex.State = state;
            _session.RefreshCompletion();
            _session.NotifyChanged();
        });
    }

    /// <summary>Generates the code for the active changes that have none yet, with <paramref name="generate"/>.</summary>
    public Task GenerateMissingAsync(Func<IReadOnlyList<MutationVertex>, string, Task> generate) =>
        GenerateAsync(_session.ActiveQueue.Where(IsMissing).ToList(), "Active Plan Unloaded Mutations", generate);

    /// <summary>
    /// Generates the code again for the active changes whose generation failed (not rejected ones), in one batch with
    /// <paramref name="generate"/>. A delete needs no code and is made ready without a model call. A change the model
    /// fails again keeps its new reason; one it leaves out keeps its old one.
    /// </summary>
    public Task RetryFailedAsync(Func<IReadOnlyList<MutationVertex>, string, Task> generate)
    {
        var failed = _session.ActiveQueue.Where(IsFailed).ToList();
        foreach (var delete in failed.Where(m => m.Action.NeedsNoCode()).ToList())
        {
            Apply(new MutationCodeResult(delete.ScopedId.ToString(), string.Empty, delete.SearchAnchor));
            failed.Remove(delete);
        }
        return GenerateAsync(failed, "Retry failed mutations", generate);
    }

    /// <summary>An active change with no code yet, neither being generated nor failed: "Load All Unloaded" takes it.</summary>
    public static bool IsMissing(MutationVertex m) => !m.IsLoaded && !m.IsSynthesizing && m.State != MutationState.Error;

    /// <summary>An active change whose generation failed, not being generated again nor rejected: "Retry Failed" takes it.</summary>
    public static bool IsFailed(MutationVertex m) => m.State == MutationState.Error && !m.IsSynthesizing && !m.IsRejected;

    private async Task GenerateAsync(List<MutationVertex> changes, string fallbackTitle, Func<IReadOnlyList<MutationVertex>, string, Task> generate)
    {
        if (changes.Count == 0) return;

        _dispatcher.Invoke(() =>
        {
            foreach (var change in changes) change.IsSynthesizing = true;
            _session.RefreshCompletion();
        });

        try
        {
            string title = _session.ChangeSet?.ArchitecturalNotes is { Length: > 0 } notes ? notes : fallbackTitle;
            await generate(changes, title);
        }
        finally
        {
            _dispatcher.Invoke(() =>
            {
                foreach (var change in changes) change.IsSynthesizing = false;
                _session.SyncEngine();
                _session.RefreshCompletion();
                _graphChanged();
                _session.NotifyChanged();
            });
        }
    }

    private void Fail(MutationVertex vertex, string error)
    {
        vertex.IsSynthesizing = false;
        vertex.ErrorMessage = error;
        vertex.ValidationWarning = null;
        vertex.State = MutationState.Error;
        _session.RefreshCompletion();
        _status.Report($"Mutation '{vertex.TargetSymbol}' failed: {error}");
    }
}
