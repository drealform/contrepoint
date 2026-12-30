using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;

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

    public override string DisplayTitle => Lane.Name.Length > 0 ? Lane.Name : "Planetary Node";

    /// <summary>What the card groups: the changes of one file, or the Manual ones.</summary>
    public ChangeLane Lane { get; init; }

    public string Glyph => Lane.IsManual ? MutationBadgeFormatter.ManualGlyph : "♁";

    public bool HasFilePath => FilePath.Length > 0;

    /// <summary>The Manual lane's second line, where a file has its path: where its work is done, e.g. "Main.tscn, nuget.org".</summary>
    [GenProp]
    [AlsoNotify(nameof(HasManualPlaces))]
    private string _manualPlaces = string.Empty;

    public bool HasManualPlaces => ManualPlaces.Length > 0;

    /// <summary>Every place, one per line: <see cref="ManualPlaces"/> names the first few.</summary>
    [GenProp]
    private string _manualPlacesToolTip = string.Empty;

    private const int MaxPlaces = 3;

    /// <summary>"1 of 2 done" on the Manual lane; empty on a file, whose cards show it themselves.</summary>
    [GenProp]
    private string _manualProgress = string.Empty;

    /// <summary>Brings the Manual lane's places and progress in line with its changes; rejected ones do not count.</summary>
    public void RefreshManualSummary()
    {
        if (!Lane.IsManual) return;
        var open = Mutations.Where(m => !m.IsRejected).ToList();
        var places = open.Select(m => m.TargetSymbol).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        ManualPlacesToolTip = string.Join("\n", places);
        ManualPlaces = string.Join(", ", places.Take(MaxPlaces)) + (places.Count > MaxPlaces ? $" + {places.Count - MaxPlaces} more" : string.Empty);
        ManualProgress = open.Count == 0 ? string.Empty : $"{open.Count(m => m.IsApplied)} of {open.Count} done";
    }

    /// <summary>The file of the card's lane; empty for the Manual lane.</summary>
    public string FilePath
    {
        get => Lane.FilePath;
        init => Lane = ChangeLane.OfFile(value);
    }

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
