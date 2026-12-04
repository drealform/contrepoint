using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Abstractions;

public interface IMutationGraphActionHandler
{
    Task ApplyMutationAsync(ScopedMutationId targetId);
    Task DirectApplyMutationAsync(ScopedMutationId targetId);
    Task DisarmMutationAsync();
    Task DisarmMutationAsync(ScopedMutationId targetId);
    Task MarkDoneMutationAsync(ScopedMutationId targetId);
    void RejectMutation(ScopedMutationId targetId);
    Task RetryMutationAsync(ScopedMutationId targetId);
    /// <summary>The change set is shown for reference only (a saved run): it offers no revision.</summary>
    bool IsReadOnly { get; }

    /// <summary>Asks for the change set again, revised as <paramref name="note"/> says (its root's Revise).</summary>
    void RequestRevision(string note);

    /// <summary>Opens Quick Ask on a change, or on the change set when <paramref name="change"/> is null.</summary>
    void RequestQuickAsk(ScopedMutationId? change);
    Task LoadAlternativeBranchAsync(AlternativeVertex vertex, PlanAlternative alternative);
    Task LoadUnloadedActiveMutationsAsync();
    void ShowHydrationFiles(IReadOnlyList<string> files);

    /// <summary>Opens what the model returned for a node and the tool's changes to it.</summary>
    void ShowRawOutput(ScopedMutationId targetId);

    /// <summary>Bookmarks <paramref name="change"/> or removes its bookmark; does nothing where bookmarks are not kept.</summary>
    void ToggleBookmark(MutationVertex change)
    {
    }

    /// <summary>Opens Inspect (Focus Spotlight) on <paramref name="change"/>.</summary>
    void InspectMutation(MutationVertex change)
    {
    }
}