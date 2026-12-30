using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.ViewModels.Manuscript;

/// <summary>
/// One planned task in the Linear Codex (docs/plan-feature.md, step 1.9e): the task's card (the graph's
/// <see cref="PlanTaskVertex"/>) and its changes, by file, while the card's Show changes toggle (shared with the graph) is
/// on: a settled run's saved ones, or the live ones of a task whose session is not the shown one (step 2.4). The shown
/// session's change set is not repeated: it is the Codex's usual sections, placed right after this card.
/// </summary>
public sealed class ManuscriptPlanTask : ViewModelBase, IDisposable
{
    private readonly StagingGraph? _followed;
    private readonly IUiDispatcher? _dispatcher;
    private bool _recollectQueued;
    private bool _disposed;

    /// <param name="dispatcher">
    /// When given and the task is not live, its change set is followed in place: a change added or removed there (a
    /// background session's reject, unreject or alternative) regroups <see cref="SavedChanges"/>.
    /// </param>
    public ManuscriptPlanTask(PlanTaskVertex vertex, bool isLive, IEnumerable<ManuscriptFileGroup> savedChanges, IUiDispatcher? dispatcher = null)
    {
        Vertex = vertex ?? throw new ArgumentNullException(nameof(vertex));
        IsLive = isLive;
        foreach (var group in savedChanges) SavedChanges.Add(group);

        if (dispatcher != null && !isLive && vertex.ChangeSet is { } graph)
        {
            _followed = graph;
            _dispatcher = dispatcher;
            graph.VertexAdded += OnVertexChanged;
            graph.VertexRemoved += OnVertexChanged;
        }
    }

    public PlanTaskVertex Vertex { get; }

    /// <summary>The task is generating or staged in the shown session: its change set is the Codex's sections below the card.</summary>
    public bool IsLive { get; }

    /// <summary>A settled run's saved changes, or a live task's not shown, by file (empty while they load).</summary>
    public ObservableCollection<ManuscriptFileGroup> SavedChanges { get; } = new();

    public bool HasSavedChanges => SavedChanges.Count > 0;

    /// <summary>The saved changes are listed in full; collapsed, only <see cref="SavedChangesText"/> shows.</summary>
    public bool ShowsSavedChanges => HasSavedChanges && Vertex.IsExpanded;

    /// <summary>"5 changes in 2 files", with the ones done by hand named apart: "5 changes in 2 files · 1 by hand".</summary>
    public string SavedChangesText
    {
        get
        {
            var files = SavedChanges.Where(g => !g.Lane.IsManual).ToList();
            int byHand = SavedChanges.Where(g => g.Lane.IsManual).Sum(g => g.TotalCount);
            string inFiles = $"{files.Sum(g => g.TotalCount)} changes in {files.Count} files";
            return byHand == 0 ? inFiles : files.Count == 0 ? $"{byHand} by hand" : $"{inFiles} · {byHand} by hand";
        }
    }

    /// <summary>Raised on the UI thread after <see cref="SavedChanges"/> was regrouped from the followed change set.</summary>
    public event Action? ChangesRegrouped;

    /// <summary>The changes in <paramref name="vertex"/>'s change set, grouped by file.</summary>
    internal static IReadOnlyList<ManuscriptFileGroup> CollectChanges(PlanTaskVertex vertex)
    {
        if (vertex.ChangeSet is not { } changeSet) return Array.Empty<ManuscriptFileGroup>();
        return ManuscriptFileGroup.ByLane(changeSet.Vertices.OfType<MutationVertex>()
            .Where(m => m.IsManual || !string.IsNullOrWhiteSpace(m.FilePath))).ToList();
    }

    // Several changes come and go together (an alternative's subtree): one regroup for the batch.
    private void OnVertexChanged(IStagingVertex vertex)
    {
        if (vertex is not MutationVertex || _recollectQueued || _disposed) return;
        _recollectQueued = true;
        _ = _dispatcher!.InvokeAsync(Recollect);
    }

    private void Recollect()
    {
        _recollectQueued = false;
        if (_disposed) return;

        foreach (var group in SavedChanges) group.Dispose();
        SavedChanges.Clear();
        foreach (var group in CollectChanges(Vertex)) SavedChanges.Add(group);
        OnPropertyChanged(nameof(HasSavedChanges));
        OnPropertyChanged(nameof(ShowsSavedChanges));
        OnPropertyChanged(nameof(SavedChangesText));
        ChangesRegrouped?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_followed != null)
        {
            _followed.VertexAdded -= OnVertexChanged;
            _followed.VertexRemoved -= OnVertexChanged;
        }

        foreach (var group in SavedChanges) group.Dispose();
    }
}
