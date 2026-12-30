using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.ViewModels.Manuscript;

/// <summary>
/// A zero-duplication linear container grouping existing MutationVertex instances under their lane: a file, or Manual.
/// </summary>
public sealed class ManuscriptFileGroup : ViewModelBase, IDisposable
{
    /// <summary>The file of changes that carry no path (Phase 1 drops them; this keeps staging alive if one slips by).</summary>
    internal const string NoFilePath = "(no file path)";

    public ChangeLane Lane { get; }

    /// <summary>The lane's file; empty for the Manual lane.</summary>
    public string FilePath => Lane.IsManual || Lane.FilePath.Length > 0 ? Lane.FilePath : NoFilePath;

    public string FileName => Lane.IsManual ? Lane.Name : Path.GetFileName(FilePath);
    public bool HasDirectory => DirectoryPath.Length > 0;
    public string DirectoryPath => Path.GetDirectoryName(FilePath) ?? string.Empty;

    /// <summary>
    /// Direct references to the exact MutationVertex instances managed by the queue and graph.
    /// </summary>
    public ObservableCollection<MutationVertex> Mutations { get; } = new();

    public int TotalCount => Mutations.Count;
    public int AppliedCount => Mutations.Count(m => m.IsApplied);
    public bool IsComplete => TotalCount > 0 && AppliedCount == TotalCount;

    public string ProgressSummaryText => $"{AppliedCount}/{TotalCount} {(Lane.IsManual ? "Done" : "Applied")}";

    /// <summary>The groups of <paramref name="mutations"/>, one per lane, in the order the lanes first appear.</summary>
    public static IEnumerable<ManuscriptFileGroup> ByLane(IEnumerable<MutationVertex> mutations) =>
        mutations.GroupBy(m => m.Lane).Select(g => new ManuscriptFileGroup(g.Key, g));

    public ManuscriptFileGroup(ChangeLane lane, IEnumerable<MutationVertex> mutations)
    {
        ArgumentNullException.ThrowIfNull(mutations);

        Lane = lane;
        foreach (var m in mutations)
        {
            Mutations.Add(m);
            m.PropertyChanged += OnMutationPropertyChanged;
        }
    }

    private void OnMutationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MutationVertex.State) or nameof(MutationVertex.IsApplied))
        {
            OnPropertyChanged(nameof(AppliedCount));
            OnPropertyChanged(nameof(IsComplete));
            OnPropertyChanged(nameof(ProgressSummaryText));
        }
    }

    public void Dispose()
    {
        foreach (var m in Mutations)
        {
            m.PropertyChanged -= OnMutationPropertyChanged;
        }
    }
}