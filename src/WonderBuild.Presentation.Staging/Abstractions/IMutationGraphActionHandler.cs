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

    /// <summary>Arms the change set's next change to apply, without Inspection Focus (its root's Arm next).</summary>
    Task ArmNextAsync() => Task.CompletedTask;

    /// <summary>Puts <paramref name="text"/> on the clipboard (a card's Copy all).</summary>
    Task CopyTextAsync(string text) => Task.CompletedTask;
    /// <summary>The change set is shown for reference only (a saved run): it offers no revision.</summary>
    bool IsReadOnly { get; }

    /// <summary>Asks for the change set again, revised as <paramref name="note"/> says (its root's Revise).</summary>
    void RequestRevision(string note);

    /// <summary>Runs the change set's task again from the start (its root's Regenerate), optionally without earlier tasks' changes.</summary>
    void RequestRegenerate(bool withoutEarlierChanges);

    /// <summary>Opens Quick Ask on a change, or on the change set when <paramref name="change"/> is null.</summary>
    void RequestQuickAsk(ScopedMutationId? change);
    Task LoadAlternativeBranchAsync(AlternativeVertex vertex, PlanAlternative alternative);
    Task LoadUnloadedActiveMutationsAsync();

    /// <summary>Generates the code again, in one batch, for the active changes whose generation failed.</summary>
    Task RetryFailedMutationsAsync();
    void ShowHydrationFiles(IReadOnlyList<string> files);

    /// <summary>Opens what the model returned for a node and the tool's changes to it.</summary>
    void ShowRawOutput(ScopedMutationId targetId);

    /// <summary>Bookmarks <paramref name="change"/> or removes its bookmark; does nothing where bookmarks are not kept.</summary>
    void ToggleBookmark(MutationVertex change)
    {
    }

    /// <summary>Marks a step of the Manual change <paramref name="change"/> to continue from, or removes the mark; does nothing where it is not kept.</summary>
    void ToggleResumeStep(MutationVertex change, int step)
    {
    }

    /// <summary>Opens Inspect (Focus Spotlight) on <paramref name="change"/>.</summary>
    void InspectMutation(MutationVertex change)
    {
    }

    /// <summary>Brings the editor forward on <paramref name="change"/>'s applied code; nothing where there is no editor to show it in.</summary>
    void ShowAppliedInEditor(MutationVertex change)
    {
    }
}