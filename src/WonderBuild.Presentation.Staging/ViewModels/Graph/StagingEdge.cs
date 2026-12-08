using System.ComponentModel;
using QuikGraph;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

public sealed class StagingEdge : Edge<IStagingVertex>, INotifyPropertyChanged
{
    private bool _isHidden;
    private bool _isLabelHidden;
    private bool _isSelected;

    /// <summary>
    /// The Architecture tab's id for this edge (a dependency, a divergence or a flow transition); null where an edge
    /// cannot be selected (staging graphs, portal hops, the Files view).
    /// </summary>
    public string? ArchEdgeId { get; init; }

    /// <summary>The Architecture tab selected this edge: it is drawn highlighted and the inspector shows it.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string AccentColor { get; set; } = "#4EC9B0";

    public StagingEdgeKind Kind { get; init; } = StagingEdgeKind.Structure;

    /// <summary>Why the target needs the source; set on <see cref="StagingEdgeKind.Dependency"/> and <see cref="StagingEdgeKind.Divergence"/> edges.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Optional transition/trigger label shown on architecture edges.</summary>
    public string ConditionLabel { get; init; } = string.Empty;

    /// <summary>True for error/fallback/timeout branches on Level 1 behavioral flows.</summary>
    public bool IsErrorBranch { get; init; }

    /// <summary>
    /// True for a Level 1 transition that runs in parallel (the source goes on without waiting): drawn as a hollow double
    /// line, unlike the dashed error and divergence edges.
    /// </summary>
    public bool IsParallel { get; init; }

    /// <summary>True for a <see cref="StagingEdgeKind.Divergence"/> that violates a forbidden Level 0 rule (drawn red).</summary>
    public bool IsForbidden { get; init; }

    /// <summary>
    /// Not drawn for now (the edge stays in the graph). The Architecture tab hides a Level 1 flow's unmapped-call
    /// edges until one of their steps is selected, so the flow itself stays readable.
    /// </summary>
    public bool IsHidden
    {
        get => _isHidden;
        set
        {
            if (_isHidden == value) return;
            _isHidden = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsHidden)));
        }
    }

    /// <summary>
    /// The edge is drawn but its <see cref="ConditionLabel"/> is not for now. The Architecture tab hides a big graph's
    /// labels in All flows until a step they touch is selected.
    /// </summary>
    public bool IsLabelHidden
    {
        get => _isLabelHidden;
        set
        {
            if (_isLabelHidden == value) return;
            _isLabelHidden = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLabelHidden)));
        }
    }

    /// <summary>
    /// Two cards that use each other, drawn as this one edge with an arrowhead at each end (the Architecture tab merges
    /// A → B and B → A, which would otherwise lie on top of each other).
    /// </summary>
    public bool IsTwoWay { get; init; }

    /// <summary>
    /// The projects the edge really runs between, when a card stands for several (an outside group's card in an opened
    /// group): the hover of a merged line names where each count comes from. Null when the cards are the projects.
    /// </summary>
    public string? MemberSourceTitle { get; init; }

    /// <inheritdoc cref="MemberSourceTitle"/>
    public string? MemberTargetTitle { get; init; }

    /// <summary>The references the edge stands for (the Architecture tab's contract names); empty when none.</summary>
    public IReadOnlyList<string> ReferenceNames { get; init; } = System.Array.Empty<string>();

    /// <summary>How strong the link is (an Architecture dependency: its reference count); 0 when it has no weight.</summary>
    public int Weight { get; init; }

    /// <summary>
    /// A plan need the graph already shows through other needs (C needs B and A, B needs A: C → A is implied). It is
    /// hidden (<see cref="IsHidden"/>) and shown faint while a task card it joins is pointed at, so a plan whose tasks
    /// each need all earlier ones reads as one chain.
    /// </summary>
    public bool IsImpliedNeed { get; init; }

    /// <summary>A plan link into a task that ran and was settled: drawn dim and without its moving pulse.</summary>
    public bool IsQuiet { get; init; }

    /// <summary>
    /// A minor link between two busy cards: the Architecture tab hides it (<see cref="IsHidden"/>) until a card it
    /// touches is hovered or selected, and counts it on the cards' badges instead.
    /// </summary>
    public bool IsCollapsible { get; set; }

    public StagingEdge(IStagingVertex source, IStagingVertex target)
        : base(source, target)
    {
    }

    public StagingEdge(IStagingVertex source, IStagingVertex target, string accentColor)
        : base(source, target)
    {
        AccentColor = accentColor;
    }
}
