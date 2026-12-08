using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Coordination;

/// <summary>
/// The actions of a change set shown for reference (a settled plan task's saved run): none of them may touch the live
/// queue, the editor or the model, so every action does nothing. Only a bookmark may be set, which the plan keeps.
/// </summary>
internal sealed class ReadOnlyGraphActions : IMutationGraphActionHandler
{
    public static readonly ReadOnlyGraphActions Instance = new(null);

    private readonly Action<MutationVertex>? _toggleBookmark;
    private readonly Action<MutationVertex>? _inspectMutation;

    /// <param name="toggleBookmark">Bookmarks a change of this change set; null where no bookmark is kept.</param>
    /// <param name="inspectMutation">Opens Inspect on a change of this change set; null when not supported.</param>
    public ReadOnlyGraphActions(Action<MutationVertex>? toggleBookmark, Action<MutationVertex>? inspectMutation = null)
    {
        _toggleBookmark = toggleBookmark;
        _inspectMutation = inspectMutation;
    }

    public void ToggleBookmark(MutationVertex change) => _toggleBookmark?.Invoke(change);

    public void InspectMutation(MutationVertex change) => _inspectMutation?.Invoke(change);

    public Task ApplyMutationAsync(ScopedMutationId targetId) => Task.CompletedTask;
    public Task DirectApplyMutationAsync(ScopedMutationId targetId) => Task.CompletedTask;
    public Task DisarmMutationAsync() => Task.CompletedTask;
    public Task DisarmMutationAsync(ScopedMutationId targetId) => Task.CompletedTask;
    public Task MarkDoneMutationAsync(ScopedMutationId targetId) => Task.CompletedTask;
    public void RejectMutation(ScopedMutationId targetId) { }
    public Task RetryMutationAsync(ScopedMutationId targetId) => Task.CompletedTask;
    public bool IsReadOnly => true;
    public void RequestRevision(string note) { }
    public void RequestRegenerate(bool withoutEarlierChanges) { }
    public void RequestQuickAsk(ScopedMutationId? change) { }
    public Task LoadAlternativeBranchAsync(AlternativeVertex vertex, PlanAlternative alternative) => Task.CompletedTask;
    public Task LoadUnloadedActiveMutationsAsync() => Task.CompletedTask;
    public Task RetryFailedMutationsAsync() => Task.CompletedTask;
    public void ShowHydrationFiles(IReadOnlyList<string> files) { }
    public void ShowRawOutput(ScopedMutationId targetId) { }
}
