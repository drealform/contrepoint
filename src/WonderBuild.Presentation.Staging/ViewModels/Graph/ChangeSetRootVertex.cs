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

    [GenProp]
    [AlsoNotify(nameof(WarningBadgeText))]
    private bool _hasIncompleteContext;

    [GenProp]
    [AlsoNotify(nameof(WarningBadgeText))]
    private string _missingFilesSummary = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(OffersRevision))]
    private bool _isDone;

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

    public void UpdateUnloadedMutationsState(int unloadedCount)
    {
        UnloadedMutationsCount = unloadedCount;
        CanLoadUnloaded = unloadedCount > 0;
    }
}
