using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.ViewModels.Manuscript;

/// <summary>
/// A zero-duplication linear container grouping existing MutationVertex instances under an authoritative file path.
/// </summary>
public sealed class ManuscriptFileGroup : ViewModelBase, IDisposable
{
    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string DirectoryPath => Path.GetDirectoryName(FilePath) ?? string.Empty;

    /// <summary>
    /// Direct references to the exact MutationVertex instances managed by the queue and graph.
    /// </summary>
    public ObservableCollection<MutationVertex> Mutations { get; } = new();

    public int TotalCount => Mutations.Count;
    public int AppliedCount => Mutations.Count(m => m.IsApplied);
    public bool IsComplete => TotalCount > 0 && AppliedCount == TotalCount;

    public string ProgressSummaryText => $"{AppliedCount}/{TotalCount} Applied";

    public ManuscriptFileGroup(string filePath, IEnumerable<MutationVertex> mutations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(mutations);

        FilePath = filePath;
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