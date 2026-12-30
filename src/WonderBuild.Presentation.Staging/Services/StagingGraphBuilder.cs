using System.Windows.Input;
using QuikGraph;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;

namespace WonderBuild.Presentation.Staging.Services;

public sealed class StagingGraphBuilder(IUserSettingsSource settings) : IStagingGraphBuilder
{
    private readonly IUserSettingsSource _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    public (StagingGraph Graph, List<MutationVertex> Mutations) BuildGraph(
        ChangeSet plan,
        IMutationGraphActionHandler actionHandler)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(actionHandler);

        var graph = new StagingGraph();
        var mutations = new List<MutationVertex>();
        // Target files outside the run's scope: their file cards carry a muted hint (never a block).
        IReadOnlySet<string>? outOfScope = plan.OutOfScopeFiles is { Count: > 0 } files
            ? new HashSet<string>(files, StringComparer.OrdinalIgnoreCase)
            : null;
        var mutationLookup = new Dictionary<ScopedMutationId, MutationVertex>();

        var root = new ChangeSetRootVertex
        {
            // A live change set can be revised; a saved one is shown for reference only.
            Revision = actionHandler.IsReadOnly ? null : new ChangeSetRevisionNote(actionHandler.RequestRevision),
            AskCommand = actionHandler.IsReadOnly ? null : new RelayCommand(() => actionHandler.RequestQuickAsk(null)),
            RegenerateCommand = actionHandler.IsReadOnly ? null : new RelayCommand(() => actionHandler.RequestRegenerate(false)),
            RegenerateWithoutEarlierChangesCommand = actionHandler.IsReadOnly ? null : new RelayCommand(() => actionHandler.RequestRegenerate(true)),
            ArmNextCommand = actionHandler.IsReadOnly ? null : new AsyncRelayCommand(actionHandler.ArmNextAsync),
            GlobalChallengeLevel = plan.ChallengeLevel,
            ArchitecturalNotes = plan.ArchitecturalNotes,
            CopyArchitecturalNotesCommand = new AsyncRelayCommand(() => actionHandler.CopyTextAsync(plan.ArchitecturalNotes ?? string.Empty)),
            HasIncompleteContext = plan.HasIncompleteContext,
            MissingFilesSummary = plan.MissingFilesSummary,
            HydratedFiles = plan.HydratedFiles ?? Array.Empty<string>()
        };
        root.ShowHydrationFilesCommand = new RelayCommand(() => actionHandler.ShowHydrationFiles(root.HydratedFiles), () => root.HasHydratedFiles);
        graph.AddVertex(root);

        // 1. Challenges Layer: Push back adds the challenge to the change set's revision note.
        BuildChallengesLayer(graph, root, plan.Challenges,
            challenge => new ChallengeAction(
                root.Revision is { } revision ? new RelayCommand(() => revision.AddChallenge(challenge.Description)) : null,
                "Push back"),
            _settings.Current);

        // 2. Alternatives & Mutation Layers
        if (plan.Alternatives is { Count: > 0 })
        {
            if (plan.Alternatives.Count > 1)
            {
                BuildAlternativesLayer(
                    graph,
                    root,
                    plan.Alternatives,
                    mutationLookup,
                    mutations,
                    actionHandler,
                    outOfScope);
            }
            else
            {
                var singleAlt = plan.Alternatives[0];
                if (singleAlt.Targets is { Count: > 0 })
                {
                    AttachTargetChanges(
                        graph,
                        root,
                        singleAlt.Targets,
                        ScopedMutationId.DirectScope,
                        mutationLookup,
                        mutations,
                        actionHandler,
                        outOfScope);
                }
            }
        }
        else if (plan.DirectTargets is { Count: > 0 })
        {
            AttachTargetChanges(
                graph,
                root,
                plan.DirectTargets,
                ScopedMutationId.DirectScope,
                mutationLookup,
                mutations,
                actionHandler,
                outOfScope);
        }

        root.LoadUnloadedMutationsCommand = new AsyncRelayCommand(actionHandler.LoadUnloadedActiveMutationsAsync);
        int initialUnloaded = mutations.Count(m => !m.IsLoaded && !m.IsSynthesizing && m.State != MutationState.Error);
        root.UpdateUnloadedMutationsState(initialUnloaded);
        root.RetryFailedMutationsCommand = new AsyncRelayCommand(actionHandler.RetryFailedMutationsAsync);
        root.FailedMutationsCount = mutations.Count(Coordination.SynthesisResults.IsFailed);

        return (graph, mutations);
    }

    /// <summary>A challenge's action button: what it does (none on a read-only graph) and its label.</summary>
    internal sealed record ChallengeAction(ICommand? Command, string Label, ChallengePassToTasks? PassToTasks = null);

    /// <summary>
    /// A plan challenge's pass-to-tasks choice: whether it is passed now, whether that can still change, and how to
    /// change it.
    /// </summary>
    internal sealed record ChallengePassToTasks(bool IsPassed, bool CanChange, Action<bool> Set);

    /// <summary>
    /// The challenges hub under <paramref name="root"/>, with the challenges below the collapse threshold hidden behind
    /// it. Shared by a task's change set and a plan's root. A caller that rebuilds the layer (the plan's root, on every
    /// recompose) passes <paramref name="showMinor"/> and <paramref name="showMinorChanged"/> to keep the user's choice.
    /// </summary>
    internal static void BuildChallengesLayer(
        StagingGraph graph,
        IStagingVertex root,
        IReadOnlyList<PlanChallenge> challenges,
        Func<PlanChallenge, ChallengeAction> actionFor,
        UserSettings settings,
        bool showMinor = false,
        Action<bool>? showMinorChanged = null)
    {
        if (challenges is not { Count: > 0 }) return;

        var hub = new ChallengesHubVertex
        {
            TotalChallengesCount = challenges.Count,
            CriticalCount = challenges.Count(c => string.Equals(c.Severity, "Critical", StringComparison.OrdinalIgnoreCase)),
            MajorCount = challenges.Count(c => string.Equals(c.Severity, "Major", StringComparison.OrdinalIgnoreCase)),
            MinorCount = challenges.Count(c => string.Equals(c.Severity, "Minor", StringComparison.OrdinalIgnoreCase)),
            IsCollapsedExpanded = false
        };

        void ShowCollapsed(bool show)
        {
            hub.IsCollapsedExpanded = show;
            foreach (var item in hub.CollapsedChallenges)
            {
                if (show && !graph.ContainsVertex(item))
                {
                    graph.AddVertex(item);
                    graph.AddEdge(new StagingEdge(hub, item));
                }
                else if (!show && graph.ContainsVertex(item))
                {
                    graph.RemoveVertex(item);
                }
            }
        }

        hub.ToggleCollapsedCommand = new RelayCommand(() =>
        {
            ShowCollapsed(!hub.IsCollapsedExpanded);
            showMinorChanged?.Invoke(hub.IsCollapsedExpanded);
        });

        graph.AddVertex(hub);
        graph.AddEdge(new StagingEdge(root, hub));

        for (int i = 0; i < challenges.Count; i++)
        {
            var challenge = challenges[i];
            Enum.TryParse<ChallengeSeverity>(challenge.Severity, true, out var parsedSeverity);

            var action = actionFor(challenge);
            var challengeVertex = new ChallengeVertex
            {
                Index = i + 1,
                Category = challenge.Category,
                Severity = parsedSeverity,
                Description = challenge.Description,
                SparCommand = action.Command,
                SparLabel = action.Label,
                OffersPassToTasks = action.PassToTasks != null,
                CanChangePassToTasks = action.PassToTasks?.CanChange ?? false,
                IsPassedToTasks = action.PassToTasks?.IsPassed ?? false
            };

            if (action.PassToTasks is { } pass)
            {
                var vertex = challengeVertex;
                vertex.TogglePassToTasksCommand = new RelayCommand(
                    () =>
                    {
                        bool next = !vertex.IsPassedToTasks;
                        pass.Set(next);
                        vertex.IsPassedToTasks = next;
                    },
                    () => pass.CanChange);
            }

            if (parsedSeverity <= settings.DefaultCollapseSeverityThreshold)
            {
                hub.CollapsedChallenges.Add(challengeVertex);
            }
            else
            {
                graph.AddVertex(challengeVertex);
                graph.AddEdge(new StagingEdge(hub, challengeVertex));
            }
        }

        if (showMinor) ShowCollapsed(true);
    }

    private const string DependencyEdgeColor = "#E5C07B";

    /// <summary>One scope's vertices and the edges that are not thread edges (threads are derived by <see cref="FileThreads"/>).</summary>
    private sealed record ScopeChanges(
        List<IStagingVertex> Vertices,
        List<FileGroupVertex> Files,
        List<MutationVertex> QueueOrder,
        List<StagingEdge> Edges);

    private void AttachTargetChanges(
        StagingGraph graph,
        IStagingVertex parentNode,
        IReadOnlyList<MutationTarget> targets,
        string scopeId,
        Dictionary<ScopedMutationId, MutationVertex> lookup,
        List<MutationVertex> orderedQueue,
        IMutationGraphActionHandler actionHandler,
        IReadOnlySet<string>? outOfScope = null)
    {
        var scope = BuildScope(parentNode, targets, scopeId, lookup, actionHandler, isBranchActive: true, isSynthesizing: true, outOfScope);
        if (scope == null) return;

        // The graph threads changes through their file; the queue (focus view, Linear Codex) keeps the execution order.
        orderedQueue.AddRange(scope.QueueOrder);
        foreach (var vertex in scope.Vertices) graph.AddVertex(vertex);
        foreach (var edge in scope.Edges) graph.AddEdge(edge);
        foreach (var file in scope.Files) FileThreads.Relink(graph, file);
    }

    /// <summary>
    /// Builds a scope's lanes and changes: each file, and the Manual lane, under <paramref name="parentNode"/> (Structure),
    /// its changes in apply order in <see cref="FileGroupVertex.Mutations"/>, and one Dependency edge per prerequisite in
    /// another lane. The lanes stand in the order their first changes are applied in.
    /// </summary>
    private ScopeChanges? BuildScope(
        IStagingVertex parentNode,
        IReadOnlyList<MutationTarget>? targets,
        string scopeId,
        Dictionary<ScopedMutationId, MutationVertex> lookup,
        IMutationGraphActionHandler actionHandler,
        bool isBranchActive,
        bool isSynthesizing,
        IReadOnlySet<string>? outOfScope = null)
    {
        if (targets is not { Count: > 0 }) return null;

        var sortedTargets = MutationDagOrderResolver.ResolveExecutionOrder(targets);
        var scope = new ScopeChanges(new List<IStagingVertex>(), new List<FileGroupVertex>(), new List<MutationVertex>(), new List<StagingEdge>());
        var byId = new Dictionary<string, (MutationTarget Target, MutationVertex Vertex)>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in sortedTargets.GroupBy(LaneOf))
        {
            var fileVertex = new FileGroupVertex
            {
                Lane = group.Key,
                BlockDescription = string.Join("; ", group.Select(g => g.Description).Distinct()),
                IsBranchActive = isBranchActive,
                ThreadColorHex = group.Key.IsManual ? FileThreadPalette.Manual : FileThreadPalette.ColorFor(scope.Files.Count),
                IsOutsideScope = !group.Key.IsManual && outOfScope?.Contains(group.Key.FilePath) == true
            };
            scope.Files.Add(fileVertex);
            scope.Vertices.Add(fileVertex);
            scope.Edges.Add(new StagingEdge(parentNode, fileVertex));

            foreach (var target in group)
            {
                var scopedId = new ScopedMutationId(scopeId, target.Id);
                var mutation = CreateMutationVertex(target, scopedId, actionHandler, fileVertex.ThreadColorHex, isSynthesizing);
                mutation.IsBranchActive = isBranchActive;
                lookup[scopedId] = mutation;
                if (!string.IsNullOrWhiteSpace(target.Id)) byId[target.Id] = (target, mutation);
                fileVertex.Mutations.Add(mutation);
                scope.Vertices.Add(mutation);
            }
            fileVertex.RefreshManualSummary();
        }

        AppendInExecutionOrder(scope.QueueOrder, sortedTargets, scopeId, lookup);
        AddDependencyEdges(sortedTargets, byId, scope);
        return scope;
    }

    /// <summary>
    /// One Dependency edge per prerequisite in another lane of the scope; the order within one is its thread. A line
    /// already implied by other needs, or folded into the card's "depends on N more" chip, is hidden until a card it joins is
    /// pointed at (<see cref="NeedLines"/>). Every change also keeps its full list of needs for its tooltip.
    /// </summary>
    private static void AddDependencyEdges(
        IReadOnlyList<MutationTarget> sortedTargets,
        Dictionary<string, (MutationTarget Target, MutationVertex Vertex)> byId,
        ScopeChanges scope)
    {
        // Reachability follows every need, same-file ones included, though those get no line.
        var needsOf = byId.Values.ToDictionary(e => e.Vertex, e => PrerequisitesOf(e.Target, e.Vertex, byId).Select(p => p.Vertex).ToList());
        var reach = new NeedLines.Reach<MutationVertex>(needsOf);
        var applyOrder = new Dictionary<MutationVertex, int>();
        for (int i = 0; i < scope.QueueOrder.Count; i++) applyOrder.TryAdd(scope.QueueOrder[i], i);

        foreach (var target in sortedTargets)
        {
            if (target.DependsOn is not { Count: > 0 } || string.IsNullOrWhiteSpace(target.Id)) continue;
            if (!byId.TryGetValue(target.Id, out var dependent)) continue;

            var prerequisites = PrerequisitesOf(target, dependent.Vertex, byId);
            dependent.Vertex.Needs = prerequisites.Select(p => new MutationNeed(p.Vertex, NeededSymbols(p.Target, target))).ToList();

            var crossLane = prerequisites.Where(p => p.Vertex.Lane != dependent.Vertex.Lane).ToList();
            var lines = NeedLines.Classify(
                prerequisites.Select(p => p.Vertex).ToList(),
                crossLane.Select(p => p.Vertex).ToList(),
                reach,
                need => applyOrder.TryGetValue(need, out int order) ? order : -1);

            for (int i = 0; i < crossLane.Count; i++)
            {
                var prerequisite = crossLane[i];
                var line = lines[i];
                var edge = new StagingEdge(prerequisite.Vertex, dependent.Vertex, DependencyEdgeColor)
                {
                    Kind = StagingEdgeKind.Dependency,
                    Reason = $"depends on {NeededSymbols(prerequisite.Target, target)}",
                    IsImpliedNeed = line.IsImplied,
                    IsFoldedNeed = line.IsFolded,
                    IsHidden = line.IsHoverOnly
                };
                prerequisite.Vertex.DependencyEdges.Add(edge);
                dependent.Vertex.DependencyEdges.Add(edge);
                scope.Edges.Add(edge);
            }
            dependent.Vertex.FoldedNeedCount = lines.Count(l => l.IsFolded);
        }

        foreach (var (_, vertex) in byId.Values) vertex.HoverCommand = NeedLines.HoverCommand(vertex.DependencyEdges);
    }

    private static ChangeLane LaneOf(MutationTarget target) => ChangeLane.Of(target.Action, target.FilePath);

    /// <summary>The changes of the scope <paramref name="target"/> needs, each once, itself and unknown ids left out.</summary>
    private static List<(MutationTarget Target, MutationVertex Vertex)> PrerequisitesOf(
        MutationTarget target,
        MutationVertex vertex,
        Dictionary<string, (MutationTarget Target, MutationVertex Vertex)> byId)
    {
        var prerequisites = new List<(MutationTarget Target, MutationVertex Vertex)>();
        foreach (var depId in (target.DependsOn ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!byId.TryGetValue(depId, out var prerequisite)) continue;
            if (ReferenceEquals(prerequisite.Vertex, vertex) || prerequisites.Any(p => ReferenceEquals(p.Vertex, prerequisite.Vertex))) continue;
            prerequisites.Add(prerequisite);
        }
        return prerequisites;
    }

    /// <summary>What <paramref name="dependent"/> uses of <paramref name="prerequisite"/>; the prerequisite's own symbol when neither says.</summary>
    private static string NeededSymbols(MutationTarget prerequisite, MutationTarget dependent)
    {
        var consumed = new HashSet<string>(dependent.Consumes ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var shared = (prerequisite.Provides ?? Array.Empty<string>())
            .Where(consumed.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return shared.Count > 0 ? string.Join(", ", shared) : prerequisite.TargetSymbol;
    }

    private void BuildAlternativesLayer(
        StagingGraph graph,
        ChangeSetRootVertex root,
        IReadOnlyList<PlanAlternative> alternatives,
        Dictionary<ScopedMutationId, MutationVertex> lookup,
        List<MutationVertex> orderedQueue,
        IMutationGraphActionHandler actionHandler,
        IReadOnlySet<string>? outOfScope = null)
    {
        var recAlt = alternatives.FirstOrDefault(a => a.IsRecommended) ?? alternatives[0];

        var hub = new AlternativesHubVertex
        {
            TotalAlternativesCount = alternatives.Count,
            RecommendedTitle = recAlt.Title,
            IsExpanded = true
        };

        var altVertices = new List<AlternativeVertex>();
        hub.ToggleCommand = new RelayCommand(() =>
        {
            hub.IsExpanded = !hub.IsExpanded;
            var nonRecommendedAlts = altVertices.Where(a => !a.IsRecommended).ToList();

            if (hub.IsExpanded)
            {
                foreach (var alt in nonRecommendedAlts)
                {
                    if (!graph.ContainsVertex(alt))
                    {
                        graph.AddVertex(alt);
                        graph.AddEdge(new StagingEdge(hub, alt));
                    }

                    if (alt.IsSubTreeExpanded) StagingGraphMutationManipulator.AddAlternativeSubTree(graph, alt);
                }
            }
            else
            {
                foreach (var alt in nonRecommendedAlts)
                {
                    StagingGraphMutationManipulator.CollapseAlternativeSubTree(graph, alt);
                    if (graph.ContainsVertex(alt)) graph.RemoveVertex(alt);
                }
            }
        });

        graph.AddVertex(hub);
        graph.AddEdge(new StagingEdge(root, hub));

        foreach (var alt in alternatives)
        {
            bool isPrimary = ReferenceEquals(alt, recAlt) || string.Equals(alt.Id, recAlt.Id, StringComparison.OrdinalIgnoreCase);

            var altVertex = new AlternativeVertex
            {
                Id = alt.Id,
                Title = alt.Title,
                Description = alt.Description,
                IsRecommended = alt.IsRecommended,
                IsSelected = isPrimary,
                IsLoading = isPrimary,
                IsSubTreeExpanded = true
            };

            altVertex.ToggleSubTreeCommand = new RelayCommand(() =>
            {
                altVertex.IsSubTreeExpanded = !altVertex.IsSubTreeExpanded;
                if (altVertex.IsSubTreeExpanded) StagingGraphMutationManipulator.AddAlternativeSubTree(graph, altVertex);
                else StagingGraphMutationManipulator.CollapseAlternativeSubTree(graph, altVertex);
            });

            altVertex.LoadCommand = new AsyncRelayCommand(() => actionHandler.LoadAlternativeBranchAsync(altVertex, alt));
            altVertices.Add(altVertex);
            hub.AllAlternatives.Add(altVertex);

            graph.AddVertex(altVertex);
            graph.AddEdge(new StagingEdge(hub, altVertex));

            AttachAlternativeTargetChanges(
                graph,
                altVertex,
                alt.Targets,
                lookup,
                orderedQueue,
                startExpanded: true,
                isBranchActive: isPrimary,
                actionHandler,
                outOfScope);
        }
    }

    private void AttachAlternativeTargetChanges(
        StagingGraph graph,
        AlternativeVertex altVertex,
        IReadOnlyList<MutationTarget>? targets,
        Dictionary<ScopedMutationId, MutationVertex> lookup,
        List<MutationVertex> orderedQueue,
        bool startExpanded,
        bool isBranchActive,
        IMutationGraphActionHandler actionHandler,
        IReadOnlySet<string>? outOfScope = null)
    {
        var scope = BuildScope(altVertex, targets, altVertex.Id, lookup, actionHandler, isBranchActive, isSynthesizing: isBranchActive && startExpanded, outOfScope);
        if (scope == null) return;

        // The branch's queue keeps the execution order, not the file grouping of the graph.
        if (isBranchActive) orderedQueue.AddRange(scope.QueueOrder);

        altVertex.TrackSubTree(scope.Vertices, scope.QueueOrder, scope.Edges);
        if (startExpanded) StagingGraphMutationManipulator.AddAlternativeSubTree(graph, altVertex);
    }

    private MutationVertex CreateMutationVertex(
        MutationTarget target,
        ScopedMutationId scopedId,
        IMutationGraphActionHandler actionHandler,
        string fileColorHex,
        bool isSynthesizing)
    {
        bool needsNoCode = target.Action.NeedsNoCode();

        bool isReadOnly = actionHandler.IsReadOnly;
        var vertex = new MutationVertex
        {
            Id = target.Id,
            ScopeId = scopedId.ScopeId,
            FilePath = target.FilePath,
            FileColorHex = fileColorHex,
            Description = target.Description,
            Action = target.Action,
            TargetSymbol = target.TargetSymbol,
            SearchAnchor = target.SearchAnchor,
            ChallengeLevel = target.ChallengeLevel,
            Kind = target.Kind,
            IsReadOnly = isReadOnly,
            IsDetailExpanded = MutationKinds.ShouldAutoExpand(target.Kind, _settings.Current.DefaultMutationExpandThreshold),
            DependsOn = target.DependsOn ?? Array.Empty<string>(),
            State = MutationState.Pending,
            ReplacementCode = needsNoCode ? string.Empty : null,
            IsSynthesizing = !needsNoCode && isSynthesizing,
            ApproveCommand = isReadOnly ? null : new AsyncRelayCommand(() => actionHandler.ApplyMutationAsync(scopedId)),
            DirectApplyCommand = isReadOnly ? null : new AsyncRelayCommand(() => actionHandler.DirectApplyMutationAsync(scopedId)),
            DisarmCommand = isReadOnly ? null : new AsyncRelayCommand(() => actionHandler.DisarmMutationAsync(scopedId)),
            MarkDoneCommand = isReadOnly ? null : new AsyncRelayCommand(() => actionHandler.MarkDoneMutationAsync(scopedId)),
            LocateAgainCommand = isReadOnly ? null : new AsyncRelayCommand(() => actionHandler.ApplyMutationAsync(scopedId)),
            RejectCommand = isReadOnly ? null : new RelayCommand(() => actionHandler.RejectMutation(scopedId)),
            RetryCommand = isReadOnly ? null : new AsyncRelayCommand(() => actionHandler.RetryMutationAsync(scopedId)),
            ViewRawOutputCommand = new RelayCommand(() => actionHandler.ShowRawOutput(scopedId)),
            AskCommand = isReadOnly ? null : new RelayCommand(() => actionHandler.RequestQuickAsk(scopedId))
        };
        vertex.ToggleBookmarkCommand = new RelayCommand(() => actionHandler.ToggleBookmark(vertex));
        vertex.CopyStepsCommand = new AsyncRelayCommand(() => actionHandler.CopyTextAsync(vertex.ReplacementCode ?? string.Empty));
        vertex.ToggleResumeStepCommand = new RelayCommand<int>(step => actionHandler.ToggleResumeStep(vertex, step));
        vertex.InspectCommand = new RelayCommand(() => actionHandler.InspectMutation(vertex));
        vertex.ShowInEditorCommand = isReadOnly || vertex.IsManual ? null : new RelayCommand(() => actionHandler.ShowAppliedInEditor(vertex));
        return vertex;
    }

    /// <summary>Adds the targets' vertices to <paramref name="queue"/> in the order of <paramref name="sortedTargets"/>.</summary>
    private static void AppendInExecutionOrder(
        List<MutationVertex> queue,
        IEnumerable<MutationTarget> sortedTargets,
        string scopeId,
        Dictionary<ScopedMutationId, MutationVertex> lookup)
    {
        foreach (var target in sortedTargets)
        {
            if (lookup.TryGetValue(new ScopedMutationId(scopeId, target.Id), out var vertex)) queue.Add(vertex);
        }
    }
}