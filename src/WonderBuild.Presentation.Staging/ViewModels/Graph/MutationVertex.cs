using WonderBuild.Presentation.Common;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class MutationVertex : StagingVertexBase, WonderBuild.Presentation.Abstractions.IMutationVertexProjection, WonderBuild.Presentation.Abstractions.IMutationVertexState, IDisposable, WonderBuild.Presentation.Abstractions.IDirectApplyTarget
{
    public override string DisplayTitle => IsManual ? TargetSymbol : $"{TargetSymbol} ({Action})"; // the Manual badge says it

    private const int HoldDurationMs = 2000;
    private const int HoldTickIntervalMs = 50;
    private CancellationTokenSource? _holdApplyCts;

    public string ScopeId { get; init; } = ScopedMutationId.DirectScope;
    public ScopedMutationId ScopedId => new(ScopeId, Id);
    

    public string Id { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string TargetSymbol { get; init; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChallengeLevel { get; init; } = "moderate";
    public MutationKind? Kind { get; init; }
    public IReadOnlyList<string> DependsOn { get; set; } = Array.Empty<string>();

    /// <summary>The colour of this change's file thread.</summary>
    public string FileColorHex { get; init; } = FileThreadPalette.ColorFor(0);

    /// <summary>The cross-file Dependency edges (incoming and outgoing) the builder made for this change.</summary>
    public List<StagingEdge> DependencyEdges { get; } = new();

    /// <summary>
    /// Every change this one needs, same-file ones included (they get no line), each with why: the card's tooltip lists
    /// them all, drawn or not. Set by the builder.
    /// </summary>
    public IReadOnlyList<MutationNeed> Needs { get; set; } = Array.Empty<MutationNeed>();

    /// <summary>How many of the lines into this card are folded into its "depends on N more" chip; set by the builder.</summary>
    public int FoldedNeedCount { get; set; }

    public bool HasFoldedNeeds => FoldedNeedCount > 0;

    /// <summary>The chip's text, "depends on 4 more"; null when nothing is folded.</summary>
    public string? FoldedNeedsText => WonderBuild.Presentation.Staging.Services.NeedLines.FoldedText(FoldedNeedCount);

    public string? FoldedNeedsToolTip => WonderBuild.Presentation.Staging.Services.NeedLines.FoldedToolTip(FoldedNeedCount);

    /// <summary>
    /// The card is pointed at (<c>true</c>) or no longer (<c>false</c>): its implied and folded need lines show while it
    /// is (<see cref="StagingEdge.IsHoverOnlyNeed"/>). Null when it has none. Shells that track the hover themselves draw
    /// them without it.
    /// </summary>
    public ICommand? HoverCommand { get; set; }

    public MutationVertex()
    {
        ToggleDetailCommand = new RelayCommand(() => IsDetailExpanded = !IsDetailExpanded);
    }

    [GenProp]
    [AlsoNotify(nameof(ShowsDetail))]
    [AlsoNotify(nameof(ShowsCompactArm))]
    [AlsoNotify(nameof(ToggleDetailText))]
    private bool _isDetailExpanded;

    /// <summary>The card shows code, anchor and buttons: opened by the user, or the change needs attention.</summary>
    public bool ShowsDetail => IsDetailExpanded || IsArmed || IsOffered || IsConflict || IsError;

    /// <summary>
    /// The strip offers this change after an apply: its card is open and glows until it is armed or dismissed, then it is
    /// as the user left it. Set by the staging area (OfferNext), never by the card.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(ShowsDetail))]
    [AlsoNotify(nameof(ShowsCompactArm))]
    private bool _isOffered;

    /// <summary>
    /// The next change to apply in its task (the one Arm next arms): the card shows a Next chip, and a small Arm button
    /// while it is collapsed. Set by the staging area (StagingGraphEvaluator.RefreshNextToApply), never by the card.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(ShowsCompactArm))]
    private bool _isNextToApply;

    /// <summary>
    /// The collapsed Next card carries Arm &amp; Locate in its header, so the card keeps the size the user left it at;
    /// an expanded card has it in its footer instead. A Manual change has none.
    /// </summary>
    public bool ShowsCompactArm => IsNextToApply && !ShowsDetail && !IsManual;

    public string ToggleDetailText => IsDetailExpanded ? "▾" : "▸";

    public ICommand ToggleDetailCommand { get; }

    /// <summary>
    /// The user's bookmark on this change: at most one per task, or one across the plan while a plan is shown. Set by the
    /// staging area from where it is stored (the task's snapshot or the plan), never by the card itself.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(BookmarkMenuText))]
    private bool _isBookmarked;

    public string BookmarkMenuText => IsBookmarked ? "Remove bookmark" : "Bookmark";

    /// <summary>Bookmarks this change (moving the bookmark from any other) or removes its bookmark.</summary>
    public ICommand? ToggleBookmarkCommand { get; set; }

    /// <summary>Opens Inspect (Focus Spotlight Modal) on this change.</summary>
    public ICommand? InspectCommand { get; set; }

    /// <summary>Brings the editor forward with this applied change's code selected (a direct apply leaves it behind).</summary>
    public ICommand? ShowInEditorCommand { get; set; }


    // ================= GENERATED NOTIFICATION PROPERTIES =================
    
    [GenProp]
    [AlsoNotify(nameof(DisplayTitle))]
    [AlsoNotify(nameof(IsManual))]
    [AlsoNotify(nameof(Lane))]
    [AlsoNotify(nameof(Steps))]
    [AlsoNotify(nameof(ShowsCompactArm))]
    [AlsoNotify(nameof(IsCreateFile))]
    [AlsoNotify(nameof(IsReplaceFile))]
    [AlsoNotify(nameof(IsDeleteFile))]
    [AlsoNotify(nameof(IsDeleteAction))]
    [AlsoNotify(nameof(IsLoaded))]
    [AlsoNotify(nameof(CanArm))]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanReArm))]
    [AlsoNotify(nameof(CanReDirectApply))]
    [AlsoNotify(nameof(CanMarkDone))]
    [AlsoNotify(nameof(ArmToolTip))]
    [AlsoNotify(nameof(DirectApplyButtonText))]
    [AlsoNotify(nameof(ShowsApplySeal))]
    [AlsoNotify(nameof(DirectApplyToolTip))]
    [AlsoNotify(nameof(HasSearchAnchor))]
    [AlsoNotify(nameof(SymbolScopeBadge))]
    [AlsoNotify(nameof(DisplayCode))]
    [AlsoNotify(nameof(StatusDisplay))]
    [AlsoNotify(nameof(HasDisplayCode))]
    [AlsoNotify(nameof(ReplacesEntireSymbol))]
    [AlsoNotify(nameof(IsFileLevel))]
    private MutationAction _action = MutationAction.ReplaceBlock;

    [GenProp]
    [AlsoNotify(nameof(StatusDisplay))]
    [AlsoNotify(nameof(IsActive))]
    [AlsoNotify(nameof(IsCopied))]
    [AlsoNotify(nameof(IsApplied))]
    [AlsoNotify(nameof(IsConflict))]
    [AlsoNotify(nameof(IsError))]
    [AlsoNotify(nameof(HasCardErrorDetails))]
    [AlsoNotify(nameof(IsArmed))]
    [AlsoNotify(nameof(CanArm))]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanRetry))]
    [AlsoNotify(nameof(DirectApplyButtonText))]
    [AlsoNotify(nameof(DirectApplyToolTip))]
    [AlsoNotify(nameof(LocateButtonText))]
    [AlsoNotify(nameof(CanLoad))]
    [AlsoNotify(nameof(RetryButtonText))]
    [AlsoNotify(nameof(ShowsDetail))]
    [AlsoNotify(nameof(ShowsCompactArm))]
    private MutationState _state = MutationState.Pending;

    [GenProp]
    [AlsoNotify(nameof(StatusDisplay))]
    [AlsoNotify(nameof(StatusBadgeText))]
    [AlsoNotify(nameof(HasCardErrorDetails))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(StatusBadgeToolTip))]
    [AlsoNotify(nameof(CardTip))]
    private string? _errorMessage;

    // Soft validation flag from post-synthesis checks (ambiguous anchor / unresolved consumed symbol).
    // Purely informational: the mutation stays Pending and is applied normally.
    [GenProp]
    [AlsoNotify(nameof(StatusDisplay))]
    [AlsoNotify(nameof(StatusBadgeText))]
    [AlsoNotify(nameof(StateBadgeText))]
    [AlsoNotify(nameof(StatusBadgeToolTip))]
    [AlsoNotify(nameof(CardTip))]
    private string? _validationWarning;

    /// <summary>Derived from the action: whole-symbol replace or delete.</summary>
    public bool ReplacesEntireSymbol => Action.IsWholeSymbol();

    /// <summary>Derived: a file operation, or code outside any member (its symbol is the file name).</summary>
    public bool IsFileLevel => !IsManual && (Action.IsFileOperation() || MutationActions.IsFileScope(TargetSymbol, FilePath));

    [GenProp]
    [AlsoNotify(nameof(HasSearchAnchor))]
    [AlsoNotify(nameof(SearchAnchorDisplay))]
    [AlsoNotify(nameof(CardTip))]
    private string _searchAnchor = string.Empty;

    [GenProp]
    [AlsoNotify(nameof(RejectButtonText))]
    private bool _isRejected;

    /// <summary>Applied by the user's word (Mark Done): the tool did not check the file.</summary>
    [GenProp]
    [AlsoNotify(nameof(StatusDisplay))]
    [AlsoNotify(nameof(StatusBadgeText))]
    [AlsoNotify(nameof(StatusBadgeToolTip))]
    [AlsoNotify(nameof(CardStatusBadge))]
    [AlsoNotify(nameof(CardTip))]
    private bool _isMarkedDone;

    /// <summary>
    /// The code the change replaces or deletes, as the editor found it when it located or applied the change (Inspection
    /// Focus's Before/After); null until then, for an insertion, or from an editor or history without it.
    /// </summary>
    [GenProp]
    private string? _replacedText;

    [GenProp]
    [AlsoNotify(nameof(IsLoaded))]
    [AlsoNotify(nameof(IsPending))]
    [AlsoNotify(nameof(IsSynthesizing))]
    [AlsoNotify(nameof(CanLoad))]
    [AlsoNotify(nameof(CanRetry))]
    [AlsoNotify(nameof(DirectApplyButtonText))]
    [AlsoNotify(nameof(DirectApplyToolTip))]
    [AlsoNotify(nameof(LocateButtonText))]
    [AlsoNotify(nameof(CanArm))]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanReArm))]
    [AlsoNotify(nameof(CanReDirectApply))]
    [AlsoNotify(nameof(CanMarkDone))]
    [AlsoNotify(nameof(RetryButtonText))]
    [AlsoNotify(nameof(DisplayCode))]
    [AlsoNotify(nameof(HasDisplayCode))]
    [AlsoNotify(nameof(StatusDisplay))]
    private string? _replacementCode;

    [GenProp]
    [AlsoNotify(nameof(IsPending))]
    [AlsoNotify(nameof(CanLoad))]
    [AlsoNotify(nameof(CanRetry))]
    [AlsoNotify(nameof(DirectApplyButtonText))]
    [AlsoNotify(nameof(DirectApplyToolTip))]
    [AlsoNotify(nameof(LocateButtonText))]
    [AlsoNotify(nameof(CanArm))]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanReArm))]
    [AlsoNotify(nameof(CanReDirectApply))]
    [AlsoNotify(nameof(RetryButtonText))]
    [AlsoNotify(nameof(StatusDisplay))]
    private bool _isSynthesizing;

    [GenProp]
    [AlsoNotify(nameof(CanArm))]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanReArm))]
    [AlsoNotify(nameof(CanReDirectApply))]
    private bool _isBranchActive = true;

    [GenProp]
    [AlsoNotify(nameof(CanArm))]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanReArm))]
    [AlsoNotify(nameof(CanReDirectApply))]
    private bool _isLockedByPrerequisite;

    [GenProp]
    private string? _prerequisiteLockMessage;

    /// <summary>
    /// 1-based place in the task's change queue: the order the focus view (Dagaz) walks and the changes are meant to
    /// be applied in. 0 when the change is not in the active queue (an inactive alternative branch).
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(HasQueuePosition))]
    [AlsoNotify(nameof(CardTip))]
    private int _queuePosition;

    public bool HasQueuePosition => QueuePosition > 0;

    [GenProp]
    [AlsoNotify(nameof(ShowDiscardedPrerequisiteAlert))]
    private bool _isBlockedByDiscardedPrerequisite;

    [GenProp]
    [AlsoNotify(nameof(ShowDiscardedPrerequisiteAlert))]
    private string? _discardedPrerequisiteWarning;

    /// <summary>
    /// Why the last Arm, Apply or Peek of this change was refused, for Inspection Focus, which covers the status line.
    /// Null once it is tried again, changes state or gets new code. A conflict has its own alert and is not repeated here.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(HasRefusal))]
    private string? _refusalText;

    public bool HasRefusal => !string.IsNullOrWhiteSpace(RefusalText);

    [GenProp]
    [AlsoNotify(nameof(DirectApplyButtonText))]
    [AlsoNotify(nameof(ShowsApplySeal))]
    private bool _isHoldingApply;

    [GenProp]
    private double _holdApplyProgress;

    /// <summary>New errors the correction pass found in this mutation's file, one per line; empty when none.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasNewErrors))]
    [AlsoNotify(nameof(NewErrorsBadgeText))]
    private string _newErrorsText = string.Empty;

    public bool HasNewErrors => _newErrorsText.Length > 0;
    public string NewErrorsBadgeText => HasNewErrors ? $"⚠ {_newErrorsText.Split('\n').Length} new error(s) in file" : string.Empty;

    /// <summary>Why the tool changed the meaning of what the model produced for this node, one reason per line; empty when it did not.</summary>
    [GenProp]
    [AlsoNotify(nameof(HasAdjustment))]
    [AlsoNotify(nameof(AdjustmentToolTip))]
    private string _adjustmentNote = string.Empty;

    public bool HasAdjustment => _adjustmentNote.Length > 0;
    public string AdjustmentToolTip => HasAdjustment ? $"Adjusted by the tool:\n{_adjustmentNote}\n\nClick to view the raw model output." : string.Empty;

    /// <summary>Opens what the model returned for this node and the tool's changes to it.</summary>
    public ICommand? ViewRawOutputCommand { get; set; }

    // ================= GENERATOR PARTIAL CHANGE HOOKS =================

    partial void OnActionChanged(MutationAction value) => RaiseStatusBadgeChanged();

    partial void OnStateChanged(MutationState value)
    {
        RefusalText = null;
        RefreshSteps();
        RaiseStatusBadgeChanged();
        OnPropertyChanged(nameof(ShowDiscardedPrerequisiteAlert));
    }

    partial void OnIsSynthesizingChanged(bool value) => RaiseStatusBadgeChanged();

    partial void OnReplacementCodeChanged(string? value)
    {
        RefusalText = null;
        if (value != null)
        {
            IsSynthesizing = false;
        }
        RefreshSteps();
        RaiseStatusBadgeChanged();
    }

    // ================= COMPUTED UI STATE PROPERTIES =================

    public bool IsDeleteFile => Action == MutationAction.DeleteFile;
    public bool IsDeleteAction => Action.IsDeletion();

    public bool IsLoaded => IsDeleteAction || !string.IsNullOrWhiteSpace(ReplacementCode);
    public bool IsPending => !IsDeleteAction && !IsLoaded && !IsSynthesizing && State != MutationState.Error;

    public bool IsActive => State == MutationState.Active;
    public bool IsCopied => State == MutationState.Copied;
    public bool IsApplied => State == MutationState.Applied;
    public bool IsConflict => State == MutationState.Conflict;
    public bool IsError => State == MutationState.Error;
    public bool IsReadOnly { get; init; }
    public bool CanLoad => !IsDeleteAction && !IsLoaded && !IsSynthesizing && State != MutationState.Error;
    /// <summary>
    /// A failed change is generated again, one in conflict is regenerated from the current code (after a warning that
    /// its plan was made from the old code), and one without code is loaded. Never while its code is being generated,
    /// and never for a delete in conflict: a delete has no code to regenerate, so it would only be reset to its old anchor.
    /// </summary>
    public bool CanRetry => !IsReadOnly && !IsSynthesizing &&
        (State is MutationState.Error || (State is MutationState.Conflict && !IsDeleteAction) || CanLoad);
    public string RetryButtonText => State switch
    {
        MutationState.Error => "↻ Retry Synthesis",
        MutationState.Conflict => "↻ Regenerate from current code",
        _ => "Load Mutation",
    };

    public bool IsCreateFile => Action == MutationAction.CreateFile;
    public bool IsReplaceFile => Action == MutationAction.ReplaceFile;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasSearchAnchor => !string.IsNullOrWhiteSpace(SearchAnchor) && !IsCreateFile && !IsDeleteFile && !IsManual;
    public string RejectButtonText => IsRejected ? "Unreject" : "Reject";
    public string LocateButtonText => IsArmed
        ? "Locate Again"
        : (IsDeleteFile
            ? "Review & Delete"
            : (IsCreateFile ? "Create & Stage" : "Arm & Locate"));
    public bool IsArmed => State is MutationState.Active or MutationState.Copied;

    private bool HasArmablePayload =>
        !IsManual &&
        !IsReadOnly &&
        IsBranchActive &&
        IsLoaded &&
        !IsLockedByPrerequisite &&
        !IsSynthesizing &&
        State != MutationState.Error &&
        (IsDeleteAction || !string.IsNullOrWhiteSpace(ReplacementCode));

    public bool CanArm => HasArmablePayload && !IsApplied;
    public bool CanReArm => HasArmablePayload && IsApplied;
    public bool CanReDirectApply => CanReArm && DirectApplyBlockedReason == null;
    public bool CanMarkDone => !IsReadOnly && IsLoaded && !IsApplied;
    public bool CanReject => !IsReadOnly && RejectCommand != null && !IsApplied;

    public string ArmToolTip => IsReadOnly
        ? "Read-only snapshot of a settled plan task."
        : IsManual
            ? MutationHints.DoneByHand
        : IsApplied
            ? "Already applied. Use ⋯ menu to re-arm & locate if needed."
            : "Copy snippet to clipboard and highlight target anchor in IDE";

    public string ReDirectApplyToolTip => DirectApplyBlockedReason
        ?? "Re-apply this change directly in the editor and save (e.g. after undoing an edit).";

    public bool ShowDiscardedPrerequisiteAlert =>
        (IsBlockedByDiscardedPrerequisite && State != MutationState.Applied && State != MutationState.Skipped) ||
        (State == MutationState.Conflict && !string.IsNullOrWhiteSpace(DiscardedPrerequisiteWarning));

    /// <summary>Why direct Apply is off for this change (the "Limit Direct Apply" setting), or null when it is allowed.</summary>
    [GenProp]
    [AlsoNotify(nameof(CanDirectApply))]
    [AlsoNotify(nameof(CanReDirectApply))]
    [AlsoNotify(nameof(DirectApplyToolTip))]
    [AlsoNotify(nameof(ReDirectApplyToolTip))]
    private string? _directApplyBlockedReason;

    /// <summary>
    /// Whether the "Limit Direct Apply" setting is on for this change: on, a change above Low needs the two-second hold;
    /// off, Direct Apply is one click at every level. On until the limit's decorator says otherwise.
    /// </summary>
    [GenProp]
    [AlsoNotify(nameof(RequiresHoldToApply))]
    [AlsoNotify(nameof(DirectApplyButtonText))]
    [AlsoNotify(nameof(DirectApplyToolTip))]
    private bool _directApplyLimited = true;

    /// <summary>Direct Apply is possible: the change can be armed and the setting does not hold it back.</summary>
    public bool CanDirectApply => CanArm && DirectApplyBlockedReason == null;

    /// <summary>Direct Apply takes the two-second hold: the limit is on and the task is harder than Low.</summary>
    public bool RequiresHoldToApply =>
        DirectApplyLimited &&
        !string.Equals(ChallengeLevel, "trivial", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(ChallengeLevel, "low", StringComparison.OrdinalIgnoreCase);

    /// <summary>A plain Apply (not hold progress, delete or create): drawn with the wax seal. Changes with <see cref="DirectApplyButtonText"/>.</summary>
    public bool ShowsApplySeal => !IsHoldingApply && !IsDeleteFile && !IsCreateFile;

    public string DirectApplyButtonText
    {
        get
        {
            if (IsHoldingApply)
            {
                return "Hold (2s)...";
            }

            string baseText = IsDeleteFile
                ? "✕ Delete File"
                : (IsCreateFile
                    ? "+ Create File"
                    : "Apply");

            return RequiresHoldToApply ? $"{baseText} [Hold]" : baseText;
        }
    }

    public string DirectApplyToolTip => IsReadOnly
        ? "Read-only snapshot of a settled plan task."
        : IsManual
            ? MutationHints.DoneByHand
        : IsApplied
            ? "Already applied. Use ⋯ menu to show it in the editor, re-arm or re-apply."
            : DirectApplyBlockedReason
              ?? (RequiresHoldToApply
                  ? $"Complexity is '{ChallengeLevel}'. Hold button for 2 seconds to apply directly and save. {ShowLastAppliedHint}"
                  : $"Click to apply mutation directly in editor and save. {ShowLastAppliedHint}");

    /// <summary>A direct apply leaves the editor in the background: how to see the change land.</summary>
    public const string ShowLastAppliedHint =
        "You stay here; ⇧L in Inspect (Ctrl+Shift+L elsewhere) shows it in the editor.";

    public string SearchAnchorDisplay => MutationBadgeFormatter.FormatMultiLineAnchor(SearchAnchor);

    public string SymbolScopeBadge => MutationBadgeFormatter.FormatScopeBadge(Action, showFileRoot: IsFileLevel);

    public string CardChallengeBadge => ChallengeLevel?.ToLowerInvariant() switch
    {
        "trivial" => "Tri",
        "low" => "Low",
        "moderate" => "Mod",
        "high" => "Hig",
        "complex" => "Com",
        _ => ChallengeLevel ?? string.Empty
    };

    public string CardStatusBadge => IsError ? "✖ ERROR" : StatusBadgeText;

    public bool HasCardErrorDetails => IsError && !string.IsNullOrWhiteSpace(ErrorMessage);

    public string DisplayCode => IsDeleteFile
        ? $"// [FILE MARKED FOR DELETION]\n// Path: {FilePath}\n// Authorizing in VS Code will move this file to Trash."
        : (ReplacementCode ?? string.Empty);

    public string StatusDisplay => State switch
    {
        MutationState.Error => string.IsNullOrWhiteSpace(ErrorMessage) ? "✖ Failed (Click Retry)" : $"✖ {ErrorMessage}",
        MutationState.Active => "Active in Focus",
        MutationState.Copied => IsDeleteFile ? "Pending Delete Confirmation" : "Ready to Paste (in clipboard)",
        MutationState.Applied => IsMarkedDone ? "✓ Done (M)" : "✓ Applied",
        MutationState.Skipped => "↷ Skipped",
        MutationState.Conflict => string.IsNullOrWhiteSpace(ErrorMessage) ? "⚠ Conflict" : $"⚠ {ErrorMessage}",
        _ when IsLoaded => WithValidationWarning(IsDeleteFile
            ? "◈ Ready (Delete File)"
            : (IsCreateFile
                ? "◈ Ready (Create File)"
                : IsReplaceFile
                ? "◈ Ready (Replace File)"
                : (Action is MutationAction.DeleteBlock or MutationAction.DeleteSymbol
                    ? "◈ Ready (Delete)"
                    : "◈ Ready"))),
        _ when IsSynthesizing => "Synthesizing...",
        _ => "Pending Load"
    };

    private string WithValidationWarning(string status) =>
        string.IsNullOrWhiteSpace(ValidationWarning) ? status : $"{status} — ⚠ {ValidationWarning}";

    public string StatusBadgeText => State switch
    {
        MutationState.Error => string.IsNullOrWhiteSpace(ErrorMessage) ? "✖ ERROR" : $"✖ {ErrorMessage}",
        MutationState.Active => "▶ ACTIVE",
        MutationState.Copied => IsDeleteFile ? "CONFIRM DELETE" : "✓ COPIED",
        MutationState.Applied => IsMarkedDone ? "✓ DONE (M)" : "✓ APPLIED",
        MutationState.Skipped => "↷ SKIPPED",
        MutationState.Conflict => "⚠ CONFLICT",
        _ when IsLoaded => string.IsNullOrWhiteSpace(ValidationWarning) ? "◈ READY" : "⚠ READY?",
        _ when IsSynthesizing => "SYNTHESIZING...",
        _ => "PENDING"
    };

    /// <summary>Hover text for the status badge: what the state means, what to do next, and any warning or error in full.</summary>
    public string StatusBadgeToolTip => ManualStatusToolTip ?? State switch
    {
        MutationState.Error => "Error: synthesis of this change failed."
            + Detail(ErrorMessage)
            + "\n\nRetry Synthesis to generate it again.",
        MutationState.Active => "Active: armed and located in the editor, waiting to be applied.",
        MutationState.Copied => IsDeleteFile
            ? "Confirm delete: the file is waiting for your confirmation in the editor before it is moved to Trash."
            : "Copied: the new code is on the clipboard; paste it over the selection in the editor.",
        MutationState.Applied => IsMarkedDone
            ? "Marked done: you said this change is done; the tool did not check the file. The next tasks and later prompts assume its code is there."
            : "Applied: this change is in the file.",
        MutationState.Skipped => "Skipped: this change was left out and will not be applied.",
        MutationState.Conflict => "Conflict: the change could not be applied cleanly (the target code moved or changed)."
            + Detail(ErrorMessage),
        _ when IsLoaded && !string.IsNullOrWhiteSpace(ValidationWarning) =>
            "Ready, with a warning: the code is generated and can be applied, but a check after synthesis flagged it."
            + Detail(ValidationWarning)
            + "\n\nThe warning is informational: review the anchor and code before applying.",
        _ when IsLoaded => "Ready: the code is generated and can be applied (Arm & Locate, or Apply).",
        _ when IsSynthesizing => "Synthesizing: the model is generating the code for this change.",
        _ => "Pending: the code for this change is not generated yet (Load Mutation)."
    };

    private static string Detail(string? text) => string.IsNullOrWhiteSpace(text) ? string.Empty : $"\n\n{text.Trim()}";

    /// <summary>
    /// The chip says READY (code loaded, nothing else going on): views paint it in the theme's ready colour, the one
    /// the card border takes, instead of <see cref="StatusBadgeBrushHex"/> / <see cref="StatusBadgeForegroundHex"/>.
    /// </summary>
    public bool IsReadyStatus => State == MutationState.Pending && IsLoaded;

    public string StatusBadgeBrushHex => State switch
    {
        MutationState.Active => "#0E639C",    // Crisp VS Blue
        MutationState.Copied => "#804A26",    // Deep Amber
        MutationState.Applied => "#1E4620",   // Forest Green
        MutationState.Conflict => "#7A1C1C",  // Dark Red / Hazard
        MutationState.Error => "#8A2525",     // Crimson / Failure
        MutationState.Skipped => "#2D2D30",   // Neutral Dark Gray
        _ when IsLoaded => "#382B10",         // Warm Deep Amber
        _ when IsSynthesizing => "#4A3B12",   // Subtle Warm Yellow
        _ => "#252526"
    };

    public string StatusBadgeBorderBrushHex => State switch
    {
        MutationState.Active => "#1177BB",
        MutationState.Copied => "#CE9178",
        MutationState.Applied => "#4EC9B0",
        MutationState.Conflict => "#F14C4C",
        MutationState.Error => "#E06C75",
        MutationState.Skipped => "#555555",
        _ when IsLoaded => "#E5C07B",         // Amber Yellow
        _ when IsSynthesizing => "#E5C07B",
        _ => "#3E3E42"
    };

    public string StatusBadgeForegroundHex => State switch
    {
        MutationState.Active => "#FFFFFF",
        MutationState.Copied => "#FFD7B5",
        MutationState.Applied => "#A5D6A7",   // Soft Emerald Green
        MutationState.Conflict => "#FFA4A4",
        MutationState.Error => "#FFB4BA",
        MutationState.Skipped => "#AAAAAA",
        _ when IsLoaded => "#FFE082",         // Bright Golden Yellow
        _ when IsSynthesizing => "#FFE082",
        _ => "#858585"
    };

    /// <summary>The status chip's fill on a light theme: a pale tint of its state colour (<see cref="StatusChipColors"/>).</summary>
    public string StatusBadgeLightBrushHex => StatusChipColors.ForLightTheme(StatusBadgeBorderBrushHex).Fill;

    /// <summary>The status chip's text on a light theme: its state colour, darkened.</summary>
    public string StatusBadgeLightForegroundHex => StatusChipColors.ForLightTheme(StatusBadgeBorderBrushHex).Text;

    // Backwards compatibility aliases
    public string StateBadgeText => StatusBadgeText;
    public string StateBadgeBrushHex => StatusBadgeBrushHex;
    public string StateBorderBrushHex => StatusBadgeBorderBrushHex;

    private void RaiseStatusBadgeChanged()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(CardStatusBadge));
        OnPropertyChanged(nameof(StatusBadgeToolTip));
        OnPropertyChanged(nameof(StatusBadgeBrushHex));
        OnPropertyChanged(nameof(StatusBadgeBorderBrushHex));
        OnPropertyChanged(nameof(StatusBadgeForegroundHex));
        OnPropertyChanged(nameof(StatusBadgeLightBrushHex));
        OnPropertyChanged(nameof(StatusBadgeLightForegroundHex));
        OnPropertyChanged(nameof(IsReadyStatus));
        OnPropertyChanged(nameof(StateBadgeText));
        OnPropertyChanged(nameof(StateBadgeBrushHex));
        OnPropertyChanged(nameof(StateBorderBrushHex));
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(StatusGlyphColorHex));
        OnPropertyChanged(nameof(ComplexityColorHex));
        OnPropertyChanged(nameof(ComplexityGlyph));
        OnPropertyChanged(nameof(DisplayCode));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(CanArm));
        OnPropertyChanged(nameof(CanDirectApply));
        OnPropertyChanged(nameof(CanReArm));
        OnPropertyChanged(nameof(CanReDirectApply));
        OnPropertyChanged(nameof(CanMarkDone));
        OnPropertyChanged(nameof(CanReject));
        OnPropertyChanged(nameof(ArmToolTip));
        OnPropertyChanged(nameof(LocateButtonText));
        OnPropertyChanged(nameof(DirectApplyButtonText));
        OnPropertyChanged(nameof(DirectApplyToolTip));
        OnPropertyChanged(nameof(ReDirectApplyToolTip));
        OnPropertyChanged(nameof(RequiresHoldToApply));
        OnPropertyChanged(nameof(HasDisplayCode));
        OnPropertyChanged(nameof(ShowsCode));
        OnPropertyChanged(nameof(ShowsArm));
        OnPropertyChanged(nameof(CardTip));
    }

    // ================= COMMAND HOOKS =================

    public ICommand? ApproveCommand { get; init; }
    public ICommand? RejectCommand { get; init; }
    public ICommand? RetryCommand { get; set; }
    public ICommand? DisarmCommand { get; set; }
    public ICommand? MarkDoneCommand { get; set; }

    /// <summary>Quick Ask about this change; none on a saved (read-only) change set.</summary>
    public ICommand? AskCommand { get; init; }

    public bool HasAsk => AskCommand != null;
    public ICommand? LocateAgainCommand { get; set; }
    public ICommand? DirectApplyCommand { get; set; }

    public void BeginDirectApply()
    {
        if (!CanDirectApply) return;

        if (!RequiresHoldToApply)
        {
            CancelDirectApply();
            if (DirectApplyCommand?.CanExecute(null) == true)
            {
                DirectApplyCommand.Execute(null);
            }
            return;
        }

        CancelDirectApply();
        var cts = new CancellationTokenSource();
        _holdApplyCts = cts;
        IsHoldingApply = true;
        HoldApplyProgress = 0.0;

        _ = RunHoldApplyTimerAsync(cts.Token);
    }

    public void CancelDirectApply()
    {
        if (_holdApplyCts != null)
        {
            _holdApplyCts.Cancel();
            _holdApplyCts.Dispose();
            _holdApplyCts = null;
        }

        if (IsHoldingApply || HoldApplyProgress > 0.0)
        {
            IsHoldingApply = false;
            HoldApplyProgress = 0.0;
        }
    }

    private async Task RunHoldApplyTimerAsync(CancellationToken ct)
    {
        try
        {
            int elapsedMs = 0;
            while (elapsedMs < HoldDurationMs)
            {
                await Task.Delay(HoldTickIntervalMs, ct);
                elapsedMs += HoldTickIntervalMs;
                HoldApplyProgress = Math.Clamp((double)elapsedMs / HoldDurationMs, 0.0, 1.0);
            }

            if (!ct.IsCancellationRequested)
            {
                IsHoldingApply = false;
                HoldApplyProgress = 0.0;
                if (DirectApplyCommand?.CanExecute(null) == true)
                {
                    DirectApplyCommand.Execute(null);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
    public void Dispose()
    {
        CancelDirectApply();
    }
}

/// <summary>A change another one needs, and what it uses of it ("ICache"): one line of the needing change's tooltip.</summary>
public sealed record MutationNeed(MutationVertex Change, string Symbols);
