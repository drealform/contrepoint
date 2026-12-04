using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using QuikGraph;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Staging.ViewModels.Graph;

[GenViewModel]
public sealed partial class AlternativeVertex : StagingVertexBase
{
    public override string DisplayTitle => Title;

    public string Id { get; init; } = string.Empty;
    public string AlternativeId => Id;
    public string Title { get; init; } = "Alternative Proposal";
    public string Description { get; init; } = string.Empty;
    public string Tradeoffs { get; init; } = string.Empty;
    public bool IsRecommended { get; init; }

    [GenProp]
    private bool _isSelected;

    [GenProp]
    private bool _isLoading;

    // Returns true when all child mutations have received code from Phase 2
    public bool IsLoaded => MutationVertices.Count > 0 && MutationVertices.All(m => m.IsLoaded);

    // Returns true when all non-rejected mutations in this alternative have been applied (or skipped/rejected)
    public bool IsDone => MutationVertices.Count > 0 && MutationVertices.All(m => m.IsApplied || m.IsRejected || m.State == MutationState.Skipped);

    [GenProp]
    [AlsoNotify(nameof(ToggleSubTreeButtonText))]
    [AlsoNotify(nameof(IsExpanded))]
    private bool _isSubTreeExpanded;

    public bool IsExpanded
    {
        get => _isSubTreeExpanded;
        set => IsSubTreeExpanded = value;
    }

    public void NotifyLoadedChanged()
    {
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(IsDone));
    }

    public void NotifyDoneChanged()
    {
        OnPropertyChanged(nameof(IsDone));
    }

    public string ToggleSubTreeButtonText => IsSubTreeExpanded
        ? $"▲ Collapse Branch ({MutationVertices.Count})"
        : $"▼ Expand Branch ({MutationVertices.Count})";

    // All staging vertices in the branch (FileGroupVertex hubs + MutationVertex nodes)
    public List<IStagingVertex> SubTreeVertices { get; } = new();
    
    // Quick-access list strictly for child mutations (for synthesis / loaded status checks)
    public List<MutationVertex> MutationVertices { get; } = new();

    public List<Edge<IStagingVertex>> SubTreeEdges { get; } = new();

    public ICommand? ToggleSubTreeCommand { get; set; }
    public ICommand? SelectAlternativeCommand { get; set; }
    public ICommand? LoadCommand { get; set; }

    public void NotifyLoadedStateChanged()
    {
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(IsDone));
    }

    public void TrackSubTree(
        IEnumerable<IStagingVertex> allVertices, 
        IEnumerable<MutationVertex> mutationVertices, 
        IEnumerable<Edge<IStagingVertex>> edges)
    {
        ArgumentNullException.ThrowIfNull(allVertices);
        ArgumentNullException.ThrowIfNull(mutationVertices);
        ArgumentNullException.ThrowIfNull(edges);

        UnsubscribeFromMutations();

        SubTreeVertices.Clear();
        SubTreeVertices.AddRange(allVertices);

        MutationVertices.Clear();
        MutationVertices.AddRange(mutationVertices);

        SubTreeEdges.Clear();
        SubTreeEdges.AddRange(edges);

        SubscribeToMutations();

        OnPropertyChanged(nameof(ToggleSubTreeButtonText));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(IsDone));
    }

    private void SubscribeToMutations()
    {
        foreach (var m in MutationVertices)
        {
            m.PropertyChanged += OnMutationPropertyChanged;
        }
    }

    private void UnsubscribeFromMutations()
    {
        foreach (var m in MutationVertices)
        {
            m.PropertyChanged -= OnMutationPropertyChanged;
        }
    }

    private void OnMutationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MutationVertex.State) or nameof(MutationVertex.IsRejected) or nameof(MutationVertex.IsLoaded))
        {
            OnPropertyChanged(nameof(IsLoaded));
            OnPropertyChanged(nameof(IsDone));
        }
    }

    public void Unbind()
    {
        UnsubscribeFromMutations();
        ToggleSubTreeCommand = null;
        SelectAlternativeCommand = null;
        LoadCommand = null;
        SubTreeVertices.Clear();
        MutationVertices.Clear();
        SubTreeEdges.Clear();
    }
}