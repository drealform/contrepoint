using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.ViewModels.Manuscript;

[GenViewModel]
public sealed partial class LinearManuscriptCoordinator : ViewModelBase, ILinearManuscriptCoordinator
{
    private readonly IStagingAreaCoordinator _coordinator;
    private readonly IUiDispatcher _dispatcher;

    [GenProp]
    [AlsoNotify(nameof(IsEmptyPlan))]
    private ChangeSetRootVertex? _rootVertex;

    [GenProp]
    private ChallengesHubVertex? _challengesHub;

    [GenProp]
    private AskResponseVertex? _askVertex;

    [GenProp]
    private bool _isConsultation;

    /// <summary>The root of the plan shown in the graph, if any (docs/plan-feature.md, step 1.9e).</summary>
    [GenProp]
    [AlsoNotify(nameof(HasShownPlan))]
    private PlanGoalVertex? _planGoal;

    public bool HasShownPlan => PlanGoal != null;

    /// <summary>The shown plan's challenges and alternatives.</summary>
    public ObservableCollection<ChallengeVertex> PlanChallenges { get; } = new();

    /// <summary>The shown plan's tasks, in order.</summary>
    public ObservableCollection<ManuscriptPlanTask> PlanTasks { get; } = new();

    /// <summary>
    /// The plan's tasks shown above the change set's sections: up to and including the running task while its changes
    /// are shown, otherwise all of them. <see cref="TrailingPlanTasks"/> are the rest, shown below the sections.
    /// </summary>
    public ObservableCollection<ManuscriptPlanTask> LeadingPlanTasks { get; } = new();

    /// <summary>The plan's tasks after the running one, shown below its change set's sections.</summary>
    public ObservableCollection<ManuscriptPlanTask> TrailingPlanTasks { get; } = new();

    /// <summary>
    /// A plan with nothing in it: no notes, no challenge, no alternative, no change. The task stopped before the model
    /// returned its plan (or the answer had none); the Plan Root says so in place of an empty notes card.
    /// </summary>
    public bool IsEmptyPlan =>
        HasPlan && RootVertex is { } root && string.IsNullOrWhiteSpace(root.ArchitecturalNotes) &&
        !HasChallenges && !HasAlternatives && !HasMutations;

    /// <summary>What the Plan Root shows for an <see cref="IsEmptyPlan"/>.</summary>
    public const string EmptyPlanText = "No plan came back: the task was stopped before the model returned one, or its answer had none. Revise runs it again.";

    /// <summary>The change set's sections are the running plan task's, nested under its card.</summary>
    [GenProp]
    private bool _isChangeSetInPlan;

    [GenProp]
    [AlsoNotify(nameof(IsEmptyPlan))]
    private bool _hasPlan;

    [GenProp]
    [AlsoNotify(nameof(IsEmptyPlan))]
    private bool _hasChallenges;

    [GenProp]
    [AlsoNotify(nameof(IsEmptyPlan))]
    private bool _hasAlternatives;

    [GenProp]
    [AlsoNotify(nameof(IsEmptyPlan))]
    private bool _hasMutations;

    [GenProp]
    [AlsoNotify(nameof(ToggleCollapsedChallengesButtonText))]
    private bool _isCollapsedChallengesExpanded;

    public ObservableCollection<IResponseSegment> ConsultationSegments { get; } = new();
    public ObservableCollection<MutationVertex> AllOrderedMutations { get; } = new();
    public ObservableCollection<ChallengeVertex> VisibleChallenges { get; } = new();
    public ObservableCollection<ChallengeVertex> CollapsedChallenges { get; } = new();
    public ObservableCollection<AlternativeVertex> Alternatives { get; } = new();
    public ObservableCollection<ManuscriptAlternativeSection> AlternativeSections { get; } = new();
    public ObservableCollection<ManuscriptFileGroup> FileGroups { get; } = new();

    public int TotalChallengesCount => VisibleChallenges.Count + CollapsedChallenges.Count;
    public bool HasCollapsedChallenges => CollapsedChallenges.Count > 0;

    public string ToggleCollapsedChallengesButtonText => IsCollapsedChallengesExpanded
        ? $"▲ Hide Minor ({CollapsedChallenges.Count})"
        : $"▼ Show Minor ({CollapsedChallenges.Count})";

    public LinearManuscriptCoordinator(
        IStagingAreaCoordinator coordinator,
        IUiDispatcher dispatcher)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        _coordinator.OnMutationQueueStateChanged += RefreshFromCoordinator;
        if (_coordinator is INotifyPropertyChanged notifying) notifying.PropertyChanged += OnCoordinatorPropertyChanged;
        RefreshFromCoordinator();
    }

    // The shown graph changes when a plan is shown or hidden, its tasks change, or a task's changes are expanded.
    private void OnCoordinatorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IStagingAreaCoordinator.StagingGraph)) RefreshFromCoordinator();
    }

    [GenCommand(Name = "ToggleCollapsedChallengesCommand")]
    private void ToggleCollapsedChallenges()
    {
        IsCollapsedChallengesExpanded = !IsCollapsedChallengesExpanded;
    }

    public void RefreshFromCoordinator()
    {
        _dispatcher.Invoke(() =>
        {
            var shown = _coordinator.StagingGraph as StagingGraph;
            RefreshPlan(shown);

            // The change set's sections: the staging area's own graph, unless a plan is shown without it (no task
            // running, or the running task's changes are collapsed). In a plan they follow the running task's card.
            var graph = _coordinator.ChangeSetGraph as StagingGraph;
            var live = graph == null ? null : PlanTasks.FirstOrDefault(t => t.IsLive && t.Vertex.IsExpanded && ReferenceEquals(t.Vertex.ChangeSet, graph));
            SplitPlanTasks(live);
            if (graph == null || (HasShownPlan && live == null))
            {
                ResetAllSections();
                return;
            }

            // 1. Single Consultation (Ask / Architecture / Bug) Node Handling
            AskVertex = graph.Vertices.OfType<AskResponseVertex>().FirstOrDefault();
            IsConsultation = AskVertex != null;

            if (IsConsultation && AskVertex != null)
            {
                ConsultationSegments.Clear();
                if (AskVertex.Segments != null)
                {
                    foreach (var seg in AskVertex.Segments)
                    {
                        if (seg != null)
                        {
                            ConsultationSegments.Add(seg);
                        }
                    }
                }

                // Clear Task/DAG specific sections
                RootVertex = null;
                ChallengesHub = null;
                VisibleChallenges.Clear();
                CollapsedChallenges.Clear();
                Alternatives.Clear();
                DisposeAlternativeSections();
                DisposeFileGroups();
                AllOrderedMutations.Clear();
                HasChallenges = false;
                HasAlternatives = false;
                HasMutations = false;
                HasPlan = false;
                return;
            }

            ConsultationSegments.Clear();

            // 2. Multi-Phase Task Plan Handling
            RootVertex = graph.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault();
            HasPlan = _coordinator.CurrentChangeSet != null || RootVertex != null;
            if (!HasPlan)
            {
                ResetAllSections();
                return;
            }

            if (_coordinator.CurrentChangeSet == null && RootVertex != null)
            {
                ChallengesHub = null;
                VisibleChallenges.Clear();
                CollapsedChallenges.Clear();
                Alternatives.Clear();
                DisposeAlternativeSections();
                DisposeFileGroups();
                AllOrderedMutations.Clear();
                HasChallenges = false;
                HasAlternatives = false;
                HasMutations = false;
                return;
            }

            // § II. Challenges & Proactive Defense Hub
            VisibleChallenges.Clear();
            CollapsedChallenges.Clear();
            ChallengesHub = graph.Vertices.OfType<ChallengesHubVertex>().FirstOrDefault();

            if (ChallengesHub != null)
            {
                var collapsed = ChallengesHub.CollapsedChallenges;
                var activeGraphChallenges = graph.Vertices.OfType<ChallengeVertex>()
                    .Where(c => collapsed == null || !collapsed.Contains(c))
                    .OrderBy(c => c.Index);

                foreach (var c in activeGraphChallenges)
                {
                    VisibleChallenges.Add(c);
                }

                if (collapsed != null)
                {
                    foreach (var c in collapsed.OrderBy(ch => ch.Index))
                    {
                        CollapsedChallenges.Add(c);
                    }
                }
            }
            else
            {
                foreach (var c in graph.Vertices.OfType<ChallengeVertex>().OrderBy(c => c.Index))
                {
                    VisibleChallenges.Add(c);
                }
            }

            HasChallenges = VisibleChallenges.Count > 0 || CollapsedChallenges.Count > 0;
            OnPropertyChanged(nameof(TotalChallengesCount));
            OnPropertyChanged(nameof(HasCollapsedChallenges));
            OnPropertyChanged(nameof(ToggleCollapsedChallengesButtonText));

            // § III. Alternatives & Mutation Topologies
            DisposeAlternativeSections();
            Alternatives.Clear();

            var altHub = graph.Vertices.OfType<AlternativesHubVertex>().FirstOrDefault();
            var alts = altHub?.AllAlternatives ?? graph.Vertices.OfType<AlternativeVertex>().ToList();
            var orderedAlts = alts.OrderByDescending(a => a.IsSelected).ToList();

            foreach (var alt in orderedAlts)
            {
                Alternatives.Add(alt);
            }
            HasAlternatives = Alternatives.Count > 0;

            DisposeFileGroups();
            AllOrderedMutations.Clear();

            int seq = 1;

            if (HasAlternatives)
            {
                foreach (var alt in orderedAlts)
                {
                    var altFileGroups = new List<ManuscriptFileGroup>();
                    var fileGrouping = alt.MutationVertices.GroupBy(FileKey, StringComparer.OrdinalIgnoreCase);
                    foreach (var group in fileGrouping)
                    {
                        foreach (var m in group)
                        {
                            m.SequenceNumber = seq++;
                            AllOrderedMutations.Add(m);
                        }
                        altFileGroups.Add(new ManuscriptFileGroup(group.Key, group));
                    }
                    AlternativeSections.Add(new ManuscriptAlternativeSection(alt, altFileGroups));
                }
            }
            else
            {
                var queue = _coordinator.OrderedMutationQueue.OfType<MutationVertex>().ToList();
                foreach (var m in queue)
                {
                    m.SequenceNumber = seq++;
                    AllOrderedMutations.Add(m);
                }

                // A change without a path must not take the whole manuscript (and the run's end) down with it.
                var groups = queue.GroupBy(FileKey, StringComparer.OrdinalIgnoreCase);
                foreach (var group in groups)
                {
                    FileGroups.Add(new ManuscriptFileGroup(group.Key, group));
                }
            }

            // The by-file section (and its nav button): with alternatives the changes are shown under each
            // alternative instead and FileGroups stays empty.
            HasMutations = FileGroups.Count > 0;
        });
    }

    /// <summary>The group of changes that carry no file path (Phase 1 drops them; this keeps staging alive if one slips by).</summary>
    internal const string NoFilePath = "(no file path)";

    internal static string FileKey(MutationVertex mutation) =>
        string.IsNullOrWhiteSpace(mutation.FilePath) ? NoFilePath : mutation.FilePath;

    private void RefreshPlan(StagingGraph? shown)
    {
        DisposePlanTasks();
        PlanChallenges.Clear();
        PlanGoal = shown?.Vertices.OfType<PlanGoalVertex>().FirstOrDefault();
        if (shown == null || PlanGoal == null) return;

        // The plan's hub hangs from the plan root; a nested change set has its own.
        var hub = shown.OutEdges(PlanGoal).Select(e => e.Target).OfType<ChallengesHubVertex>().FirstOrDefault();
        if (hub != null)
        {
            var shownChallenges = shown.OutEdges(hub).Select(e => e.Target).OfType<ChallengeVertex>();
            foreach (var challenge in shownChallenges.Union(hub.CollapsedChallenges).OrderBy(c => c.Index)) PlanChallenges.Add(challenge);
        }

        // The shown session's change set is the Codex's sections; another live task's (its own session) is listed by file
        // under its card, as a settled one's is.
        var shownChangeSet = _coordinator.ChangeSetGraph;
        foreach (var task in shown.Vertices.OfType<PlanTaskVertex>().OrderBy(t => t.Task.Number))
        {
            bool live = task.Task.IsActive && task.ChangeSet != null && ReferenceEquals(task.ChangeSet, shownChangeSet);
            var item = new ManuscriptPlanTask(task, live, live ? Array.Empty<ManuscriptFileGroup>() : ManuscriptPlanTask.CollectChanges(task), _dispatcher);
            item.ChangesRegrouped += OnPlanTaskChangesRegrouped;
            PlanTasks.Add(item);
        }
    }

    // A card's changes were regrouped in place (its session's graph changed): views that redraw on change redraw.
    private void OnPlanTaskChangesRegrouped() => OnPropertyChanged(nameof(PlanTasks));

    private void SplitPlanTasks(ManuscriptPlanTask? live)
    {
        LeadingPlanTasks.Clear();
        TrailingPlanTasks.Clear();
        IsChangeSetInPlan = live != null;
        bool afterLive = false;
        foreach (var task in PlanTasks)
        {
            (afterLive ? TrailingPlanTasks : LeadingPlanTasks).Add(task);
            afterLive |= ReferenceEquals(task, live);
        }
    }

    private void DisposePlanTasks()
    {
        foreach (var task in PlanTasks)
        {
            task.ChangesRegrouped -= OnPlanTaskChangesRegrouped;
            task.Dispose();
        }

        PlanTasks.Clear();
    }

    private void ResetAllSections()
    {
        RootVertex = null;
        ChallengesHub = null;
        AskVertex = null;
        IsConsultation = false;
        ConsultationSegments.Clear();
        VisibleChallenges.Clear();
        CollapsedChallenges.Clear();
        Alternatives.Clear();
        AllOrderedMutations.Clear();
        DisposeAlternativeSections();
        DisposeFileGroups();
        HasChallenges = false;
        HasAlternatives = false;
        HasMutations = false;
        HasPlan = false;
    }

    private void DisposeAlternativeSections()
    {
        foreach (var sec in AlternativeSections)
        {
            sec.Dispose();
        }
        AlternativeSections.Clear();
    }

    private void DisposeFileGroups()
    {
        foreach (var group in FileGroups)
        {
            group.Dispose();
        }
        FileGroups.Clear();
    }

    /// <summary>
    /// Only app teardown disposes this singleton, and both its DI registrations and MainWindowViewModel call this, so
    /// it runs once. It releases the child view-models' subscriptions but leaves the bound collections alone: teardown
    /// runs off the UI thread, where clearing a collection the closing window still shows throws.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _coordinator.OnMutationQueueStateChanged -= RefreshFromCoordinator;
        if (_coordinator is INotifyPropertyChanged notifying) notifying.PropertyChanged -= OnCoordinatorPropertyChanged;
        foreach (var task in PlanTasks) task.Dispose();
        foreach (var section in AlternativeSections)
        {
            section.Dispose();
        }

        foreach (var group in FileGroups)
        {
            group.Dispose();
        }
    }

    private bool _disposed;
}