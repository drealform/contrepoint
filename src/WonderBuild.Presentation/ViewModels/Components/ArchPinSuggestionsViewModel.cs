using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>One "Pin Authenticate?" chip next to the prompt's scope chip (no glyph: Godot draws it as an emoji box).</summary>
public sealed class ArchPinSuggestionItemViewModel
{
    public ArchPinSuggestionItemViewModel(ArchPinSuggestion suggestion, Action<string> accept)
    {
        NodeId = suggestion.NodeId;
        Text = $"Pin {suggestion.Label}?";
        ToolTip = $"The prompt names {suggestion.Reason}. Click to pin this node as the run's scope (0 tok).";
        AcceptCommand = new RelayCommand(() => accept(NodeId));
    }

    public string NodeId { get; }
    public string Text { get; }
    public string ToolTip { get; }
    public ICommand AcceptCommand { get; }
}

/// <summary>
/// Pin suggestions from the prompt (backlog B1): the nodes the prompt names (anchored files and symbols, subsystem
/// titles; see <see cref="ArchPinSuggester"/>) offered as one-click pins, so naming a node in the prompt does not
/// require a trip to the Architecture tab. Never pins on its own. Dismissed suggestions stay hidden until the prompt is
/// cleared (normally after a run).
/// </summary>
public sealed class ArchPinSuggestionsViewModel : ViewModelBase
{
    private const int MaxShown = 2;

    private readonly Action<string> _pin;
    private readonly HashSet<string> _dismissed = new(StringComparer.OrdinalIgnoreCase);
    private WorkspaceArchitectureRecord? _indexedRecord;
    private ArchPinSuggester _suggester = new(null);

    /// <param name="pin">Adds a node to the pinned scope (the owner updates the chip and the Architecture tab).</param>
    public ArchPinSuggestionsViewModel(Action<string> pin)
    {
        _pin = pin ?? throw new ArgumentNullException(nameof(pin));
        DismissCommand = new RelayCommand(Dismiss);
    }

    public ObservableCollection<ArchPinSuggestionItemViewModel> Items { get; } = new();

    public bool HasItems => Items.Count > 0;

    public ICommand DismissCommand { get; }

    /// <summary>Recomputes the suggestions (UI thread). Cheap: the record's index is rebuilt only when the record changes.</summary>
    public void Update(bool enabled, WorkspaceArchitectureRecord? architecture, IReadOnlyCollection<string> pinnedNodeIds, string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) _dismissed.Clear();

        if (!ReferenceEquals(architecture, _indexedRecord))
        {
            _indexedRecord = architecture;
            _suggester = new ArchPinSuggester(architecture);
        }

        var next = enabled
            ? _suggester.Suggest(prompt, pinnedNodeIds, MaxShown, _dismissed)
            : Array.Empty<ArchPinSuggestion>();

        if (next.Select(s => s.NodeId).SequenceEqual(Items.Select(i => i.NodeId), StringComparer.OrdinalIgnoreCase)) return;

        Items.Clear();
        foreach (var suggestion in next) Items.Add(new ArchPinSuggestionItemViewModel(suggestion, _pin));
        OnPropertyChanged(nameof(HasItems));
    }

    private void Dismiss()
    {
        if (Items.Count == 0) return;
        foreach (var item in Items) _dismissed.Add(item.NodeId);
        Items.Clear();
        OnPropertyChanged(nameof(HasItems));
    }
}
