using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Level1;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Architecture.Graph;

/// <summary>
/// Architecture vertex carrying canonical unscaled top-left spatial coordinates shared between WPF and Godot.
/// </summary>
public interface IArchPositionedVertex : IStagingVertex
{
    string NodeId { get; }
    double? SavedX { get; set; }
    double? SavedY { get; set; }
    double CardOpacity { get; set; }

    /// <summary>The card selected in the Architecture tab (shown in the inspector).</summary>
    bool IsSelected { get; set; }

    /// <summary>
    /// The one action the card itself shows (Open flow, Map flow, Bind to code, Code); null for none. Set by the tab
    /// before the graph is published; everything else is in the inspector and the right-click menu.
    /// </summary>
    ArchActionItem? CardAction { get; set; }

    /// <summary>The card's one status badge (see <see cref="ArchStatusBadgeKind"/> for the order).</summary>
    ArchStatusBadgeKind StatusBadgeKind { get; }

    /// <summary>
    /// What clicking the status badge does (a Staged badge: Show in Staging Area); null leaves the badge a plain label.
    /// Set by the tab before the graph is published, with <see cref="StatusBadgeToolTip"/>.
    /// </summary>
    ICommand? StatusBadgeCommand { get; set; }

    string? StatusBadgeToolTip { get; set; }

    /// <summary>The card's structured tooltip (ArchCardToolTips.cs), drawn the same in both shells.</summary>
    ArchCardToolTip CardTip { get; }
}

/// <summary>A card that shows a running paid map call for it: a project (Map flow, Map the rest) or an unmapped area (Map this area).</summary>
public interface IArchMappingVertex : IArchPositionedVertex
{
    /// <summary>A paid map call is running for this card (Godot draws a spell effect, WPF a glow and a mapping row).</summary>
    bool IsMapping { get; set; }
}

/// <summary>The single status badge a slim card shows: Broken &gt; Drifted &gt; Edited &gt; Staged &gt; Planned &gt; Blast radius &gt; Split scope.</summary>
public enum ArchStatusBadgeKind
{
    None,
    Broken,
    Drifted,
    /// <summary>Edited and committed since the map was made: a quiet (muted) badge, cleared by Still correct.</summary>
    Edited,

    /// <summary>Work in progress, only in unsaved editor buffers: a filled badge (<see cref="ArchStatusColors.InProgress"/>).</summary>
    Unsaved,

    /// <summary>Work in progress, uncommitted in the working tree: an outlined badge (<see cref="ArchStatusColors.InProgress"/>).</summary>
    Uncommitted,
    Staged,
    Planned,
    BlastRadius,
    SplitScope,

    /// <summary>Level 2: the file holds the focused step's anchored code.</summary>
    StepCode
}

/// <summary>
/// Level 2 symbol anchor row shown inside a collapsible Level 1 <see cref="ArchStepVertex"/> strip.
/// </summary>
public sealed class ArchAnchorChipViewModel : ViewModelBase
{
    public string RelativeFilePath { get; }
    public string SymbolPath { get; }
    public string DisplayText { get; }
    public ArchNodeStaleness Staleness { get; }
    public ICommand? LocateCommand { get; }

    public ArchAnchorChipViewModel(
        string relativeFilePath,
        string symbolPath,
        ArchNodeStaleness staleness = ArchNodeStaleness.Clean,
        ICommand? locateCommand = null)
    {
        RelativeFilePath = relativeFilePath ?? string.Empty;
        SymbolPath = symbolPath ?? string.Empty;
        string fileName = System.IO.Path.GetFileName(RelativeFilePath);
        DisplayText = string.IsNullOrWhiteSpace(SymbolPath) ? fileName : $"{fileName} : {SymbolPath}";
        Staleness = staleness;
        LocateCommand = locateCommand;
    }
}

/// <summary>A card whose title and note the user edits; <see cref="MetadataEdited"/> saves an edit made on the card.</summary>
public interface IArchMetadataEditable
{
    Action<string?, string?>? MetadataEdited { get; set; }
}

/// <summary>
/// Level 0 Subsystem Card in the Architecture DAG canvas.
/// </summary>
[GenViewModel]
public sealed partial class ArchSubsystemVertex : StagingVertexBase, IArchExpandableVertex, IStagingLayoutHints, IArchMetadataEditable, IArchMappingVertex
{
    public ArchActionItem? CardAction { get; set; }

    // Expands in place (IArchExpandableVertex): description, note and a few facts, kept short.
    [GenProp]
    [AlsoNotify(nameof(ExpandToggleText))]
    [AlsoNotify(nameof(ExpandToggleToolTip))]
    private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value) => ExpandedChanged?.Invoke(NodeId, value);

    public IReadOnlyList<ArchCardDetailLine> DetailLines => ArchCardDetails.ForSubsystem(this);
    public bool HasDetails => DetailLines.Count > 0;
    public string ExpandToggleText => IsExpanded ? ArchCardDetails.CollapseText : ArchCardDetails.ExpandText;
    public string ExpandToggleToolTip => ArchCardDetails.ToggleToolTip(IsExpanded);
    private ICommand? _toggleExpandCommand;
    public ICommand ToggleExpandCommand => _toggleExpandCommand ??= new RelayCommand(() => IsExpanded = !IsExpanded);
    public Action<string, bool>? ExpandedChanged { get; set; }

    // Layout hints for StagingDagLayoutCalculator (size, minimum intrinsic layer, sibling priority).
    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (360.0, 195.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 1;
    int IStagingLayoutHints.DomainTypePriority => 2;

    public string NodeId { get; init; } = string.Empty;
    public override string DisplayTitle => Title;

    [GenProp]
    [AlsoNotify(nameof(DisplayTitle))]
    [AlsoNotify(nameof(CardTip))]
    private string _title = string.Empty;

    partial void OnTitleChanged(string value) => MetadataEdited?.Invoke(value, InvariantNote);

    [GenProp]
    [AlsoNotify(nameof(DetailLines))]
    [AlsoNotify(nameof(HasDetails))]
    [AlsoNotify(nameof(CardTip))]
    private string _summary = string.Empty;

    public ArchSubsystemTier Tier { get; init; } = ArchSubsystemTier.Primary;

    public string TierGlyph => Tier switch
    {
        ArchSubsystemTier.SharedFoundation => SymbolGlyphs.Foundation,
        ArchSubsystemTier.TestSuite => SymbolGlyphs.Tests,
        _ => "▣"
    };

    public string FolderPatternSummary { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public string ScopeAndSizeLine => FileCount > 0
        ? $"{FolderPatternSummary} · {FileCount} file{(FileCount == 1 ? string.Empty : "s")}"
        : FolderPatternSummary;

    [GenProp]
    [AlsoNotify(nameof(HasInvariantNote))]
    [AlsoNotify(nameof(DetailLines))]
    [AlsoNotify(nameof(HasDetails))]
    [AlsoNotify(nameof(CardTip))]
    private string? _invariantNote;
    public bool HasInvariantNote => !string.IsNullOrWhiteSpace(InvariantNote);

    partial void OnInvariantNoteChanged(string? value) => MetadataEdited?.Invoke(Title, value);

    /// <summary>Inline metadata edit callback: (title, invariantNote).</summary>
    public Action<string?, string?>? MetadataEdited { get; set; }

    public bool IsUserPinned { get; init; }

    [GenProp]
    private bool _isScopePinned;

    public bool HasLevel1Graph { get; init; }
    public int Level1StepCount { get; init; }
    public string Level1StepsLabel => $"{Level1StepCount} step{(Level1StepCount == 1 ? string.Empty : "s")}";

    /// <summary>Files the flow's steps anchor, of <see cref="Level1OwnedFileCount"/>; both 0 without a flow.</summary>
    public int Level1CoveredFileCount { get; init; }
    public int Level1OwnedFileCount { get; init; }

    public ArchNodeStaleness Staleness { get; init; } = ArchNodeStaleness.Clean;
    public string StalenessPillText { get; init; } = "Clean";
    public bool HasStalenessWarning => Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited;

    public string? ScopeBadgeText { get; init; }
    public bool HasScopeBadge => !string.IsNullOrWhiteSpace(ScopeBadgeText);

    public string? StagedBadgeText { get; init; }
    public bool HasStagedBadge => !string.IsNullOrWhiteSpace(StagedBadgeText);

    public string? PlannedBadgeText { get; init; }
    public bool HasPlannedBadge => !string.IsNullOrWhiteSpace(PlannedBadgeText);

    public bool IsBlastRadius { get; init; }
    public bool IsActiveFile { get; init; }

    [GenProp]
    private bool _isFocused;

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    /// <inheritdoc cref="IArchMappingVertex.IsMapping"/>
    [GenProp]
    private bool _isMapping;

    /// <summary>One display line for a slim card ("4 projects", "31 files · 9 steps", "3 anchors").</summary>
    public string CardMetaText { get; init; } = string.Empty;

    /// <summary>The card's one status badge (see <see cref="ArchStatusBadgeKind"/> for the order), or null.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }

    public string FoundationToggleLabel => Tier == ArchSubsystemTier.SharedFoundation
        ? "Promote to Canvas"
        : "Move to Foundations";

    public ICommand? ZoomInCommand { get; init; }
    public ICommand? OpenStructuralViewCommand { get; init; }
    public ICommand? MapLevel1Command { get; init; }
    public ICommand? TogglePinScopeCommand { get; init; }
    public ICommand? QuickAskCommand { get; init; }
    public ICommand? EditNoteCommand { get; init; }
    public ICommand? ToggleFoundationCommand { get; init; }
    public ICommand? JumpToStagingCommand { get; init; }

    /// <summary>Starts a Forbid pick: the next card picked names the subsystem this one must not depend on.</summary>
    public ICommand? ForbidFromCommand { get; init; }

    public bool CanForbid => ForbidFromCommand != null;
}

/// <summary>
/// Level 0 subsystem group card: a presentation overlay over its member subsystems (title, note, member count and the
/// aggregate of the members' badges). Open shows the members; Pin pins them all; editing the title or note marks the
/// group user-edited; Ungroup brings the members back as standalone cards.
/// </summary>
[GenViewModel]
public sealed partial class ArchGroupVertex : StagingVertexBase, IArchExpandableVertex, IStagingLayoutHints, IArchMetadataEditable
{
    public ArchActionItem? CardAction { get; set; }

    // Expands in place (IArchExpandableVertex): description, note and a few facts, kept short.
    [GenProp]
    [AlsoNotify(nameof(ExpandToggleText))]
    [AlsoNotify(nameof(ExpandToggleToolTip))]
    private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value) => ExpandedChanged?.Invoke(NodeId, value);

    public IReadOnlyList<ArchCardDetailLine> DetailLines => ArchCardDetails.ForGroup(this);
    public bool HasDetails => DetailLines.Count > 0;
    public string ExpandToggleText => IsExpanded ? ArchCardDetails.CollapseText : ArchCardDetails.ExpandText;
    public string ExpandToggleToolTip => ArchCardDetails.ToggleToolTip(IsExpanded);
    private ICommand? _toggleExpandCommand;
    public ICommand ToggleExpandCommand => _toggleExpandCommand ??= new RelayCommand(() => IsExpanded = !IsExpanded);
    public Action<string, bool>? ExpandedChanged { get; set; }

    // Layout hints for StagingDagLayoutCalculator (size, minimum intrinsic layer, sibling priority).
    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (360.0, 170.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 1;
    int IStagingLayoutHints.DomainTypePriority => 2;

    public string NodeId { get; init; } = string.Empty;
    public override string DisplayTitle => Title;

    [GenProp]
    [AlsoNotify(nameof(DisplayTitle))]
    [AlsoNotify(nameof(CardTip))]
    private string _title = string.Empty;

    partial void OnTitleChanged(string value) => MetadataEdited?.Invoke(value, Summary);

    [GenProp]
    [AlsoNotify(nameof(DetailLines))]
    [AlsoNotify(nameof(HasDetails))]
    [AlsoNotify(nameof(CardTip))]
    private string? _summary;

    partial void OnSummaryChanged(string? value) => MetadataEdited?.Invoke(Title, value);

    /// <summary>Inline rename / note edit callback: (title, summary).</summary>
    public Action<string?, string?>? MetadataEdited { get; set; }

    public int MemberCount { get; init; }
    public string MemberCountText => $"{MemberCount} project{(MemberCount == 1 ? string.Empty : "s")}";
    public IReadOnlyList<string> MemberTitles { get; init; } = Array.Empty<string>();
    public string MembersSummary => string.Join(", ", MemberTitles);

    public bool IsUserEdited { get; init; }

    /// <summary>"auto" or "llm".</summary>
    public string Source { get; init; } = ArchSubsystemGroup.AutoSource;

    public ArchNodeStaleness Staleness { get; init; } = ArchNodeStaleness.Clean;
    public string StalenessPillText { get; init; } = "Clean";
    public bool HasStalenessWarning => Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited;

    public string? ScopeBadgeText { get; init; }
    public bool HasScopeBadge => !string.IsNullOrWhiteSpace(ScopeBadgeText);
    public string? StagedBadgeText { get; init; }
    public bool HasStagedBadge => !string.IsNullOrWhiteSpace(StagedBadgeText);
    public string? PlannedBadgeText { get; init; }
    public bool HasPlannedBadge => !string.IsNullOrWhiteSpace(PlannedBadgeText);
    public bool IsBlastRadius { get; init; }
    public bool IsActiveFile { get; init; }

    /// <summary>True when every member is pinned into the run scope.</summary>
    [GenProp]
    private bool _isScopePinned;

    [GenProp]
    private bool _isFocused;

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    /// <summary>One display line for a slim card ("4 projects", "31 files · 9 steps", "3 anchors").</summary>
    public string CardMetaText { get; init; } = string.Empty;

    /// <summary>The card's one status badge (see <see cref="ArchStatusBadgeKind"/> for the order), or null.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }

    public ICommand? OpenCommand { get; init; }
    public ICommand? TogglePinScopeCommand { get; init; }
    public ICommand? UngroupCommand { get; init; }
    public ICommand? JumpToStagingCommand { get; init; }
}

/// <summary>
/// Level 1 Behavioral Step Card in the Architecture DAG canvas.
/// </summary>
[GenViewModel]
public sealed partial class ArchStepVertex : StagingVertexBase, IArchExpandableVertex, IStagingLayoutHints, IArchMetadataEditable, IArchMappingVertex
{
    /// <inheritdoc cref="IArchMappingVertex.IsMapping"/>
    /// <remarks>Expand into a room (this step or one taken in), or Remap of its room or of the room it stands for.</remarks>
    [GenProp]
    private bool _isMapping;

    public ArchActionItem? CardAction { get; set; }

    // Expands in place (IArchExpandableVertex): description, note and a few facts, kept short.
    [GenProp]
    [AlsoNotify(nameof(ExpandToggleText))]
    [AlsoNotify(nameof(ExpandToggleToolTip))]
    private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value) => ExpandedChanged?.Invoke(NodeId, value);

    public IReadOnlyList<ArchCardDetailLine> DetailLines => ArchCardDetails.ForStep(this);
    public bool HasDetails => DetailLines.Count > 0;
    public string ExpandToggleText => IsExpanded ? ArchCardDetails.CollapseText : ArchCardDetails.ExpandText;
    public string ExpandToggleToolTip => ArchCardDetails.ToggleToolTip(IsExpanded);
    private ICommand? _toggleExpandCommand;
    public ICommand ToggleExpandCommand => _toggleExpandCommand ??= new RelayCommand(() => IsExpanded = !IsExpanded);
    public Action<string, bool>? ExpandedChanged { get; set; }

    /// <summary>
    /// The room expanded from this step ("Expand into a room"): on the canvas the step stands for it (no separate room
    /// card): a dashed outline in the room's colour, Go in on the card (double-click goes in too), and the edges between
    /// this flow and the room's steps end at the step. Set when the room view is drawn; null for a plain step.
    /// </summary>
    public string? RoomFlowId { get; set; }
    public string? RoomTitle { get; set; }
    public string? RoomColorHex { get; set; }
    public int RoomStepCount { get; set; }
    public ICommand? OpenRoomCommand { get; set; }
    public bool HasRoom => RoomFlowId != null;

    /// <summary>The room's steps that need an update (Broken, Drifted or Edited).</summary>
    public int RoomDirtyStepCount { get; set; }
    /// <summary>"Planned: #2, #4": the active plan's tasks that change the room's code; null when none.</summary>
    public string? RoomPlannedText { get; set; }
    /// <summary>The file open in the editor is in the room.</summary>
    public bool RoomIsHere { get; set; }

    /// <summary>"inside: 2 to update · Planned: #3 · open file": the room's status on the step's meta line; empty when quiet.</summary>
    public string RoomStatusText => !HasRoom ? string.Empty : string.Join(" · ", new[]
    {
        RoomDirtyStepCount > 0 ? $"{RoomDirtyStepCount} to update" : null,
        RoomPlannedText,
        RoomIsHere ? "open file" : null
    }.OfType<string>()) is { Length: > 0 } parts ? $"inside: {parts}" : string.Empty;

    /// <summary>The card's tooltip: what the step does, then its room when it has one.</summary>
    public string CardToolTip => HasRoom
        ? string.IsNullOrWhiteSpace(BehaviorSummary) ? RoomToolTip : $"{BehaviorSummary}\n{RoomToolTip}"
        : BehaviorSummary;

    /// <summary>"Expanded into Retry loop (3 steps): Go in or double-click to open it."</summary>
    public string RoomToolTip => HasRoom
        ? $"Expanded into the room {RoomTitle} ({RoomStepCount} step{(RoomStepCount == 1 ? string.Empty : "s")}): Go in or double-click to open it." +
          (RoomStatusText is { Length: > 0 } status ? $"\n{status}" : string.Empty)
        : string.Empty;

    // Layout hints for StagingDagLayoutCalculator (size, minimum intrinsic layer, sibling priority).
    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (340.0, 175.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 1;
    int IStagingLayoutHints.DomainTypePriority => 2;

    public string NodeId { get; init; } = string.Empty;
    public string SubsystemId { get; init; } = string.Empty;
    public override string DisplayTitle => Title;

    [GenProp]
    [AlsoNotify(nameof(DisplayTitle))]
    [AlsoNotify(nameof(CardTip))]
    private string _title = string.Empty;

    partial void OnTitleChanged(string value) => MetadataEdited?.Invoke(value, InvariantNote);

    [GenProp]
    [AlsoNotify(nameof(DetailLines))]
    [AlsoNotify(nameof(HasDetails))]
    [AlsoNotify(nameof(CardTip))]
    private string _behaviorSummary = string.Empty;

    public ArchStepKind Kind { get; init; } = ArchStepKind.Step;

    /// <summary>
    /// Where the shown flow or room starts (ArchGraphProjector.StartStepsOf): the card wears <see cref="StartBadgeText"/>.
    /// A flow with two real starting points has two.
    /// </summary>
    public bool IsStart { get; set; }

    public const string StartBadgeText = "\u25B6 Start";
    public const string StartBadgeToolTip = "Where this flow starts: no step of it leads here.";

    public string KindBadgeText => Kind switch
    {
        ArchStepKind.Decision => "Decision ◇",
        ArchStepKind.Boundary => "Boundary ⇥",
        ArchStepKind.ErrorHandler => "Error handler ⚠",
        _ => "Step"
    };

    [GenProp]
    [AlsoNotify(nameof(HasInvariantNote))]
    [AlsoNotify(nameof(DetailLines))]
    [AlsoNotify(nameof(HasDetails))]
    [AlsoNotify(nameof(CardTip))]
    private string? _invariantNote;
    public bool HasInvariantNote => !string.IsNullOrWhiteSpace(InvariantNote);

    partial void OnInvariantNoteChanged(string? value) => MetadataEdited?.Invoke(Title, value);

    /// <summary>Inline metadata edit callback: (title, invariantNote).</summary>
    public Action<string?, string?>? MetadataEdited { get; set; }

    /// <summary>The flow the step belongs to when its subsystem is mapped as several flows; otherwise null.</summary>
    public string? FlowTitle { get; init; }

    /// <summary>The id of <see cref="FlowTitle"/>'s flow; null in no flow.</summary>
    public string? FlowId { get; init; }

    /// <summary>The flow's colour ("#7AA2F7") on a big multi-flow graph (<c>ArchFlowDeclutter</c>); null otherwise.</summary>
    public string? FlowColorHex { get; init; }
    public bool HasFlowColor => FlowColorHex != null;

    public bool IsUserPinned { get; init; }

    [GenProp]
    private bool _isScopePinned;

    public ArchNodeStaleness Staleness { get; init; } = ArchNodeStaleness.Clean;

    /// <summary>The step is Edited only in unsaved editor buffers (what is on disk is clean).</summary>
    public bool IsUnsavedEdit { get; init; }

    /// <summary>The step is Edited only in files with uncommitted (or unsaved) changes: work in progress.</summary>
    public bool IsUncommittedEdit { get; init; }

    /// <summary>
    /// The badge of an Edited step, by where the change is: "● Unsaved" (editor only), "Uncommitted" (working tree),
    /// "Edited" (committed since the sync). The first two are work in progress and stand out; Edited is quiet.
    /// </summary>
    public static string EditedBadgeText(bool isUnsaved, bool isUncommitted) =>
        isUnsaved ? "● Unsaved" : isUncommitted ? "Uncommitted" : "Edited";

    /// <summary>
    /// A staleness as the user reads it: the stored name, except Broken, which is "Stale" everywhere it is shown.
    /// </summary>
    public static string StalenessName(ArchNodeStaleness staleness) =>
        staleness == ArchNodeStaleness.Broken ? "Stale" : staleness.ToString();

    public string StalenessBadgeText => Staleness switch
    {
        ArchNodeStaleness.Broken => "Stale",
        ArchNodeStaleness.Drifted => "Drifted",
        ArchNodeStaleness.Edited => EditedBadgeText(IsUnsavedEdit, IsUncommittedEdit),
        ArchNodeStaleness.Unanchored => "Unanchored",
        _ => string.Empty
    };

    public bool HasStalenessBadge => !string.IsNullOrEmpty(StalenessBadgeText);
    public bool CanUpdateStep => Staleness is ArchNodeStaleness.Broken or ArchNodeStaleness.Drifted or ArchNodeStaleness.Edited;

    public ObservableCollection<ArchAnchorChipViewModel> Anchors { get; } = new();
    public bool HasAnchors => Anchors.Count > 0;
    public string PrimaryAnchorText => Anchors.Count == 0
        ? "No code anchors"
        : Anchors.Count == 1
            ? Anchors[0].DisplayText
            : $"{Anchors[0].DisplayText} +{Anchors.Count - 1}";

    [GenProp]
    [AlsoNotify(nameof(ToggleAnchorsText))]
    private bool _isAnchorsExpanded;

    public string ToggleAnchorsText => IsAnchorsExpanded ? "▲ Hide anchors" : $"▼ Anchors ({Anchors.Count})";

    public string? ScopeBadgeText { get; init; }
    public bool HasScopeBadge => !string.IsNullOrWhiteSpace(ScopeBadgeText);

    public string? SplitScopeWarningText { get; init; }
    public bool HasSplitScopeWarning => !string.IsNullOrWhiteSpace(SplitScopeWarningText);

    public string? StagedBadgeText { get; init; }
    public bool HasStagedBadge => !string.IsNullOrWhiteSpace(StagedBadgeText);

    public string? PlannedBadgeText { get; init; }
    public bool HasPlannedBadge => !string.IsNullOrWhiteSpace(PlannedBadgeText);

    public bool IsBlastRadius { get; init; }

    [GenProp]
    private bool _isFocused;

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    /// <summary>One display line for a slim card ("4 projects", "31 files · 9 steps", "3 anchors").</summary>
    public string CardMetaText { get; set; } = string.Empty;

    /// <summary>The card's one status badge (see <see cref="ArchStatusBadgeKind"/> for the order), or null.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }

    [GenCommand(Name = "ToggleAnchorsCommand")]
    private void ToggleAnchors() => IsAnchorsExpanded = !IsAnchorsExpanded;

    public ICommand? LocatePrimaryAnchorCommand { get; init; }
    public ICommand? TogglePinScopeCommand { get; init; }
    public ICommand? UpdateStepCommand { get; init; }
    public ICommand? QuickAskCommand { get; init; }
    public ICommand? JumpToStagingCommand { get; init; }
}

/// <summary>
/// Compact perimeter portal pill representing a 1-hop cross-subsystem or cross-scope hop without cluttering the canvas.
/// </summary>
[GenViewModel]
public sealed partial class ArchPortalVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints
{
    public ArchActionItem? CardAction { get; set; }

    // Layout hints for StagingDagLayoutCalculator (size, minimum intrinsic layer, sibling priority).
    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (240.0, 62.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => IsIncoming ? 0 : 2;
    int IStagingLayoutHints.DomainTypePriority => IsIncoming ? 1 : 6;

    public string NodeId { get; init; } = string.Empty;
    public string TargetSubsystemId { get; init; } = string.Empty;
    public string? TargetStepId { get; init; }
    public string Label { get; init; } = string.Empty;
    public bool IsIncoming { get; init; }
    public bool IsOutOfScope { get; init; }

    public override string DisplayTitle => Label;
    public string PortalGlyph => IsIncoming ? "↘" : "↗";

    /// <summary>
    /// A hop to another project's colour: the card's thick side stripe, outline and glyph, so it never reads as a step
    /// or a jump card (a capsule in the far step's colour). Slate: outside the room palette (ArchFlowDeclutter), the step
    /// kinds' accents and the status colours (ArchStatusColors), so a project card never reads as a room or as work in
    /// progress. Both shells darken it on a light theme, as they do room outlines.
    /// </summary>
    public const string HopColorHex = "#94A3B8";

    /// <summary>"CoreKernel ▸ Apply Shadowmind Intents": the project ("CoreKernel") and what this flow does there.</summary>
    public string ProjectTitle => Label.Split('▸', 2)[0].Trim();
    public string PortalAction => Label.Contains('▸') ? Label.Split('▸', 2)[1].Trim() : string.Empty;

    /// <summary>The card's line under the project: what is done there, then the usual meta.</summary>
    public string PortalMetaText => string.Join(" · ", new[] { PortalAction, CardMetaText }.Where(t => !string.IsNullOrWhiteSpace(t)));

    public string PortalToolTip =>
        $"{(IsIncoming ? "Called from" : "Calls into")} another project, {ProjectTitle}{(PortalAction.Length > 0 ? $": {PortalAction}" : string.Empty)}." +
        "\nGo (or double-click) opens that project's flow.";

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    /// <summary>One display line for a slim card ("4 projects", "31 files · 9 steps", "3 anchors").</summary>
    public string CardMetaText { get; init; } = string.Empty;

    /// <summary>The card's one status badge (see <see cref="ArchStatusBadgeKind"/> for the order), or null.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }

    public ICommand? NavigateCommand { get; init; }
    public ICommand? AddToScopeCommand { get; init; }
}

/// <summary>
/// Deterministic 0-token structural file card shown when drilling into <c>Classes &amp; Files (0 tok)</c>.
/// </summary>
[GenViewModel]
public sealed partial class ArchStructuralFileVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints
{
    public ArchActionItem? CardAction { get; set; }

    // Layout hints for StagingDagLayoutCalculator (size, minimum intrinsic layer, sibling priority).
    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (310.0, 130.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 1;
    int IStagingLayoutHints.DomainTypePriority => 3;

    public string NodeId { get; init; } = string.Empty;
    public string RelativeFilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public int SymbolCount { get; init; }
    public IReadOnlyList<string> TopSymbols { get; init; } = Array.Empty<string>();
    public string SymbolsSummary => TopSymbols.Count == 0
        ? "No top-level symbols"
        : string.Join(" · ", TopSymbols);

    public override string DisplayTitle => FileName;

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    /// <summary>One display line for a slim card ("4 projects", "31 files · 9 steps", "3 anchors").</summary>
    public string CardMetaText { get; set; } = string.Empty;

    /// <summary>The card's one status badge (see <see cref="ArchStatusBadgeKind"/> for the order), or null.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }

    public ICommand? LocateFileCommand { get; init; }
}

/// <summary>
/// The heading of one folder's block in a project's Files view when the files are laid out in a grid by folder
/// (<see cref="ArchFileGridLayout"/>): "Context/ · 12 files". Not a file; double-click does nothing.
/// </summary>
[GenViewModel]
public sealed partial class ArchFolderLabelVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints
{
    public ArchActionItem? CardAction { get; set; }

    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (240.0, 24.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 0;
    int IStagingLayoutHints.DomainTypePriority => 0;

    public string NodeId { get; init; } = string.Empty;

    /// <summary>The folder inside the project ("Context/", or "./" for the project's own folder), or a section heading such as "No links in this project".</summary>
    public string FolderPath { get; init; } = string.Empty;
    public string KindLabel { get; init; } = "Folder";
    public string? Summary { get; init; }
    public int FileCount { get; init; }

    public string Label => $"{FolderPath} · {FileCount} file{(FileCount == 1 ? string.Empty : "s")}";
    public override string DisplayTitle => Label;

    public ArchStatusBadgeKind StatusBadgeKind => ArchStatusBadgeKind.None;
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }
}

/// <summary>
/// The title over one flow's steps in a Level 1 graph of several flows shown as All flows: "Export report · 6 steps"
/// (with "· 2 to update" when some of its steps drifted or broke). It sits just above the flow's top-left step as the
/// steps are drawn now, so it follows them when they are moved; never saved, never laid out. Clicking it narrows the
/// view to that flow (<see cref="OpenCommand"/>).
/// </summary>
[GenViewModel]
public sealed partial class ArchLaneTitleVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints
{
    /// <summary>The prefix of a lane title's node id; the rest is its flow id.</summary>
    public const string IdPrefix = "lane:";

    /// <summary>How far above its flow's top step the title sits (its own height plus a gap).</summary>
    public const double OffsetAbove = 34;

    public ArchActionItem? CardAction { get; set; }

    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (270.0, 26.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 0;
    int IStagingLayoutHints.DomainTypePriority => 0;

    public string NodeId { get; init; } = string.Empty;
    public string FlowId { get; init; } = string.Empty;
    /// <summary>The project whose flow this is (flow ids such as "main" repeat across projects).</summary>
    public string SubsystemId { get; init; } = string.Empty;
    public string FlowTitle { get; init; } = string.Empty;
    public int StepCount { get; init; }

    /// <summary>Steps of the flow that are Broken, Drifted or Edited.</summary>
    public int DirtyStepCount { get; init; }
    public bool HasDirtySteps => DirtyStepCount > 0;

    /// <summary>The flow's colour on a big graph (its underline); null draws the muted underline.</summary>
    public string? FlowColorHex { get; init; }
    public bool HasFlowColor => FlowColorHex != null;

    public string CountText => $"{StepCount} step{(StepCount == 1 ? string.Empty : "s")}";
    public string DirtyText => DirtyStepCount > 0 ? $"{DirtyStepCount} to update" : string.Empty;
    public string Label => DirtyStepCount > 0 ? $"{FlowTitle} · {CountText} · {DirtyText}" : $"{FlowTitle} · {CountText}";
    public override string DisplayTitle => Label;
    public string ToolTip => $"{FlowTitle}: click to show only this flow.";

    /// <summary>Narrows the view to this flow.</summary>
    public ICommand? OpenCommand { get; set; }

    public ArchStatusBadgeKind StatusBadgeKind => ArchStatusBadgeKind.None;
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }
}

/// <summary>
/// One flow of a big multi-flow graph in the Flows overview (<c>ArchGraphProjector.ProjectFlowsOverview</c>): its name,
/// step count, entry step and steps to update, with its colour. Laid out on every draw; never saved. Opening it (its
/// Open action, or a double-click) shows that flow.
/// </summary>
[GenViewModel]
public sealed partial class ArchFlowCardVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints, IArchMappingVertex
{
    /// <inheritdoc cref="IArchMappingVertex.IsMapping"/>
    /// <remarks>Remap this room, for this card's room.</remarks>
    [GenProp]
    private bool _isMapping;

    /// <summary>The prefix of a flow card's node id; the rest is its flow id.</summary>
    public const string IdPrefix = "flowcard:";

    public ArchActionItem? CardAction { get; set; }

    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (270.0, 66.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 0;
    int IStagingLayoutHints.DomainTypePriority => 0;

    public string NodeId { get; init; } = string.Empty;
    public string FlowId { get; init; } = string.Empty;
    /// <summary>The project whose flow this is (flow ids such as "main" repeat across projects).</summary>
    public string SubsystemId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public int StepCount { get; init; }
    public int DirtyStepCount { get; init; }
    public string EntryTitle { get; init; } = string.Empty;
    public string? FlowColorHex { get; init; }
    public bool HasFlowColor => FlowColorHex != null;

    public override string DisplayTitle => Title;

    /// <summary>"6 steps · starts at Click" (and "· 2 to update", "· ● here").</summary>
    public string CardMetaText =>
        $"{StepCount} step{(StepCount == 1 ? string.Empty : "s")} · starts at {EntryTitle}" +
        (DirtyStepCount > 0 ? $" · {DirtyStepCount} to update" : string.Empty) +
        (IsHere ? " · ● here" : string.Empty);

    public string ToolTip => $"{Title}: {CardMetaText}\nDouble-click or Open to show its steps.";

    /// <summary>Shows this flow.</summary>
    public ICommand? OpenCommand { get; set; }

    /// <summary>The room's depth in the room tree (0: the lobby); the overview indents nothing, the menu does.</summary>
    public int Depth { get; init; }

    /// <summary>"Planned: #3" when the active plan touches a step of this flow; "Open in editor" for the active file.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    /// <summary>A step of this flow owns the file open in the editor.</summary>
    public bool IsHere { get; init; }

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }
}

/// <summary>What a <see cref="ArchRoomLinkVertex"/> stands for.</summary>
public enum ArchRoomLinkKind
{
    /// <summary>A room this flow hands over to (beside the step that hands over).</summary>
    Door,

    /// <summary>
    /// A small stand-in for an edge too long to draw across the flow: a loop back to a far step, or a hand-over to a
    /// door (from a back link) beside another step. It sits beside its step, with a short edge; Show selects the far end.
    /// </summary>
    Jump,

    /// <summary>A top-level room nothing hands over to, in the lobby's "Other rooms" strip.</summary>
    Other,

    /// <summary>"+N more rooms": the doors over the limit; opens the Flows overview.</summary>
    More,

    /// <summary>Code no step covers or reaches (an <c>ArchUnmappedArea</c>): Map this area makes it a room.</summary>
    Area,

    /// <summary>
    /// A faded stand-in for one step of a connected room (<see cref="ArchRoomLinkVertex.StepId"/>), beside the steps here
    /// it calls or is called by, so an edge shows exactly which step it reaches; the room's card stands behind it.
    /// </summary>
    Ghost
}

/// <summary>
/// A door or ghost of a multi-flow Level 1 map seen as rooms (<see cref="WonderBuild.Architecture.Level1.ArchRoomTree"/>): in
/// a room's view it stands for another room (its title, the step on the other side, its step count, colour, plan and
/// editor marks), with the hand-over edges ending at it. Opening it shows that room with that step selected. Placed
/// around the room's steps on every draw; never saved.
/// </summary>
[GenViewModel]
public sealed partial class ArchRoomLinkVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints, IArchMappingVertex
{
    /// <inheritdoc cref="IArchMappingVertex.IsMapping"/>
    /// <remarks>An Area card (Map this area, or Map the rest over its files) or a door to a room being remapped.</remarks>
    [GenProp]
    private bool _isMapping;

    /// <summary>The prefix of a room link's node id ("roomlink:door:flow:…").</summary>
    public const string IdPrefix = "roomlink:";

    public const double CardWidth = 250;

    /// <summary>
    /// A room card's height as the layout reserves it: its one-line size plus <see cref="ArchCardHeights.TextAllowance"/>
    /// (a second title line, scaled with the font size setting).
    /// </summary>
    public static double CardHeight => 64 + ArchCardHeights.TextAllowance;

    public ArchActionItem? CardAction { get; set; }

    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => CardSize;

    /// <summary>The card's size as the layout reserves it (a two-line title at the current font size).</summary>
    public (double Width, double Height) CardSize => Kind switch
    {
        ArchRoomLinkKind.Jump => (JumpWidth, JumpHeight),
        ArchRoomLinkKind.Ghost => (GhostWidth, GhostHeight),
        _ => (CardWidth, CardHeight)
    };

    /// <summary>A ghost step's size: a slim card, smaller than a step (its height reserves a second title line).</summary>
    public const double GhostWidth = 220;

    /// <inheritdoc cref="GhostWidth"/>
    /// <remarks>59: the one-line card as WPF draws it (54.6) plus GraphShape's 2-unit vertex border.</remarks>
    public static double GhostHeight => 59 + ArchCardHeights.TextAllowance;

    /// <summary>Jump: the step a ghost it leads to stands for (the lens lights the jump with that step); null otherwise.</summary>
    public string? JumpStepId { get; init; }

    /// <summary>A jump card's size: a small stand-in, not a room (its height reserves a second title line).</summary>
    public const double JumpWidth = 190;

    /// <inheritdoc cref="JumpWidth"/>
    /// <remarks>59, as <see cref="GhostHeight"/>: a jump card draws as tall as a ghost.</remarks>
    public static double JumpHeight => 59 + ArchCardHeights.TextAllowance;

    /// <summary>Jump: the node the long edge went to (a step, a door or a back link), its arrow ("↩", "→", "←") and the edge's label.</summary>
    /// <summary>A connected room: the step(s) of it this room calls ("out to") and that call into this room ("in from").</summary>
    public string? OutToTitle { get; init; }
    public string? InFromTitle { get; init; }

    public string? JumpTargetId { get; init; }
    public string? JumpGlyph { get; init; }
    public string? JumpLabel { get; init; }

    /// <summary>
    /// Jump: what it leads to, so the card says it before Show. Another room (a door or back link): the dashed outline of
    /// a way to another room, in the room's colour. A step: a solid outline in the step kind's colour
    /// (<see cref="JumpKindColorHex"/>; none for a plain step), and the kind's symbol after the arrow.
    /// </summary>
    public bool JumpToRoom { get; init; }
    public string? JumpKindColorHex { get; init; }
    public bool HasJumpKindColor => JumpKindColorHex != null;

    /// <summary>"a decision step", "another room": named in the jump's tooltip.</summary>
    public string? JumpTargetDescription { get; init; }
    int IStagingLayoutHints.MinimumIntrinsicLayer => 0;
    int IStagingLayoutHints.DomainTypePriority => 0;

    public string NodeId { get; init; } = string.Empty;
    public ArchRoomLinkKind Kind { get; init; }
    public string RoomFlowId { get; init; } = string.Empty;
    public string RoomTitle { get; init; } = string.Empty;

    /// <summary>The step on the other side: where the door enters, or where the hand-over comes from; null for More.</summary>
    public string? StepId { get; init; }

    /// <summary>
    /// Door / back link: the step of this room the card sits beside. Its edge to the card is always drawn; the other
    /// steps' edges to it cross the room and are drawn only while one of their ends (or the edge) is selected.
    /// </summary>
    public string? BesideStepId { get; init; }

    /// <summary>How many other steps of this room hand over to this door (or are handed over to from this back link).</summary>
    public int FarStepCount { get; init; }
    public string StepTitle { get; init; } = string.Empty;
    public int StepCount { get; init; }
    public int DirtyStepCount { get; init; }

    /// <summary>More: how many rooms it stands for.</summary>
    public int MoreCount { get; init; }

    /// <summary>The project the link belongs to.</summary>
    public string SubsystemId { get; init; } = string.Empty;

    /// <summary>Area: its id, files, file count and method lines.</summary>
    public string? AreaId { get; init; }
    public IReadOnlyList<string> AreaFiles { get; init; } = Array.Empty<string>();
    public int FileCount { get; init; }
    public int Lines { get; init; }

    public string? FlowColorHex { get; init; }
    public bool HasFlowColor => FlowColorHex != null;

    /// <summary>A step of the room owns the file open in the editor ("You are here").</summary>
    public bool IsHere { get; init; }

    public string Glyph => Kind switch
    {
        ArchRoomLinkKind.More => "⋯",
        ArchRoomLinkKind.Area => "◌",
        ArchRoomLinkKind.Jump => JumpGlyph ?? "↪",
        ArchRoomLinkKind.Ghost => JumpGlyph ?? "●",
        _ => "▸"
    };

    public string Title => Kind switch
    {
        ArchRoomLinkKind.More => $"+{MoreCount} more room{(MoreCount == 1 ? string.Empty : "s")}",
        ArchRoomLinkKind.Ghost => StepTitle,
        _ => RoomTitle
    };
    public override string DisplayTitle => Title;

    private string StepsText => $"{StepCount} step{(StepCount == 1 ? string.Empty : "s")}" +
                                (DirtyStepCount > 0 ? $" · {DirtyStepCount} to update" : string.Empty);

    /// <summary>"enters at Draft outline · 7 steps", "from Click Run", "7 steps · starts at Export".</summary>
    public string CardMetaText => Kind switch
    {
        ArchRoomLinkKind.Jump => string.IsNullOrWhiteSpace(JumpLabel) ? "jump · Show selects it" : $"\"{JumpLabel}\"",
        ArchRoomLinkKind.Ghost => $"in {RoomTitle}",
        ArchRoomLinkKind.Door => string.Join(" · ", new[] { InFromTitle is { } inFrom ? $"in from {inFrom}" : null, OutToTitle is { } outTo ? $"out to {outTo}" : null }.OfType<string>().DefaultIfEmpty(StepsText)),
        ArchRoomLinkKind.Other => $"{StepsText} · starts at {StepTitle}",
        ArchRoomLinkKind.Area => $"not mapped · {FileCount} file{(FileCount == 1 ? string.Empty : "s")} · {ArchViewProjector.FormatLines(Lines)}",
        _ => "The Flows overview lists every room"
    } + (IsHere ? " · ● here" : string.Empty);

    public string ToolTip => Kind switch
    {
        ArchRoomLinkKind.Ghost => $"{StepTitle}, a step of the {RoomTitle} room, shown here faded so you can see which step this edge reaches. Click to see it; double-click or Go to opens the room on it.",
        ArchRoomLinkKind.Door => $"{RoomTitle}, a room connected to this one{(InFromTitle is { } inFrom ? $": {inFrom} calls into this room" : string.Empty)}{(OutToTitle is { } outTo ? $"{(InFromTitle != null ? ", and" : ":")} this room calls {outTo}" : string.Empty)}. Arrows into the card go out of this room, arrows from it come in. Double-click or Go in to open it.",
        ArchRoomLinkKind.Jump => $"{RoomTitle}{(JumpTargetDescription is { } what ? $" ({what})" : string.Empty)}: this edge goes far across the flow, so it ends here instead. Show selects where it leads.",
        ArchRoomLinkKind.Other => $"{RoomTitle}: a room nothing here hands over to. Double-click or Open to go in.",
        ArchRoomLinkKind.Area => $"{RoomTitle}: code no step covers or reaches. Map this area makes it a room of its own (paid, one call).",
        _ => "More rooms than fit here: open the Flows overview."
    } + (FarStepCount > 0
        ? $"\n{FarStepCount} more step{(FarStepCount == 1 ? "" : "s")} of this room {(FarStepCount == 1 ? "connects" : "connect")} with it: a small {RoomTitle} jump card beside {(FarStepCount == 1 ? "that step" : "each")} stands for {(FarStepCount == 1 ? "its edge" : "their edges")} (its arrow shows which way)."
        : string.Empty)
      + (IsHere ? "\nThe file open in the editor is in this room." : string.Empty);

    /// <summary>Shows the room (with <see cref="StepId"/> selected), or the Flows overview for More.</summary>
    public ICommand? OpenCommand { get; set; }

    /// <summary>"Planned: #3" when the active plan touches a step of the room.</summary>
    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind { get; init; }
    public bool HasStatusBadge => StatusBadgeKind != ArchStatusBadgeKind.None && !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }
}

/// <summary>
/// A project the active plan creates where no subsystem owns the code yet (<see cref="ArchPlannedProject"/>): a dashed
/// "New: src/Billing" card on Level 0 with the planned badge ("Planned: #3 · 2 new files"). No tier, counts, flow, pin or
/// edges; never saved. It goes on its own once the code lands and the real card owns the files.
/// </summary>
[GenViewModel]
public sealed partial class ArchGhostVertex : StagingVertexBase, IArchPositionedVertex, IStagingLayoutHints
{
    /// <summary>The prefix of a ghost card's node id; the rest is its root path.</summary>
    public const string IdPrefix = "ghost:";

    public ArchActionItem? CardAction { get; set; }

    (double Width, double Height) IStagingLayoutHints.DefaultLayoutSize => (270.0, 72.0);
    int IStagingLayoutHints.MinimumIntrinsicLayer => 0;
    int IStagingLayoutHints.DomainTypePriority => 7;

    public string NodeId { get; init; } = string.Empty;

    /// <summary>The planned project's folder ("src/Billing").</summary>
    public string RootPath { get; init; } = string.Empty;
    public IReadOnlyList<int> TaskNumbers { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> NewFiles { get; init; } = Array.Empty<string>();
    public bool HasProjectMarker { get; init; }

    public string Title => $"New: {RootPath}";
    public override string DisplayTitle => Title;

    /// <summary>What the card's meta line says: why it is here.</summary>
    public string CardMetaText => "Planned project · no code yet";

    public string ToolTip => $"{Title}\nThe active plan creates {NewFiles.Count} file{(NewFiles.Count == 1 ? string.Empty : "s")} here; no project owns them yet.";

    public string? StatusBadgeText { get; init; }
    public ArchStatusBadgeKind StatusBadgeKind => ArchStatusBadgeKind.Planned;
    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadgeText);
    public ICommand? StatusBadgeCommand { get; set; }
    public string? StatusBadgeToolTip { get; set; }

    [GenProp]
    private double _cardOpacity = 1.0;

    [GenProp]
    private bool _isSelected;

    public double? SavedX { get; set; }
    public double? SavedY { get; set; }

    public static ArchGhostVertex From(ArchPlannedProject project, double x, double y) => new()
    {
        NodeId = IdPrefix + project.RootPath,
        RootPath = project.RootPath,
        TaskNumbers = project.TaskNumbers,
        NewFiles = project.NewFiles,
        HasProjectMarker = project.HasProjectMarker,
        StatusBadgeText = ArchPlannedProjects.BadgeText(project),
        SavedX = x,
        SavedY = y
    };
}

/// <summary>
/// Linear reading-order entry for the Architecture tab's <c>Linear Spec</c> toggle.
/// </summary>
public sealed record ArchLinearSpecItem(
    string NodeId,
    string KindLabel,
    string Title,
    string Summary,
    string? InvariantNote,
    string? AnchorsSummary,
    string? StalenessLabel,
    string? OutgoingSummary,
    ICommand? FocusCommand);
