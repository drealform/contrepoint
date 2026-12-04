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
    public string Description => Vertex.Description;
    public string FilePath => Vertex.FilePath;
    public string TargetSymbol => Vertex.TargetSymbol;
    public string Action => Vertex.Action.ToString();
    public string Anchor => Vertex.SearchAnchor;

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
    public bool IsSurgical => !ReplacesEntireSymbol && !IsCreateFile && !IsDeleteFile && !IsReplaceFile;

    /// <summary>Any delete (file, symbol or block): its badge shows in the delete colour.</summary>
    public bool IsDeleteAction => Vertex.IsDeleteAction;
    public bool IsArmed => State is MutationState.Active or MutationState.Copied;

    public string ScopeBadgeText => MutationBadgeFormatter.FormatScopeBadge(Vertex.Action);

    public string LocateButtonText => IsArmed
        ? "Locate Again"
        : (IsDeleteFile
            ? "Review & Delete"
            : (IsCreateFile ? "Create & Stage" : "Arm & Locate"));

    public string HotkeyHintText => IsArmed
        ? "[Space] Re-Locate • [L] Peek • [D] Disarm • [M] Mark Done • [Del] Discard • [Esc] Exit"
        : "[Space] Arm & Locate • [L] Peek • [M] Mark Done • [Del] Discard • [Esc] Exit";

    public bool IsBlockedByDiscardedPrerequisite => Vertex.IsBlockedByDiscardedPrerequisite;
    public string? DiscardedPrerequisiteWarning => Vertex.DiscardedPrerequisiteWarning;
    public bool ShowDiscardedPrerequisiteAlert => Vertex.ShowDiscardedPrerequisiteAlert;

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
            case nameof(MutationVertex.Action):
                OnPropertyChanged(nameof(Action));
                OnPropertyChanged(nameof(ScopeBadgeText));
                OnPropertyChanged(nameof(IsSurgical));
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
            nameof(MutationVertex.HoldApplyProgress) => nameof(HoldApplyProgress),
            nameof(MutationVertex.DirectApplyButtonText) => nameof(DirectApplyButtonText),
            nameof(MutationVertex.ShowsApplySeal) => nameof(ShowsApplySeal),
            nameof(MutationVertex.DirectApplyToolTip) => nameof(DirectApplyToolTip),
            nameof(MutationVertex.IsRejected) => nameof(IsRejected),
            nameof(MutationVertex.RejectButtonText) => nameof(RejectButtonText),
            nameof(MutationVertex.DisplayCode) => nameof(CodePayload),
            nameof(MutationVertex.IsLockedByPrerequisite) => nameof(IsLockedByPrerequisite),
            nameof(MutationVertex.PrerequisiteLockMessage) => nameof(PrerequisiteLockMessage),
            nameof(MutationVertex.IsBlockedByDiscardedPrerequisite) => nameof(IsBlockedByDiscardedPrerequisite),
            nameof(MutationVertex.DiscardedPrerequisiteWarning) => nameof(DiscardedPrerequisiteWarning),
            nameof(MutationVertex.ShowDiscardedPrerequisiteAlert) => nameof(ShowDiscardedPrerequisiteAlert),
            nameof(MutationVertex.IsCreateFile) => nameof(IsCreateFile),
            nameof(MutationVertex.IsDeleteFile) => nameof(IsDeleteFile),
            nameof(MutationVertex.IsReplaceFile) => nameof(IsReplaceFile),
            nameof(MutationVertex.IsDeleteAction) => nameof(IsDeleteAction),
            nameof(MutationVertex.ReplacesEntireSymbol) => nameof(ReplacesEntireSymbol),
            nameof(MutationVertex.IsFileLevel) => nameof(IsFileLevel),
            nameof(MutationVertex.SearchAnchor) => nameof(Anchor),
            nameof(MutationVertex.HasSearchAnchor) => nameof(HasAnchor),
            _ => null
        };

        if (forwarded != null)
        {
            OnPropertyChanged(forwarded);
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        Vertex.PropertyChanged -= OnVertexPropertyChanged;
    }
}
