using System;
using System.Collections.Generic;
using System.Linq;
using GraphShape.Algorithms.Layout;
using QuikGraph;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Brain.Wpf.Views;

/// <summary>
/// GraphShape's standard layout algorithms plus <see cref="StagingTreeAlgorithmType"/>, which needs neither overlap
/// removal nor edge routing: the calculator never overlaps cards and edges are drawn straight between them.
/// Holds the staging-tree orientation state; the view sets it on the UI thread and each layout reports back the
/// orientation it chose, so the next layout starts from it.
/// </summary>
public sealed class StagingLayoutAlgorithmFactory : ILayoutAlgorithmFactory<IStagingVertex, Edge<IStagingVertex>, StagingGraph>
{
    public const string StagingTreeAlgorithmType = "StagingTree";

    private readonly StandardLayoutAlgorithmFactory<IStagingVertex, Edge<IStagingVertex>, StagingGraph> _standardFactory = new();
    private readonly string[] _algorithmTypes;
    private readonly Action<StagingLayoutOrientation>? _orientationChanged;
    private readonly Action<IReadOnlyDictionary<IStagingVertex, double>>? _layerFarEdgesChanged;

    /// <param name="orientationChanged">Told whenever the shown orientation changes (the edge geometry follows it).</param>
    /// <param name="layerFarEdgesChanged">Told after each staging-tree layout where every vertex's layer ends.</param>
    public StagingLayoutAlgorithmFactory(
        Action<StagingLayoutOrientation>? orientationChanged = null,
        Action<IReadOnlyDictionary<IStagingVertex, double>>? layerFarEdgesChanged = null)
    {
        _orientationChanged = orientationChanged;
        _layerFarEdgesChanged = layerFarEdgesChanged;
        _algorithmTypes = _standardFactory.AlgorithmTypes.Append(StagingTreeAlgorithmType).ToArray();
    }

    public IEnumerable<string> AlgorithmTypes => _algorithmTypes;

    /// <summary>The orientation currently shown; the next staging-tree layout starts from it.</summary>
    public StagingLayoutOrientation Orientation { get; private set; } = StagingDagLayoutCalculator.ViewOrientation;

    /// <summary>When true the next staging-tree layout may switch orientation to fit <see cref="FitViewportWidth"/> x <see cref="FitViewportHeight"/>.</summary>
    public bool AllowOrientationChange { get; set; }

    public double FitViewportWidth { get; private set; }

    public double FitViewportHeight { get; private set; }

    public void ResetOrientation() => SetOrientation(StagingDagLayoutCalculator.ViewOrientation);

    /// <summary>The next staging-tree layout starts from <paramref name="orientation"/> (the user's pick, or a task's saved one).</summary>
    public void SetOrientation(StagingLayoutOrientation orientation) => OnOrientationChosen(orientation);

    /// <summary>The viewport the layout should fit, in unscaled layout units with the fit margin already taken off.</summary>
    public void SetFitViewport(double width, double height)
    {
        FitViewportWidth = Math.Max(0.0, width);
        FitViewportHeight = Math.Max(0.0, height);
    }

    public ILayoutAlgorithm<IStagingVertex, Edge<IStagingVertex>, StagingGraph> CreateAlgorithm(
        string algorithmType,
        ILayoutContext<IStagingVertex, Edge<IStagingVertex>, StagingGraph> context,
        ILayoutParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsStagingTree(algorithmType))
        {
            return _standardFactory.CreateAlgorithm(algorithmType, context, parameters);
        }

        if (context.Sizes == null)
        {
            throw new InvalidOperationException($"{StagingTreeAlgorithmType} layout requires the measured vertex sizes.");
        }

        return new StagingTreeLayoutAlgorithm(
            context.Graph,
            context.Positions,
            context.Sizes,
            new StagingTreeLayoutOptions(Orientation, AllowOrientationChange, FitViewportWidth, FitViewportHeight),
            OnOrientationChosen,
            farEdges => _layerFarEdgesChanged?.Invoke(farEdges));
    }

    public ILayoutParameters CreateParameters(string algorithmType, ILayoutParameters parameters)
    {
        return IsStagingTree(algorithmType) ? null! : _standardFactory.CreateParameters(algorithmType, parameters);
    }

    public bool IsValidAlgorithm(string algorithmType)
    {
        return IsStagingTree(algorithmType) || _standardFactory.IsValidAlgorithm(algorithmType);
    }

    public string GetAlgorithmType(ILayoutAlgorithm<IStagingVertex, Edge<IStagingVertex>, StagingGraph> algorithm)
    {
        return algorithm is StagingTreeLayoutAlgorithm ? StagingTreeAlgorithmType : _standardFactory.GetAlgorithmType(algorithm);
    }

    public bool NeedEdgeRouting(string algorithmType)
    {
        return !IsStagingTree(algorithmType) && _standardFactory.NeedEdgeRouting(algorithmType);
    }

    public bool NeedOverlapRemoval(string algorithmType)
    {
        return !IsStagingTree(algorithmType) && _standardFactory.NeedOverlapRemoval(algorithmType);
    }

    private void OnOrientationChosen(StagingLayoutOrientation orientation)
    {
        if (Orientation == orientation) return;
        Orientation = orientation;
        _orientationChanged?.Invoke(orientation);
    }

    private static bool IsStagingTree(string algorithmType)
    {
        return string.Equals(algorithmType, StagingTreeAlgorithmType, StringComparison.Ordinal);
    }
}
