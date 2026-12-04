using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>
/// One subsystem of an impact line on a root card ("▣ Core (3)"): the plan's root, over its task cards, or a task's
/// root, over its file cards. Hovering it dims the cards that do not touch the subsystem (<see cref="SetHovered"/>,
/// driven by the shells' hover), so the ones that do stand out without leaving the graph; clicking it opens the map on
/// the subsystem.
/// </summary>
public sealed class ArchImpactChipViewModel : ViewModelBase
{
    private readonly IReadOnlyList<IArchDimmable> _allCards;
    private readonly HashSet<IArchDimmable> _touching;
    private RelayCommand<bool>? _hoverCommand;

    public ArchImpactChipViewModel(
        string subsystemId,
        string label,
        string toolTip,
        string? accentColor,
        ICommand? openCommand,
        IReadOnlyList<IArchDimmable> allCards,
        IEnumerable<IArchDimmable> touchingCards)
    {
        SubsystemId = subsystemId ?? throw new ArgumentNullException(nameof(subsystemId));
        Label = label ?? throw new ArgumentNullException(nameof(label));
        ToolTip = toolTip ?? string.Empty;
        AccentColor = accentColor;
        // Opening switches to the Architecture tab, so the chip may never see the mouse leave: clear the fade first.
        OpenCommand = openCommand == null
            ? null
            : new RelayCommand(() =>
            {
                SetHovered(false);
                if (openCommand.CanExecute(null)) openCommand.Execute(null);
            }, () => openCommand.CanExecute(null));
        _allCards = allCards ?? Array.Empty<IArchDimmable>();
        _touching = new HashSet<IArchDimmable>(touchingCards ?? Array.Empty<IArchDimmable>());
    }

    public string SubsystemId { get; }
    public string Label { get; }
    public string ToolTip { get; }

    /// <summary>The subsystem's colour (#RRGGBB), the same as the cards' stripes.</summary>
    public string? AccentColor { get; }

    /// <summary>Opens the map on the subsystem; restores the faded cards first.</summary>
    public ICommand? OpenCommand { get; }

    /// <summary>True when <paramref name="other"/> shows the same subsystem, text and touching cards.</summary>
    public bool IsSameAs(ArchImpactChipViewModel other) =>
        string.Equals(SubsystemId, other.SubsystemId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Label, other.Label, StringComparison.Ordinal) &&
        string.Equals(ToolTip, other.ToolTip, StringComparison.Ordinal) &&
        _allCards.SequenceEqual(other._allCards) &&
        _touching.SetEquals(other._touching);

    /// <summary>The cards (tasks or files) that touch the subsystem.</summary>
    public IReadOnlyCollection<IArchDimmable> TouchingCards => _touching;

    /// <summary>For the WPF hover behavior: true on enter, false on leave.</summary>
    public ICommand HoverCommand => _hoverCommand ??= new RelayCommand<bool>(SetHovered);

    /// <summary>While hovered, every card that does not touch the subsystem is dimmed; leaving restores them.</summary>
    public void SetHovered(bool hovered)
    {
        foreach (var card in _allCards)
        {
            card.IsArchDimmed = hovered && !_touching.Contains(card);
        }
    }
}
