using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.ViewModels.Components;

/// <summary>A pinned map node as the Scope picker lists it ("project", "step"), with the × that unpins it.</summary>
public sealed record ArchPinnedScopeItem(string NodeId, string Label, string Kind, string ToolTip, ICommand UnpinCommand);

/// <summary>
/// The pins' part of the one Scope picker: the pinned nodes as rows, the Look around / Only these switch, and why
/// Only these cannot be used now (it is then off, never silently downgraded at run time).
/// </summary>
public sealed partial class ArchScopeChipViewModel
{
    public const string LookAroundLabel = "Look around";
    public const string OnlyTheseLabel = "Only these";

    // One text per mode, shown under its option in both shells and as its tooltip: the two modes read code very differently.
    public const string LookAroundToolTip =
        "Searches the pinned projects' folders; the model picks the files it needs.";

    public static readonly string OnlyTheseToolTip =
        $"No search: reads the pinned steps' files in full (up to {ArchRunScopeBuilder.MaxSeededFiles}), with their neighbors as outlines.";

    private string? _onlyTheseReason = "Pin a project or step on the Architecture map tab first.";
    private ArchRunScope? _onlyThesePreview;
    private WonderBuild.Core.Ipc.WorkspaceSymbolMapPayload? _symbolMap;
    private IReadOnlyList<ArchPinnedScopeItem> _pinnedItems = Array.Empty<ArchPinnedScopeItem>();

    /// <summary>The pinned nodes, in pin order, for the Scope picker's Map section.</summary>
    public IReadOnlyList<ArchPinnedScopeItem> PinnedItems => IsArchitectureDagEnabled ? _pinnedItems : Array.Empty<ArchPinnedScopeItem>();

    /// <summary>"CoreHaven +1", or empty with nothing pinned.</summary>
    public string PinnedSummary
    {
        get
        {
            if (!HasPinnedArchNodes) return string.Empty;
            string primary = _pinnedArchNodeLabels.Count > 0 ? _pinnedArchNodeLabels[0] : _pinnedArchNodeIds[0];
            string extra = _pinnedArchNodeIds.Count > 1 ? $" +{_pinnedArchNodeIds.Count - 1}" : string.Empty;
            return $"{primary}{extra}";
        }
    }

    /// <summary>"Focus: ▣ Core ▸ Engine · for plan", or null with no focus waiting.</summary>
    public string? PendingFocusText => HasPendingFocus ? $"Focus: ▣ {PendingFocusLabel} · for {FocusRunWord}" : null;

    /// <summary>Why Only these cannot be used now; null when it can.</summary>
    public string? OnlyTheseUnavailableReason => IsArchitectureDagEnabled ? _onlyTheseReason : "The Architecture DAG is off.";

    public bool CanUseOnlyThese => IsArchitectureDagEnabled && _onlyTheseReason == null;

    /// <summary>Only these is chosen and possible: the mode the next run uses.</summary>
    public bool IsOnlyThese => _archNodeScopeMode == ArchNodeScopeMode.StrictNode && CanUseOnlyThese;

    public bool IsLookAround => !IsOnlyThese;

    /// <summary>What the next run does with the pins (Only these falls back to Look around while it is not possible).</summary>
    public ArchNodeScopeMode EffectiveScopeMode => IsOnlyThese ? ArchNodeScopeMode.StrictNode : ArchNodeScopeMode.Seeded;

    public string ScopeModeLabel => IsOnlyThese ? OnlyTheseLabel : LookAroundLabel;

    /// <summary>
    /// What Only these would leave out of full text, while it can be used: the pinned files past the full-text cap go in
    /// as outlines only, chosen by pin and step order, so the user is told before the run ("22 pinned files: 16 read in
    /// full, 6 as outlines only. …"). Null when everything pinned is read in full.
    /// </summary>
    public string? OnlyTheseNote =>
        CanUseOnlyThese && _onlyThesePreview is { TrimmedFileCount: > 0 } p
            ? $"{p.SeededFilePaths.Count + p.TrimmedFileCount} pinned files: {p.SeededFilePaths.Count} read in full, {p.TrimmedFileCount} as outlines only. Pin fewer steps to choose which."
            : null;

    public bool HasOnlyTheseNote => OnlyTheseNote != null;

    /// <summary>
    /// The symbol map the Architecture map tab last built from (null before one): Only these is checked against it, so a
    /// missing anchored file or symbol turns it off here, before the run, as the map's issues list shows it.
    /// </summary>
    public void SetSymbolMap(WonderBuild.Core.Ipc.WorkspaceSymbolMapPayload? symbolMap)
    {
        if (ReferenceEquals(_symbolMap, symbolMap)) return;
        _symbolMap = symbolMap;
        RecomputeOnlyThese();
        NotifyModeChanged();
    }

    /// <summary>The Only these option's hint: what it does, and why it is off when it is.</summary>
    public string OnlyTheseHint => OnlyTheseUnavailableReason is { } why ? $"{OnlyTheseToolTip}\n\nNot available: {why}" : OnlyTheseToolTip;

    /// <summary>Removes one pin (the picker's ×); the Architecture map tab follows through <see cref="ScopeChanged"/>.</summary>
    public void Unpin(string nodeId)
    {
        if (!_pinnedArchNodeIds.Contains(nodeId, StringComparer.OrdinalIgnoreCase)) return;
        SetPinnedArchNodes(_activeArchitecture, _pinnedArchNodeIds.Where(id => !string.Equals(id, nodeId, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    // Checks what needs no workspace I/O (unanchored, unmapped); the run re-checks the files. Ticked folder
    // scopes do not block it: Only these does no search, so they are simply not used (the run's map is not cut to them).
    private void RecomputeOnlyThese()
    {
        _onlyTheseReason = ComputeOnlyTheseReason();
        ArchScopeDowngradeWarning = _archNodeScopeMode == ArchNodeScopeMode.StrictNode && HasPinnedArchNodes ? _onlyTheseReason : null;
    }

    // The pending focus scopes the run too (BuildActiveArchSelection), so a focused project with no flow mapped
    // makes Only these impossible just as a pinned one does.
    private string? ComputeOnlyTheseReason()
    {
        _onlyThesePreview = null;
        if (!HasPinnedArchNodes) return "Pin a project or step on the Architecture map tab first.";
        if (_activeArchitecture == null) return null;
        // Against the map tab's symbol map when it has one, so a Broken anchor shows here and never surprises the run.
        _onlyThesePreview = ArchRunScopeBuilder.Resolve(
            new ArchScopeSelection(_activeArchitecture, _pinnedArchNodeIds.ToList(), ArchNodeScopeMode.StrictNode, PendingFocusNodeIds.ToList()),
            _symbolMap);
        return _onlyThesePreview?.WasDowngradedFromStrict == true ? _onlyThesePreview.StrictNodeDowngradeReason : null;
    }

    private void RebuildPinnedItems()
    {
        var items = new List<ArchPinnedScopeItem>(_pinnedArchNodeIds.Count);
        for (int i = 0; i < _pinnedArchNodeIds.Count; i++)
        {
            string id = _pinnedArchNodeIds[i];
            string label = i < _pinnedArchNodeLabels.Count ? _pinnedArchNodeLabels[i] : id;
            var (kind, description) = KindOf(id);
            items.Add(new ArchPinnedScopeItem(id, label, kind, $"{description}: {label}", new RelayCommand(() => Unpin(id))));
        }
        _pinnedItems = items;
    }

    // Plain words, not glyphs: Godot draws the symbol glyphs with an emoji fallback font.
    private (string Kind, string Description) KindOf(string id)
    {
        var arch = _activeArchitecture;
        if (arch == null) return ("node", "Map node");
        if (ArchRoomPins.IsRoomPin(id))
        {
            int steps = ArchRoomPins.StepIdsOf(arch, id).Count;
            return ("room", $"Room: its {steps} step{(steps == 1 ? string.Empty : "s")} as they are when the run starts");
        }
        var sub = arch.Subsystems.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (sub != null)
        {
            return ArchRunScopeBuilder.HasMappedFlow(sub) ? ("project", "Project")
                : ("project, no flow", "Project with no flow mapped yet: its folders are searched");
        }
        return ("step", "Step");
    }

    private void NotifyModeChanged()
    {
        OnPropertyChanged(nameof(OnlyTheseUnavailableReason));
        OnPropertyChanged(nameof(CanUseOnlyThese));
        OnPropertyChanged(nameof(IsOnlyThese));
        OnPropertyChanged(nameof(IsLookAround));
        OnPropertyChanged(nameof(EffectiveScopeMode));
        OnPropertyChanged(nameof(ScopeModeLabel));
        OnPropertyChanged(nameof(OnlyTheseHint));
        OnPropertyChanged(nameof(OnlyTheseNote));
        OnPropertyChanged(nameof(HasOnlyTheseNote));
        OnPropertyChanged(nameof(PinnedArchScopeChipText));
        // WPF's Only these option takes its enabled state from the command, which never re-checks by itself.
        RaiseCommandStates();
    }
}
