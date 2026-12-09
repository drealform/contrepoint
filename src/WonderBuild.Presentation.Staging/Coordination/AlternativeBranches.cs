#nullable enable
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// Choosing between a task's alternative plans: the chosen branch becomes the active queue, the others are dimmed.
/// A branch whose code has not been generated yet is generated first.
/// </summary>
public sealed class AlternativeBranches
{
    private readonly TaskStagingSession _session;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action _graphChanged;

    public AlternativeBranches(TaskStagingSession session, IUiDispatcher dispatcher, Action graphChanged)
    {
        _session = session;
        _dispatcher = dispatcher;
        _graphChanged = graphChanged;
    }

    /// <summary>Makes a branch whose code is already there the active one.</summary>
    public void Switch(AlternativeVertex branch)
    {
        ArgumentNullException.ThrowIfNull(branch);

        _dispatcher.Invoke(() =>
        {
            if (NeedsDisarmBeforeSwitch(branch))
            {
                _session.Engine.DisarmImmediately("Switched alternative branch");
            }
            Select(branch, generating: false);
            Activate(branch, generating: false);
            _session.RefreshCompletion();
            _graphChanged();
            _session.NotifyChanged();
        });
    }

    /// <summary>Makes a branch active, generating its code with <paramref name="generate"/> first when needed.</summary>
    public async Task LoadAsync(AlternativeVertex branch, Func<Task> generate)
    {
        ArgumentNullException.ThrowIfNull(branch);
        if (NeedsDisarmBeforeSwitch(branch))
        {
            await _session.Engine.DisarmAsync("Switched alternative branch");
        }

        if (branch.IsLoaded)
        {
            Switch(branch);
            return;
        }

        _dispatcher.Invoke(() =>
        {
            Select(branch, generating: true);
            Activate(branch, generating: true);
        });

        await generate();

        _dispatcher.Invoke(() =>
        {
            foreach (var change in branch.MutationVertices) change.IsSynthesizing = false;
            branch.IsLoading = false;
            branch.NotifyLoadedChanged();
            _session.SyncEngine();
            _session.RefreshCompletion();
            _graphChanged();
            _session.NotifyChanged();
        });
    }

    /// <summary>Selects <paramref name="chosen"/> and marks every branch's nodes active or inactive.</summary>
    private void Select(AlternativeVertex chosen, bool generating)
    {
        if (_session.Graph is not { } graph)
        {
            chosen.IsSelected = true;
            chosen.IsLoading = generating;
            if (!generating) MarkBranch(chosen, isActive: true, stopGenerating: true);
            return;
        }

        foreach (var branch in _session.Alternatives())
        {
            bool isActive = ReferenceEquals(branch, chosen);
            branch.IsSelected = isActive;
            if (!generating) branch.IsLoading = false;
            if (branch.IsSubTreeExpanded) StagingGraphMutationManipulator.ExpandAlternativeSubTree(graph, branch);
            MarkBranch(branch, isActive, stopGenerating: !generating);
        }

        if (generating) chosen.IsLoading = true;
    }

    private static void MarkBranch(AlternativeVertex branch, bool isActive, bool stopGenerating)
    {
        foreach (var vertex in branch.SubTreeVertices)
        {
            if (vertex is FileGroupVertex files) files.IsBranchActive = isActive;
            if (vertex is MutationVertex change)
            {
                change.IsBranchActive = isActive;
                if (stopGenerating) change.IsSynthesizing = false;
            }
        }
    }

    private bool NeedsDisarmBeforeSwitch(AlternativeVertex branch) =>
        _session.Engine.CurrentlyArmedItem is { } armed &&
        !branch.MutationVertices.Any(v => v.ScopedId.Equals(armed.Id));

    private void Activate(AlternativeVertex branch, bool generating)
    {
        foreach (var change in branch.MutationVertices) change.IsSynthesizing = generating;
        _session.Queue.SetActiveQueue(branch.MutationVertices);
        _session.SyncEngine();
    }
}
