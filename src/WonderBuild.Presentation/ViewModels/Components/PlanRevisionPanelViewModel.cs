using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>What the re-plan panel needs from the plan it sits on.</summary>
internal interface IPlanRevisionHost
{
    /// <summary>The plan as the user sees it (a draft with its unsaved edits), or null when it cannot be re-planned.</summary>
    PlanRecord? RevisablePlan { get; }

    /// <summary>The notes written on tasks, by task id.</summary>
    IReadOnlyDictionary<Guid, string> TaskNotes { get; }

    bool HasTaskNotes { get; }

    bool IsCraftModeEnabled { get; }

    /// <summary>Saves pending draft edits first, so the re-plan and the saved draft agree.</summary>
    Task FlushAsync();

    /// <summary>Completes when the re-plan's answer has been saved and shown (the draft stays locked until then).</summary>
    Task WhenDraftTakenAsync();

    /// <summary>A re-plan started or ended: the draft is locked while it runs (edits then would be lost).</summary>
    void OnRevisingChanged();

    void ShowError(string? message);

    void Report(string what, Exception ex);
}

/// <summary>
/// Re-planning a plan (docs/plan-feature.md, step 1.7): a note on the plan (task notes live on each task), the Re-plan
/// command, and accepting an Alternative challenge, which re-plans with it as the note. The answer arrives as a new
/// draft through the plan's usual draft path; the plan it revises is retired as Corrected.
/// </summary>
[GenViewModel]
public sealed partial class PlanRevisionPanelViewModel : ViewModelBase
{
    private readonly IPlanRevisionHost _host;
    private readonly IPlanDraftSource _drafts;

    internal PlanRevisionPanelViewModel(IPlanRevisionHost host, IPlanDraftSource drafts)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _drafts = drafts ?? throw new ArgumentNullException(nameof(drafts));
    }

    /// <summary>What a re-plan should change about the plan as a whole (not saved on the plan).</summary>
    [GenProp]
    private string _note = string.Empty;

    /// <summary>A re-plan is running; its answer replaces the plan with a revision.</summary>
    [GenProp(isPrivateSet: true)]
    private bool _isRevising;

    public bool CanPrepareRevision => !IsRevising && _host.RevisablePlan != null;

    /// <summary>A revisable plan with a note on it or on one of its tasks, and no re-plan already running.</summary>
    public bool CanRevise => CanPrepareRevision && (!string.IsNullOrWhiteSpace(Note) || _host.HasTaskNotes);

    partial void OnNoteChanged(string value) => Refresh();

    partial void OnIsRevisingChanged(bool value)
    {
        Refresh();
        _host.OnRevisingChanged();
    }

    /// <summary>The plan, its notes or its run state changed: whether it can be re-planned may have too.</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(CanPrepareRevision));
        OnPropertyChanged(nameof(CanRevise));
        RaiseCommandStates();
    }

    internal void Clear() => Note = string.Empty;

    /// <summary>
    /// Re-plans with the notes: the planner sees the current plan (with the user's edits) and the notes; pinned tasks
    /// and tasks that already ran are restored in code afterwards.
    /// </summary>
    [GenCommand(nameof(CanRevise), Name = "ReviseCommand")]
    public async Task ReviseAsync()
    {
        if (!CanRevise) return;
        await _host.FlushAsync();
        if (_host.RevisablePlan is not { } plan) return;

        PlanRevisionRun run;
        try
        {
            run = PlanRevision.Prepare(plan, Note, _host.TaskNotes, enableCraftMode: _host.IsCraftModeEnabled);
        }
        catch (Exception ex)
        {
            _host.Report("The re-plan could not be prepared", ex);
            return;
        }

        IsRevising = true;
        _host.ShowError(null);
        try
        {
            if (!await _drafts.RunRevisionAsync(run)) _host.ShowError("A task is running; re-plan when it has finished.");
            else await _host.WhenDraftTakenAsync(); // unlock only once the revision replaced the plan on screen
        }
        catch (Exception ex)
        {
            _host.Report("The re-plan failed", ex);
        }
        finally
        {
            IsRevising = false;
        }
    }

    /// <summary>Accepting an Alternative challenge re-plans with it as the note (plus any note already written).</summary>
    [GenCommand(Name = "UseAlternativeCommand")]
    public Task UseAlternativeAsync(PlanChallengeItemViewModel? alternative)
    {
        if (alternative is not { IsAlternative: true }) return Task.CompletedTask;
        // Chosen again while the note already asks for it (the re-plan could not start): the note is left as it is.
        string lead = $"Follow this alternative approach instead: {alternative.Description.Trim()}";
        if (!Note.StartsWith(lead, StringComparison.Ordinal))
        {
            string extra = string.IsNullOrWhiteSpace(Note) ? string.Empty : $" Also: {Note.Trim()}";
            Note = lead + extra;
        }

        return ReviseAsync();
    }
}
