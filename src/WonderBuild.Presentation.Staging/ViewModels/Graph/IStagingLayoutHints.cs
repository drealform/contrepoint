namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

/// <summary>
/// Layout hints a vertex type defined outside this assembly (the Architecture DAG cards) gives
/// <c>StagingDagLayoutCalculator</c>: its default size, its minimum intrinsic layer and its sibling-order priority.
/// </summary>
public interface IStagingLayoutHints
{
    (double Width, double Height) DefaultLayoutSize { get; }
    int MinimumIntrinsicLayer { get; }
    int DomainTypePriority { get; }
}
