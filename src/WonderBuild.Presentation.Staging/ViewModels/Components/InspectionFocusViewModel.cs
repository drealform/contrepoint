using System;
using System.ComponentModel;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

public sealed class InspectionFocusViewModel : ViewModelBase, IDisposable, WonderBuild.Presentation.Abstractions.IDirectApplyTarget
{
    private bool _isDisposed;

    public MutationVertex Vertex { get; }

    public string ArchitectureDescription { get; init; } = string.Empty;
    public string AlternativeDescription { get; init; } = string.Empty;

    /// <summary>The task's notes as Context shows them: at most 15 lines, ending in "…" when cut (Copy all has the rest).</summary>
    public string ArchitectureDescriptionShown => TextClamp.Clamp(ArchitectureDescription).Shown;

    public bool IsArchitectureDescriptionClamped => TextClamp.Clamp(ArchitectureDescription).IsClamped;
    public string Description => Vertex.Description;
    public string FilePath => Vertex.FilePath;
    public string TargetSymbol => Vertex.TargetSymbol;
    public string Action => Vertex.Action.ToString();
    public string Anchor => Vertex.SearchAnchor;

    /// <summary>
    /// Before/After compares the old code with the new. The old code is what the editor found when it located or applied
    /// the change (<see cref="MutationVertex.ReplacedText"/>); before that, only a Replace block or Delete block has it,
    /// as its anchor (a Replace symbol's anchor is its declaration line, an Insert before's the code it goes before).
    /// </summary>
    public bool OffersBeforeAfter => Before.Length > 0;

    /// <summary>The old code Before/After shows: as the editor found it, else the anchor of a Replace or Delete block.</summary>
    private string Before =>
        !string.IsNullOrEmpty(Vertex.ReplacedText) && Vertex.Action != MutationAction.InsertBefore ? Vertex.ReplacedText!
        : HasAnchor && Vertex.Action is MutationAction.ReplaceBlock or MutationAction.DeleteBlock ? Anchor ?? string.Empty
        : string.Empty;

    private SideBySideDiff? _beforeAfterDiff;
    private (string Before, string After) _diffInputs;
    private bool _lastOffersBeforeAfter;
    private bool _lastCanRetry;

    /// <summary>The anchor (Before) against the new code (After; nothing for a delete), as a diff tool shows them.</summary>
    public SideBySideDiff BeforeAfterDiff
    {
        get
        {
            var inputs = DiffInputs();
            if (_beforeAfterDiff == null || inputs != _diffInputs)
            {
                _diffInputs = inputs;
                _beforeAfterDiff = TextDiff.Compare(inputs.Before, inputs.After);
            }
            return _beforeAfterDiff;
        }
    }

    private (string Before, string After) DiffInputs() =>
        (Before, Vertex.Action is MutationAction.DeleteBlock or MutationAction.DeleteSymbol ? string.Empty : CodePayload);

    /// <summary>Notifies Before/After only when what it shows changed: the vertex raises its code more often than it changes it.</summary>
    private void RefreshBeforeAfterInputs()
    {
        bool offers = OffersBeforeAfter;
        if (offers != _lastOffersBeforeAfter)
        {
            _lastOffersBeforeAfter = offers;
            OnPropertyChanged(nameof(OffersBeforeAfter));
        }
        if (_beforeAfterDiff != null && DiffInputs() != _diffInputs) OnPropertyChanged(nameof(BeforeAfterDiff));
    }

    /// <summary>
    /// The anchor's first line, with how many more follow ("void Run() {  … +12 lines"); the whole anchor is in the
    /// tooltip, so a long anchor never takes the code's room.
    /// </summary>
    public string AnchorPreview => FormatAnchorPreview(Vertex.SearchAnchor);

    /// <summary>Where the change sits: "Task 2/5 · Change 3/7" in a plan, "Change 3/7" otherwise; empty when unknown.</summary>
    public string PositionText { get; init; } = string.Empty;

    public string PositionToolTip { get; init; } = string.Empty;

    public bool HasPosition => !string.IsNullOrEmpty(PositionText);

    /// <summary>The plan task holding the change ("2. Add caching"), shown under Context; empty without a plan.</summary>
    public string PlanTaskTitle { get; init; } = string.Empty;

    public bool HasPlanTask => !string.IsNullOrEmpty(PlanTaskTitle);

    /// <summary>The user's bookmark is on this change (one per task, or per plan while a plan is shown).</summary>
    public bool IsBookmarked => Vertex.IsBookmarked;

    private string _nextUpText = string.Empty;

    /// <summary>
    /// The change after this one ("Next: Run3 · B.cs"), the one the Arm Chain arms once this one is applied; "Last open
    /// change" when none is left. Kept current by Inspection Focus; empty on a saved (read-only) change set.
    /// </summary>
    public string NextUpText
    {
        get => _nextUpText;
        set
        {
            if (SetProperty(ref _nextUpText, value ?? string.Empty)) OnPropertyChanged(nameof(HasNextUp));
        }
    }

    public bool HasNextUp => !string.IsNullOrEmpty(NextUpText);

    /// <summary>Done by hand: <see cref="Steps"/> takes the code's place, and there is nothing to arm, apply or peek at.</summary>
    public bool IsManual => Vertex.IsManual;

    public ManualStepsViewModel? Steps => Vertex.Steps;

    public bool ShowsArmAndApply => Vertex.ShowsArmAndApply;

    /// <summary>Mark Done is the main button.</summary>
    public bool ShowsDone => IsManual && !CanRetry && !IsReadOnly;

    public string MarkDoneToolTip => Vertex.MarkDoneToolTip;

    public string CopyButtonText => IsManual ? "⧉ Copy steps" : "⧉ Copy code";

    public string CopyToolTip => IsManual
        ? "Copy the steps, with the names and commands in them (C)"
        : "Copy the change's new code, to paste it yourself where it goes; then Mark Done (M) (C)";

    public bool HasFilePath => !string.IsNullOrWhiteSpace(FilePath);

    public string? ApplyHint => Vertex.ApplyHint;
    public bool HasApplyHint => Vertex.HasApplyHint;

    public bool IsCreateFile => Vertex.IsCreateFile;
    public bool IsDeleteFile => Vertex.IsDeleteFile;
    public bool IsReplaceFile => Vertex.IsReplaceFile;
    public bool HasAnchor => Vertex.HasSearchAnchor;

    public string CodePayload => IsDeleteFile
        ? $"// [FILE MARKED FOR DELETION]\n// Target: {FilePath}\n// Authorizing via [Space] will open the document and prompt to move it to Trash."
        : (Vertex.ReplacementCode ?? string.Empty);

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool IsFileLevel => Vertex.IsFileLevel;
    public bool ReplacesEntireSymbol => Vertex.ReplacesEntireSymbol;
    public bool IsSurgical => !ReplacesEntireSymbol && !IsCreateFile && !IsDeleteFile && !IsReplaceFile && !IsManual;

    /// <summary>Any delete (file, symbol or block): its badge shows in the delete colour.</summary>
    public bool IsDeleteAction => Vertex.IsDeleteAction;
    public bool IsArmed => State is MutationState.Active or MutationState.Copied;

    public string ScopeBadgeText => MutationBadgeFormatter.FormatScopeBadge(Vertex.Action);

    public string LocateButtonText => IsArmed
        ? "Locate Again"
        : (IsDeleteFile
            ? "Review & Delete"
            : (IsCreateFile ? "Create & Stage" : "Arm & Locate"));

    public string HotkeyHintText => IsManual
        ? "[M] Mark Done • [1-9] Continue from this step • [C] Copy • [X/S/Del] Reject • [Esc] Exit"
        : IsArmed
        ? "[Space] Locate Again • [L] Peek • [D] Disarm • [M] Mark Done • [X/S/Del] Reject • [B] Before/After • [Esc] Exit"
        : "[Space] Arm & Locate • [L] Peek • [M] Mark Done • [X/S/Del] Reject • [B] Before/After • [Esc] Exit";

    /// <summary>The second line of the shortcut hints: moving between changes and the rest.</summary>
    public const string NavigationHintText = "[←/A] Previous • [→/F] Next • [R] Retry • [⇧L] Show the last apply in the editor";

    public bool IsBlockedByDiscardedPrerequisite => Vertex.IsBlockedByDiscardedPrerequisite;
    public string? DiscardedPrerequisiteWarning => Vertex.DiscardedPrerequisiteWarning;
    public bool ShowDiscardedPrerequisiteAlert => Vertex.ShowDiscardedPrerequisiteAlert;

    public string? RefusalText => Vertex.RefusalText;
    public bool HasRefusal => Vertex.HasRefusal;

    public bool IsLockedByPrerequisite => Vertex.IsLockedByPrerequisite;
    public string? PrerequisiteLockMessage => Vertex.PrerequisiteLockMessage;
    public bool IsReadOnly => Vertex.IsReadOnly;
    public bool IsApplied => Vertex.IsApplied;
    public bool CanArm => Vertex.CanArm;
    public bool CanReArm => Vertex.CanReArm;
    public bool CanReDirectApply => Vertex.CanReDirectApply;
    public bool CanMarkDone => Vertex.CanMarkDone;
    public string ArmToolTip => Vertex.ArmToolTip;
    public string ReDirectApplyToolTip => Vertex.ReDirectApplyToolTip;
    public bool CanRetry => Vertex.CanRetry;
    public string RetryButtonText => Vertex.RetryButtonText;
    public string ChallengeLevel => Vertex.ChallengeLevel;
    public string ComplexityColorHex => Vertex.ComplexityColorHex;
    public string ComplexityGlyph => Vertex.ComplexityGlyph;
    public bool HasKind => Vertex.HasKind;
    public string KindBadgeText => Vertex.KindBadgeText;
    public string KindLabel => Vertex.KindLabel;
    public string KindToolTip => Vertex.KindToolTip;
    public string KindColorHex => Vertex.KindColorHex;
    public bool RequiresHoldToApply => Vertex.RequiresHoldToApply;
    public bool IsHoldingApply => Vertex.IsHoldingApply;
    public double HoldApplyProgress => Vertex.HoldApplyProgress;
    public string DirectApplyButtonText => Vertex.DirectApplyButtonText;
    public bool ShowsApplySeal => Vertex.ShowsApplySeal;
    public string DirectApplyToolTip => Vertex.DirectApplyToolTip;
    public bool CanDirectApply => Vertex.CanDirectApply;
    public bool IsRejected => Vertex.IsRejected;
    public string RejectButtonText => Vertex.RejectButtonText;

    private bool _isContextExpanded;
    public bool IsContextExpanded
    {
        get => _isContextExpanded;
        set => SetProperty(ref _isContextExpanded, value);
    }

    public void BeginDirectApply() => Vertex.BeginDirectApply();
    public void CancelDirectApply() => Vertex.CancelDirectApply();

    public MutationState State
    {
        get => Vertex.State;
        set
        {
            if (Vertex.State != value)
            {
                Vertex.State = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(StateBadgeForegroundHex));
                OnPropertyChanged(nameof(StateBadgeBackgroundHex));
                OnPropertyChanged(nameof(StateBadgeBorderHex));
            }
        }
    }

    public string StateText => Vertex.StateBadgeText;
    public string StateToolTip => Vertex.StatusBadgeToolTip;
    public string StateBadgeForegroundHex => Vertex.StatusBadgeForegroundHex;
    public string StateBadgeBackgroundHex => Vertex.StatusBadgeBrushHex;
    public string StateBadgeBorderHex => Vertex.StatusBadgeBorderBrushHex;

    public InspectionFocusViewModel(
        MutationVertex vertex,
        string architectureDescription,
        string alternativeDescription)
    {
        Vertex = vertex ?? throw new ArgumentNullException(nameof(vertex));
        ArchitectureDescription = architectureDescription ?? string.Empty;
        AlternativeDescription = alternativeDescription ?? string.Empty;

        _lastOffersBeforeAfter = OffersBeforeAfter;
        _lastCanRetry = CanRetry;
        Vertex.PropertyChanged += OnVertexPropertyChanged;
    }

    private void OnVertexPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MutationVertex.State):
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(IsArmed));
                OnPropertyChanged(nameof(IsApplied));
                OnPropertyChanged(nameof(HotkeyHintText));
                return;
            case nameof(MutationVertex.ReplacedText):
                // The editor reported the code it replaces (located or applied): Before/After can show it.
                RefreshBeforeAfterInputs();
                return;
            case nameof(MutationVertex.Action):
                RefreshBeforeAfterInputs();
                OnPropertyChanged(nameof(Action));
                OnPropertyChanged(nameof(ScopeBadgeText));
                OnPropertyChanged(nameof(IsSurgical));
                OnPropertyChanged(nameof(HotkeyHintText));
                return;
        }

        string? forwarded = e.PropertyName switch
        {
            nameof(MutationVertex.StatusBadgeText) => nameof(StateText),
            nameof(MutationVertex.StatusBadgeToolTip) => nameof(StateToolTip),
            nameof(MutationVertex.StatusBadgeBrushHex) => nameof(StateBadgeBackgroundHex),
            nameof(MutationVertex.StatusBadgeBorderBrushHex) => nameof(StateBadgeBorderHex),
            nameof(MutationVertex.StatusBadgeForegroundHex) => nameof(StateBadgeForegroundHex),
            nameof(MutationVertex.LocateButtonText) => nameof(LocateButtonText),
            nameof(MutationVertex.CanArm) => nameof(CanArm),
            nameof(MutationVertex.CanDirectApply) => nameof(CanDirectApply),
            nameof(MutationVertex.CanReArm) => nameof(CanReArm),
            nameof(MutationVertex.CanReDirectApply) => nameof(CanReDirectApply),
            nameof(MutationVertex.CanMarkDone) => nameof(CanMarkDone),
            nameof(MutationVertex.ArmToolTip) => nameof(ArmToolTip),
            nameof(MutationVertex.ReDirectApplyToolTip) => nameof(ReDirectApplyToolTip),
            nameof(MutationVertex.CanRetry) => nameof(CanRetry),
            nameof(MutationVertex.RetryButtonText) => nameof(RetryButtonText),
            nameof(MutationVertex.IsHoldingApply) => nameof(IsHoldingApply),
            nameof(MutationVertex.RequiresHoldToApply) => nameof(RequiresHoldToApply),
            nameof(MutationVertex.HoldApplyProgress) => nameof(HoldApplyProgress),
            nameof(MutationVertex.DirectApplyButtonText) => nameof(DirectApplyButtonText),
            nameof(MutationVertex.ShowsApplySeal) => nameof(ShowsApplySeal),
            nameof(MutationVertex.DirectApplyToolTip) => nameof(DirectApplyToolTip),
            nameof(MutationVertex.IsRejected) => nameof(IsRejected),
            nameof(MutationVertex.RejectButtonText) => nameof(RejectButtonText),
            nameof(MutationVertex.DisplayCode) => nameof(CodePayload),
            nameof(MutationVertex.RefusalText) => nameof(RefusalText),
            nameof(MutationVertex.HasRefusal) => nameof(HasRefusal),
            nameof(MutationVertex.IsLockedByPrerequisite) => nameof(IsLockedByPrerequisite),
            nameof(MutationVertex.PrerequisiteLockMessage) => nameof(PrerequisiteLockMessage),
            nameof(MutationVertex.IsBlockedByDiscardedPrerequisite) => nameof(IsBlockedByDiscardedPrerequisite),
            nameof(MutationVertex.DiscardedPrerequisiteWarning) => nameof(DiscardedPrerequisiteWarning),
            nameof(MutationVertex.ShowDiscardedPrerequisiteAlert) => nameof(ShowDiscardedPrerequisiteAlert),
            nameof(MutationVertex.IsManual) => nameof(IsManual),
            nameof(MutationVertex.Steps) or nameof(MutationVertex.ResumeStep) => nameof(Steps),
            nameof(MutationVertex.ApplyHint) => nameof(ApplyHint),
            nameof(MutationVertex.HasApplyHint) => nameof(HasApplyHint),
            nameof(MutationVertex.IsCreateFile) => nameof(IsCreateFile),
            nameof(MutationVertex.IsDeleteFile) => nameof(IsDeleteFile),
            nameof(MutationVertex.IsReplaceFile) => nameof(IsReplaceFile),
            nameof(MutationVertex.IsDeleteAction) => nameof(IsDeleteAction),
            nameof(MutationVertex.ReplacesEntireSymbol) => nameof(ReplacesEntireSymbol),
            nameof(MutationVertex.IsFileLevel) => nameof(IsFileLevel),
            nameof(MutationVertex.SearchAnchor) => nameof(AnchorPreview),
            nameof(MutationVertex.IsBookmarked) => nameof(IsBookmarked),
            nameof(MutationVertex.HasSearchAnchor) => nameof(HasAnchor),
            _ => null
        };

        if (forwarded != null)
        {
            OnPropertyChanged(forwarded);
            if (forwarded == nameof(AnchorPreview)) OnPropertyChanged(nameof(Anchor));
            if (forwarded == nameof(CanRetry) && _lastCanRetry != CanRetry)
            {
                _lastCanRetry = CanRetry;
                OnPropertyChanged(nameof(ShowsArmAndApply));
                OnPropertyChanged(nameof(ShowsDone));
            }
            if (forwarded is nameof(AnchorPreview) or nameof(CodePayload) or nameof(HasAnchor)) RefreshBeforeAfterInputs();
        }
    }

    /// <summary>The position label and its tooltip; <paramref name="changeNumber"/> is 1-based, 0 when unknown.</summary>
    public static (string Text, string ToolTip) FormatPosition(int taskNumber, int taskCount, string? taskTitle, int changeNumber, int changeCount)
    {
        string change = changeNumber > 0 && changeCount > 0 ? $"Change {changeNumber}/{changeCount}" : string.Empty;
        if (taskNumber <= 0 || taskCount <= 0)
        {
            return (change, change.Length == 0 ? string.Empty : $"Change {changeNumber} of the {changeCount} shown, in apply order");
        }

        string task = $"Task {taskNumber}/{taskCount}";
        string text = change.Length == 0 ? task : $"{task} · {change}";
        string tip = $"Plan task {taskNumber} of {taskCount}: {taskTitle}";
        if (change.Length > 0) tip += $"\nChange {changeNumber} of its {changeCount}, in apply order";
        return (text, tip);
    }

    private static string FormatAnchorPreview(string? anchor)
    {
        if (string.IsNullOrWhiteSpace(anchor)) return string.Empty;
        var lines = anchor.Replace("\r\n", "\n").Split('\n');
        int first = Array.FindIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        int last = Array.FindLastIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        int more = last - first;
        string head = lines[first].Trim();
        return more > 0 ? $"{head}  … +{more} {(more == 1 ? "line" : "lines")}" : head;
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        Vertex.PropertyChanged -= OnVertexPropertyChanged;
    }
}
