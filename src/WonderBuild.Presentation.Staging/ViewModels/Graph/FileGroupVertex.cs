using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using WonderBuild.Core.Attributes;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class FileGroupVertex : StagingVertexBase, IArchDimmable
{
    private bool _isArchDimmed;

    /// <summary>
    /// True while a subsystem chip of the task root's impact line is hovered and this file does not touch that
    /// subsystem: the card fades so the files that do stand out. A view-only state, never saved.
    /// </summary>
    public bool IsArchDimmed
    {
        get => _isArchDimmed;
        set
        {
            if (_isArchDimmed == value) return;
            _isArchDimmed = value;
            OnPropertyChanged(nameof(IsArchDimmed));
        }
    }

    private bool _isArchLocated;

    /// <summary>
    /// True for a few seconds after Architecture's "Show in Staging Area" picked this file: the card is outlined so it
    /// is found at a glance. A view-only state, never saved.
    /// </summary>
    public bool IsArchLocated
    {
        get => _isArchLocated;
        set
        {
            if (_isArchLocated == value) return;
            _isArchLocated = value;
            OnPropertyChanged(nameof(IsArchLocated));
        }
    }

    public override string DisplayTitle =>!string.IsNullOrEmpty(FilePath) 
        ? Path.GetFileName(FilePath) 
        : "Planetary Node";

    public string FilePath { get; init; } = string.Empty;
    public string BlockDescription { get; init; } = string.Empty;

    public string ThreadColorHex { get; init; } = FileThreadPalette.ColorFor(0);

    /// <summary>
    /// The file is outside the folder scope or pinned architecture nodes the run was given: its changes are shown with a
    /// muted hint and can be applied like any other (the user decides; nothing is blocked).
    /// </summary>
    public bool IsOutsideScope { get; init; }

    public string OutsideScopeText => "Outside the scope you set: review before applying";

    /// <summary>All the file's changes in this scope, in apply order, rejected ones included.</summary>
    public List<MutationVertex> Mutations { get; } = new();

    public List<MutationVertex> RejectedMutations { get; } = new();
    public bool HasRejectedMutations => RejectedMutations.Count > 0;

    [GenProp]
    private bool _isBranchActive = true;

    [GenProp]
    [AlsoNotify(nameof(ToggleRejectedButtonText))]
    private bool _isRejectedExpanded;

    public string ToggleRejectedButtonText => IsRejectedExpanded
        ? $"▲ Hide Rejected ({RejectedMutations.Count})"
        : $"▼ Restore ({RejectedMutations.Count})";

    [GenProp]
    private ICommand? _toggleRejectedCommand;

    /// <summary>Clickable <c>▣ Subsystem ▸ Step</c> chips populated only when Architecture DAG is enabled.</summary>
    public ObservableCollection<ArchContextChipViewModel> ArchContextChips { get; } = new();
    public bool HasArchContextChips => ArchContextChips.Count > 0;

    /// <summary>
    /// Left stripe in the subsystem colour of the first ▣ chip; null (no stripe, the card looks as before) while the
    /// Architecture DAG is off or nothing is mapped, since the chips are empty then.
    /// </summary>
    public string? ArchStripeColor => ArchContextChips.Count > 0 ? ArchContextChips[0].AccentColor : null;
    public bool HasArchStripe => ArchStripeColor != null;

    public void SetArchContextChips(IEnumerable<ArchContextChipViewModel> chips)
    {
        ArchContextChips.Clear();
        if (chips != null)
        {
            foreach (var chip in chips)
            {
                ArchContextChips.Add(chip);
            }
        }
        OnPropertyChanged(nameof(HasArchContextChips));
        OnPropertyChanged(nameof(ArchStripeColor));
        OnPropertyChanged(nameof(HasArchStripe));
    }

    public void NotifyRejectedChanged()
    {
        OnPropertyChanged(nameof(HasRejectedMutations));
        OnPropertyChanged(nameof(ToggleRejectedButtonText));
    }
}
