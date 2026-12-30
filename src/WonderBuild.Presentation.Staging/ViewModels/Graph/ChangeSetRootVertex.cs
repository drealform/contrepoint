using System;
using System.Collections.Generic;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class ChangeSetRootVertex : StagingVertexBase, IArchImpactCard
{
    private readonly ArchImpactLineState _impact = new();

    /// <summary>
    /// The parts of the map this change set's files touch ("Touches ▣ Core (2 files) · ▣ Ui (1 file)"); null while the
    /// Architecture DAG is off or nothing maps, so the card looks as before.
    /// </summary>
    public string? ArchImpactText => _impact.Text;

    public bool HasArchImpact => !string.IsNullOrEmpty(ArchImpactText);

    /// <summary>One chip per subsystem ("▣ Core (2)"): hovering fades the file cards that do not touch it.</summary>
    public IReadOnlyList<ArchImpactChipViewModel> ArchImpactChips => _impact.Chips;

    public string? ArchImpactTail => _impact.Tail;

    public bool HasArchImpactTail => !string.IsNullOrEmpty(ArchImpactTail);

    public void SetArchImpact(string? text, IReadOnlyList<ArchImpactChipViewModel>? chips = null, string? tail = null)
    {
        if (!_impact.Set(text, chips, tail)) return;
        foreach (string name in ArchImpactLineState.PropertyNames) OnPropertyChanged(name);
    }

    [GenProp]
    [AlsoNotify(nameof(HasHydratedFiles))]
    [AlsoNotify(nameof(HydratedFilesSummary))]
    [AlsoNotify(nameof(OffersHydratedFiles))]
    [AlsoNotify(nameof(HydratedFilesBadgeText))]
    [AlsoNotify(nameof(OffersMoreMenu))]
    [AlsoNotify(nameof(HasActionRow))]
    private IReadOnlyList<string> _hydratedFiles = Array.Empty<string>();

    [GenProp]
    [AlsoNotify(nameof(HydratedFilesBadgeText))]
    private int _hydratedTokensCount;

    public string HydratedFilesBadgeText => HasHydratedFiles
        ? (_hydratedTokensCount > 0
            ? $"{SymbolGlyphs.Hydration} {_hydratedFiles.Count} Hydrated Files ({_hydratedTokensCount / 1000.0:0.#}k tokens)"
            : $"{SymbolGlyphs.Hydration} {_hydratedFiles.Count} Hydrated Files")
        : string.Empty;

    public bool HasHydratedFiles => _hydratedFiles is { Count: > 0 };
    public string HydratedFilesSummary => HasHydratedFiles ? string.Join(", ", _hydratedFiles) : string.Empty;
    public ICommand? ShowHydrationFilesCommand { get; set; }

    /// <summary>The change set's revision note and Revise; null on a saved (read-only) change set.</summary>
    public ChangeSetRevisionNote? Revision { get; init; }

    public bool HasRevision => Revision != null;

    /// <summary>
    /// Revise is offered while the change set has changes left to apply: once all are applied or rejected (or a
    /// finished task is opened from history) there is nothing to revise.
    /// </summary>
    public bool OffersRevision => Revision != null && !IsDone;

    /// <summary>Quick Ask about the change set as a whole; none on a saved (read-only) change set.</summary>
    public ICommand? AskCommand { get; init; }

    public bool HasAsk => AskCommand != null;
    public override string DisplayTitle => "Task Root";

    public string GlobalChallengeLevel { get; init; } = "moderate";
    public string ArchitecturalNotes { get; init; } = string.Empty;

    /// <summary>The notes as the card shows them: at most 15 lines, ending in "…" when cut (Copy all has the rest).</summary>
    public string ArchitecturalNotesShown => TextClamp.Clamp(ArchitecturalNotes).Shown;

    public bool AreArchitecturalNotesClamped => TextClamp.Clamp(ArchitecturalNotes).IsClamped;

    /// <summary>Copies the whole notes; offered while the card shows them cut.</summary>
    public ICommand? CopyArchitecturalNotesCommand { get; init; }

    public bool OffersCopyArchitecturalNotes => AreArchitecturalNotesClamped && CopyArchitecturalNotesCommand != null;

    [GenProp]
    [AlsoNotify(nameof(WarningBadgeText))]
    private bool _hasIncompleteContext;

    [GenProp]
    [AlsoNotify(nameof(WarningBadgeText))]
    private string _missingFilesSummary = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(OffersRevision))]
    [AlsoNotify(nameof(OffersRegenerateNow))]
    [AlsoNotify(nameof(OffersMoreMenu))]
    [AlsoNotify(nameof(HasActionRow))]
    [AlsoNotify(nameof(IsDoneApplied))]
    [AlsoNotify(nameof(IsDoneNothingApplied))]
    private bool _isDone;

    // How the settled changes ended (set with IsDone): the banner says it, and a change set none of whose changes was
    // applied is not shown as a success.
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsDoneApplied))]
    [AlsoNotify(nameof(IsDoneNothingApplied))]
    [AlsoNotify(nameof(DoneBannerText))]
    private int _settledAppliedCount;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsDoneApplied))]
    [AlsoNotify(nameof(IsDoneNothingApplied))]
    [AlsoNotify(nameof(DoneBannerText))]
    private int _settledRejectedCount;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(IsDoneApplied))]
    [AlsoNotify(nameof(IsDoneNothingApplied))]
    [AlsoNotify(nameof(DoneBannerText))]
    private int _settledSkippedCount;

    /// <summary>Done, and no change of it was applied (all rejected or skipped): shown closed, in neutral colours.</summary>
    public bool IsDoneNothingApplied => IsDone && SettledAppliedCount == 0 && SettledRejectedCount + SettledSkippedCount > 0;

    /// <summary>Done with at least one change applied: the green banner, border and DONE chip.</summary>
    public bool IsDoneApplied => IsDone && !IsDoneNothingApplied;

    public const string ClosedChipText = "CLOSED";

    /// <summary>The done banner: how many changes were applied, rejected and skipped.</summary>
    public string DoneBannerText
    {
        get
        {
            int applied = SettledAppliedCount, rejected = SettledRejectedCount, skipped = SettledSkippedCount;
            if (applied + rejected + skipped == 0) return "✓ DESIGN COMPLETED";

            var left = new List<string>(2);
            if (rejected > 0) left.Add($"{rejected} REJECTED");
            if (skipped > 0) left.Add($"{skipped} SKIPPED");
            string leftText = string.Join(" · ", left);

            if (applied == 0) return $"DESIGN CLOSED — NO CHANGE APPLIED ({leftText})";
            if (left.Count == 0) return applied == 1 ? "✓ DESIGN COMPLETED — THE CHANGE APPLIED" : $"✓ DESIGN COMPLETED — ALL {applied} CHANGES APPLIED";
            return $"✓ DESIGN COMPLETED — {applied} APPLIED · {leftText}";
        }
    }

    public void UpdateSettledCounts(int applied, int rejected, int skipped)
    {
        SettledAppliedCount = applied;
        SettledRejectedCount = rejected;
        SettledSkippedCount = skipped;
    }

    [GenProp]
    private bool _isDraft;

    public string WarningBadgeText => string.IsNullOrWhiteSpace(MissingFilesSummary)
        ? "⚠ INCOMPLETE CONTEXT"
        : $"⚠ INCOMPLETE CONTEXT: Missing [{MissingFilesSummary}]";

    [GenProp(isPrivateSet: true)]
    private bool _canLoadUnloaded;

    [GenProp]
    [AlsoNotify(nameof(UnloadedMutationsButtonText))]
    private int _unloadedMutationsCount;

    [GenProp]
    [AlsoNotify(nameof(AttachmentBadgeText))]
    [AlsoNotify(nameof(HasAttachments))]
    private int _attachmentCount;

    public bool HasAttachments => _attachmentCount > 0;
    public string AttachmentBadgeText => HasAttachments ? $"{SymbolGlyphs.Attached} {_attachmentCount} Asset(s) Attached" : string.Empty;

    public string UnloadedMutationsButtonText => $"Load All Unloaded ({UnloadedMutationsCount})";

    public ICommand? LoadUnloadedMutationsCommand { get; set; }

    /// <summary>The active changes whose code generation failed; "Retry Failed" shows only while there are some.</summary>
    [GenProp]
    [AlsoNotify(nameof(CanRetryFailed))]
    [AlsoNotify(nameof(FailedMutationsButtonText))]
    private int _failedMutationsCount;

    public bool CanRetryFailed => FailedMutationsCount > 0;

    public string FailedMutationsButtonText => $"↻ Retry Failed ({FailedMutationsCount})";

    public const string RetryFailedToolTip = "Generate the code again for every change whose generation failed, in one request.";

    public ICommand? RetryFailedMutationsCommand { get; set; }

    /// <summary>Runs the task again from the start: its change set is made anew (a live change set only).</summary>
    public ICommand? RegenerateCommand { get; set; }

    /// <summary>The same, without the changes of the tasks a plan task needs that are not on disk yet.</summary>
    public ICommand? RegenerateWithoutEarlierChangesCommand { get; set; }

    /// <summary>Regenerate is wired: a live change set only.</summary>
    public bool OffersRegenerate => RegenerateCommand != null;

    /// <summary>Regenerate in the card's "⋯" menu: with Revise, while the change set has changes left.</summary>
    public bool OffersRegenerateNow => OffersRegenerate && OffersRevision;

    /// <summary>The card's "⋯" menu (bottom row, after Revise…): Regenerate while offered, and the hydrated files.</summary>
    public bool OffersMoreMenu => OffersRegenerateNow || OffersHydratedFiles;

    public bool OffersHydratedFiles => HasHydratedFiles && ShowHydrationFilesCommand != null;

    public const string HydratedFilesToolTip = "View workspace files hydrated into LLM context";

    /// <summary>The card's bottom row: Arm next, Revise… and the "⋯" menu (the header keeps the title and status).</summary>
    public bool HasActionRow => CanArmNext || OffersRevision || OffersMoreMenu;

    public const string RegenerateLabel = "Regenerate task";
    public const string RegenerateToolTip = "Run this task again from the start on the current files: a new change set replaces this one (changes already applied stay on disk)";
    public const string RegenerateWithoutEarlierChangesLabel = "Regenerate without earlier changes";
    public const string RegenerateWithoutEarlierChangesToolTip = "For a plan task: the same, written against the files as they are, without the changes of the tasks it depends on that are not applied yet (its code may clash with them when they are applied)";

    [GenProp]
    [AlsoNotify(nameof(IsCheckingErrors))]
    [AlsoNotify(nameof(HasNewErrors))]
    [AlsoNotify(nameof(CanFixErrors))]
    [AlsoNotify(nameof(IsCorrectionSubmitted))]
    [AlsoNotify(nameof(CorrectionBannerText))]
    [AlsoNotify(nameof(FixErrorsButtonText))]
    private CorrectionState _correctionState;

    [GenProp]
    [AlsoNotify(nameof(CorrectionBannerText))]
    [AlsoNotify(nameof(FixErrorsButtonText))]
    private int _newErrorCount;

    [GenProp]
    private string _newErrorsToolTip = string.Empty;

    public bool IsCheckingErrors => _correctionState == CorrectionState.Checking;
    public bool HasNewErrors => _correctionState is CorrectionState.ErrorsFound or CorrectionState.ErrorsRemaining or CorrectionState.Submitted;
    public bool CanFixErrors => _correctionState == CorrectionState.ErrorsFound;
    public bool IsCorrectionSubmitted => _correctionState == CorrectionState.Submitted;
    public string FixErrorsButtonText => $"Fix {_newErrorCount} error(s)";

    public string CorrectionBannerText => _correctionState switch
    {
        CorrectionState.ErrorsRemaining => $"⚠ {_newErrorCount} error(s) remain after the correction",
        CorrectionState.Submitted => $"⚠ {_newErrorCount} new error(s) · fix submitted as a new task",
        _ => $"⚠ {_newErrorCount} new error(s) after applying the plan"
    };

    public ICommand? FixErrorsCommand { get; set; }

    /// <summary>Arms the next change to apply without opening Inspection Focus (a live change set only).</summary>
    public ICommand? ArmNextCommand { get; set; }

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(CanArmNext))]
    [AlsoNotify(nameof(ArmNextToolTip))]
    [AlsoNotify(nameof(HasActionRow))]
    private string? _nextToApplySymbol;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(ArmNextButtonText))]
    private int _openChangeCount;

    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(CanArmNext))]
    [AlsoNotify(nameof(HasActionRow))]
    private bool _hasArmedChange;

    /// <summary>Arm next is offered while the change set has a next change to apply and none is armed.</summary>
    public bool CanArmNext => ArmNextCommand != null && NextToApplySymbol != null && !HasArmedChange;

    /// <summary>The next change is done by hand: the button shows its steps, since it is never armed.</summary>
    [GenProp(isPrivateSet: true)]
    [AlsoNotify(nameof(ArmNextButtonText))]
    [AlsoNotify(nameof(ArmNextToolTip))]
    private bool _isNextManual;

    public string ArmNextButtonText => $"{SymbolGlyphs.Locate} {(IsNextManual ? "Show" : "Arm")} next ({OpenChangeCount} left)";

    public string ArmNextToolTip => IsNextManual
        ? $"Show the steps of '{NextToApplySymbol}', which is done by hand (Ctrl+Shift+Space)"
        : $"Arm & Locate '{NextToApplySymbol}' in the editor, without Inspection Focus (Ctrl+Shift+Space)";

    public void UpdateNextToApply(MutationVertex? next, int openCount, bool hasArmedChange)
    {
        NextToApplySymbol = next?.TargetSymbol;
        IsNextManual = next is { IsManual: true };
        OpenChangeCount = openCount;
        HasArmedChange = hasArmedChange;
    }

    public void UpdateUnloadedMutationsState(int unloadedCount)
    {
        UnloadedMutationsCount = unloadedCount;
        CanLoadUnloaded = unloadedCount > 0;
    }
}
