using WonderBuild.Core.History;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

public sealed class StagingAreaCoordinatorViewModelTests
{
    private static StagingAreaCoordinatorViewModel CreateCoordinator()
    {
        var sp = PresentationHost.Create();
        return sp.GetRequiredService<StagingAreaCoordinatorViewModel>();
    }

    private static void AssertActiveBranch(AlternativeVertex alt, bool active)
    {
        Assert.Equal(active, alt.IsSelected);
        Assert.Equal(active, alt.SubTreeVertices.OfType<FileGroupVertex>().Single().IsBranchActive);
        Assert.Equal(active, alt.MutationVertices.Single().IsBranchActive);
    }

    [Fact]
    public void ActivateVertex_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => CreateCoordinator().ActivateVertex(null!));
    }

    [Theory]
    [InlineData(null, false)]                // unloaded: no code to focus
    [InlineData("void Process() {}", true)]  // loaded: raises focus
    public void Activating_a_mutation_asks_for_focus_only_once_its_code_is_loaded(string? code, bool raisesFocus)
    {
        var coordinator = CreateCoordinator();
        IMutationVertexProjection? focusedVertex = null;
        coordinator.MutationFocusRequested += v => focusedVertex = v;
        var vertex = new MutationVertex { Id = "m1", TargetSymbol = "Process", ReplacementCode = code };

        coordinator.ActivateVertex(vertex);

        Assert.Same(raisesFocus ? vertex : null, focusedVertex);
    }

    [Fact]
    public void Activating_a_non_mutation_vertex_toggles_its_read_state()
    {
        var coordinator = CreateCoordinator();
        var fileGroup = new FileGroupVertex { FilePath = "src/Engine.cs" };
        Assert.False(fileGroup.IsRead);
        coordinator.ActivateVertex(fileGroup);
        Assert.True(fileGroup.IsRead);
        coordinator.ActivateVertex(fileGroup);
        Assert.False(fileGroup.IsRead);
    }
    [Fact]
    public void Pushing_back_on_a_challenge_adds_it_to_the_change_sets_revision_note_once()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder()
            .WithChallenge("Risk", "The cache is not thread-safe.", "Major")
            .WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A"))
            .Build());
        var root = coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        var challenge = coordinator.StagingGraph.Vertices.OfType<ChallengeVertex>().SingleOrDefault()
            ?? coordinator.StagingGraph.Vertices.OfType<ChallengesHubVertex>().Single().CollapsedChallenges.Single();
        root.Revision!.Note = "Keep it small.";
        Assert.False(root.Revision.IsOpen); // closed behind "Revise…" until opened

        Assert.Equal("Push back", challenge.SparLabel);
        challenge.SparCommand!.Execute(null);
        Assert.True(root.Revision.IsOpen); // Push back opens it
        challenge.SparCommand.Execute(null); // the same challenge again adds nothing

        Assert.StartsWith("Keep it small. About the challenge", root.Revision.Note);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(root.Revision.Note, "not thread-safe"));
    }

    [Fact]
    public void A_change_card_asks_about_its_change_and_the_task_root_about_the_whole_change_set()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        var asked = new List<ScopedMutationId?>();
        coordinator.QuickAskRequested += change => asked.Add(change);

        coordinator.OrderedMutationQueue.Single().AskCommand!.Execute(null);
        coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single().AskCommand!.Execute(null);

        Assert.Equal(new ScopedMutationId?[] { ScopedMutationId.Direct("m1"), null }, asked);
    }

    [Fact]
    public void Focus_View_asks_about_the_change_it_shows()
    {
        var sp = PresentationHost.Create();
        var coordinator = sp.GetRequiredService<StagingAreaCoordinatorViewModel>();
        var focus = sp.GetRequiredService<IInspectionFocusModal>();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        ScopedMutationId? asked = null;
        coordinator.QuickAskRequested += change => asked = change;

        var change = coordinator.OrderedMutationQueue.Single();
        change.ReplacementCode = "void A() { }"; // Focus View shows only a change whose code has arrived

        focus.EnterFocusModeFor(change);
        focus.AskAboutThisCommand.Execute(null);

        Assert.Equal(ScopedMutationId.Direct("m1"), asked);
    }

    [Fact]
    public void Revise_asks_for_a_revision_of_the_change_set_with_its_note()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        var revision = coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single().Revision!;
        string? requested = null;
        coordinator.RevisionRequested += note => requested = note;

        Assert.False(revision.ReviseCommand.CanExecute(null)); // nothing to revise with yet
        revision.Note = "Use a lock around the cache.";
        Assert.True(revision.ReviseCommand.CanExecute(null));
        revision.ReviseCommand.Execute(null);

        Assert.Equal("Use a lock around the cache.", requested);
    }

    [Fact]
    public void The_Task_Roots_menu_asks_to_regenerate_the_task_with_or_without_the_earlier_tasks_changes()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        var root = coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        var requested = new List<bool>();
        coordinator.RegenerateRequested += requested.Add;

        Assert.True(root.OffersRegenerateNow);
        Assert.True(root.OffersMoreMenu);
        Assert.True(root.HasActionRow); // Revise… and "⋯" on the card's bottom row
        root.RegenerateCommand!.Execute(null);
        root.RegenerateWithoutEarlierChangesCommand!.Execute(null);

        Assert.Equal(new[] { false, true }, requested);
    }

    [Fact]
    public void Revise_is_offered_only_while_the_change_set_has_changes_left_to_apply()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        var root = coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.True(root.OffersRevision);

        coordinator.RejectMutation(ScopedMutationId.Direct("m1"));

        Assert.True(root.IsDone);
        Assert.False(root.OffersRevision); // nothing left to revise
        Assert.False(root.OffersRegenerateNow); // the "⋯" menu keeps only the hydrated files, if any
    }

    [Fact]
    public void Closing_the_revision_note_keeps_it()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        var revision = coordinator.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single().Revision!;

        revision.OpenCommand.Execute(null);
        revision.Note = "Smaller.";
        revision.CloseCommand.Execute(null);

        Assert.False(revision.IsOpen);
        Assert.Equal("Smaller.", revision.Note);
    }

    [Fact]
    public void Clear_ResetsStagingGraphAndQueueStore()
    {
        var coordinator = CreateCoordinator();
        bool queueChangedFired = false;
        coordinator.OnMutationQueueStateChanged += () => queueChangedFired = true;

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "DoWork",
            ReplacementCode = "work();"
        };
        coordinator.QueueStore.Register(new[] { vertex });
        coordinator.QueueStore.SetActiveQueue(new[] { vertex });

        Assert.NotEmpty(coordinator.OrderedMutationQueue);

        coordinator.Clear();

        Assert.True(queueChangedFired);
        Assert.Empty(coordinator.OrderedMutationQueue);
        Assert.Null(coordinator.CurrentChangeSet);
        Assert.NotNull(coordinator.StagingGraph);
        Assert.Empty(coordinator.StagingGraph.Vertices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async System.Threading.Tasks.Task DisarmMutationAsync_RevertsActiveVerticesToPending(bool passScopedId)
    {
        var coordinator = CreateCoordinator();

        var vertex = new MutationVertex
        {
            Id = "m1",
            TargetSymbol = "Process",
            ReplacementCode = "work();",
            State = MutationState.Active
        };
        coordinator.QueueStore.Register(new[] { vertex });
        coordinator.QueueStore.SetActiveQueue(new[] { vertex });

        Assert.Equal(MutationState.Active, coordinator.OrderedMutationQueue[0].State);

        if (passScopedId)
        {
            await coordinator.DisarmMutationAsync(ScopedMutationId.Direct("m1"));
        }
        else
        {
            await coordinator.DisarmMutationAsync();
        }

        Assert.Equal(MutationState.Pending, coordinator.OrderedMutationQueue[0].State);
    }

    [Theory]
    [InlineData("", true)]                        // stopped before the model returned its plan: nothing in it
    [InlineData("Widen the border to 3 px.", false)] // notes came back: a plan, shown as one
    public void A_plan_with_nothing_in_it_is_an_empty_plan_the_linear_codex_says_so_for(string notes, bool empty)
    {
        var coordinator = CreateCoordinator();
        var manuscript = new LinearManuscriptCoordinator(coordinator, new ImmediateUiDispatcher());
        Assert.False(manuscript.IsEmptyPlan);
        coordinator.ShowLoadingGraph();

        coordinator.MountDraftChangeSetRoot(new WonderBuild.Core.Orchestration.Schemas.DraftChangeSetRootPayload(
            WonderBuild.Core.Orchestration.Schemas.ChallengeLevel.Low, notes));
        manuscript.RefreshFromCoordinator();

        Assert.True(manuscript.HasPlan);
        Assert.Equal(empty, manuscript.IsEmptyPlan);
        Assert.Contains("stopped before the model returned one", LinearManuscriptCoordinator.EmptyPlanText);
    }

    [Theory]
    [InlineData(false)] // MountDraftChangeSetRoot directly
    [InlineData(true)]  // routed through AcceptPayload, which mounts it and returns null
    public void A_draft_plan_root_is_mounted_beside_the_loading_nodes_and_shown_in_the_linear_codex(bool viaAcceptPayload)
    {
        var coordinator = CreateCoordinator();
        var manuscript = new LinearManuscriptCoordinator(coordinator, new ImmediateUiDispatcher());
        Assert.False(manuscript.HasPlan);
        Assert.Null(manuscript.RootVertex);
        coordinator.ShowLoadingGraph();

        Assert.NotNull(coordinator.StagingGraph);
        int initialVertexCount = coordinator.StagingGraph.VertexCount;
        Assert.True(coordinator.StagingGraph.Vertices.OfType<LoadingNodeVertex>().Any());
        Assert.False(coordinator.StagingGraph.Vertices.OfType<ChangeSetRootVertex>().Any());

        var draft = new WonderBuild.Core.Orchestration.Schemas.DraftChangeSetRootPayload(
            WonderBuild.Core.Orchestration.Schemas.ChallengeLevel.Complex,
            "Refactoring with zero allocation hot paths."
        );

        if (viaAcceptPayload) Assert.Null(coordinator.AcceptPayload(draft));
        else coordinator.MountDraftChangeSetRoot(draft);

        Assert.NotNull(coordinator.StagingGraph);
        Assert.Equal(initialVertexCount + 1, coordinator.StagingGraph.VertexCount);
        Assert.True(coordinator.StagingGraph.Vertices.OfType<LoadingNodeVertex>().Any());

        var root = coordinator.StagingGraph.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.True(root.IsDraft);
        Assert.Equal("complex", root.GlobalChallengeLevel);
        Assert.Equal("Refactoring with zero allocation hot paths.", root.ArchitecturalNotes);

        // The linear codex shows the draft root while the task DAG sections stay empty
        Assert.True(manuscript.HasPlan);
        Assert.NotNull(manuscript.RootVertex);
        Assert.True(manuscript.RootVertex.IsDraft);
        Assert.Equal("Refactoring with zero allocation hot paths.", manuscript.RootVertex.ArchitecturalNotes);
        Assert.False(manuscript.HasMutations);
        Assert.False(manuscript.HasChallenges);
        Assert.Empty(manuscript.FileGroups);
        Assert.Empty(manuscript.VisibleChallenges);
    }

    [Fact]
    public void RestoreGraphSnapshot_WithMultipleAlternatives_MaintainsEdgeAndVertexIntegrity()
    {
        // Both alternatives touch the same file, and the non-recommended one is selected.
        var plan = new PlanBuilder()
            .WithChallenge("Logic", "Sample hazard", "Minor")
            .WithAlternative("opt-1", isRecommended: true, PlanBuilder.Target("chg-1", "src/Sample.cs", "A"))
            .WithAlternative("opt-2", isRecommended: false, PlanBuilder.Target("chg-2", "src/Sample.cs", "B"))
            .Build();
        var snapshot = new SnapshotBuilder(plan)
            .WithSelectedAlternative("opt-2")
            .WithExpandedAlternatives("opt-1", "opt-2")
            .WithMutation("opt-1", "chg-1", "anchorA", "code1")
            .WithMutation("opt-2", "chg-2", "anchorB", "code2", queued: true)
            .Build();

        var coordinator = CreateCoordinator();
        coordinator.RestoreGraphSnapshot(snapshot);

        var graph = coordinator.StagingGraph;
        Assert.NotNull(graph);

        // GraphLayout invariant: every edge's Source and Target must be in graph.Vertices
        var vertices = graph.Vertices.ToHashSet();
        foreach (var edge in graph.Edges)
        {
            Assert.True(vertices.Contains(edge.Source),
                $"Edge.Source '{edge.Source.GetType().Name}' is in graph.Edges but missing from graph.Vertices!");
            Assert.True(vertices.Contains(edge.Target),
                $"Edge.Target '{edge.Target.GetType().Name}' is in graph.Edges but missing from graph.Vertices!");
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task LoadAlternativeBranchAsync_WhenAlreadyLoaded_SwitchesBranchWithoutReenteringLoading()
    {
        var coordinator = CreateCoordinator();

        var plan = PlanBuilder.TwoAlternatives().Build();
        coordinator.BuildInitialGraph(plan);

        var hub = coordinator.StagingGraph!.Vertices.OfType<AlternativesHubVertex>().Single();
        var alt1 = hub.AllAlternatives[0];
        var alt2 = hub.AllAlternatives[1];

        // Simulate code synthesis completion for alt1 and alt2 mutations
        alt1.MutationVertices[0].ReplacementCode = "void MethodA() {}";
        alt2.MutationVertices[0].ReplacementCode = "void MethodB() {}";

        // Verify alt1 and alt2 are loaded
        Assert.True(alt1.IsLoaded);
        Assert.True(alt2.IsLoaded);

        // Switch to alt2
        coordinator.SwitchAlternativeBranch(alt2);
        Assert.True(alt2.IsSelected);
        Assert.False(alt1.IsSelected);
        Assert.False(alt2.IsLoading);
        Assert.Contains(alt2.MutationVertices[0], coordinator.OrderedMutationQueue);

        // Now call LoadAlternativeBranchAsync on alt1 which is already loaded
        var alt1Option = plan.Alternatives[0];
        await coordinator.LoadAlternativeBranchAsync(alt1, alt1Option);

        // Should have switched cleanly back to alt1 without getting stuck in IsLoading
        Assert.True(alt1.IsSelected);
        Assert.False(alt2.IsSelected);
        Assert.False(alt1.IsLoading);
        Assert.Contains(alt1.MutationVertices[0], coordinator.OrderedMutationQueue);
    }

    [Fact]
    public async Task A_change_marked_done_shows_so_and_keeps_it_through_history()
    {
        var plan = new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build();
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(plan);
        var change = coordinator.OrderedMutationQueue.Single();

        await coordinator.MarkDoneMutationAsync(change.ScopedId);

        Assert.True(change.IsApplied);
        Assert.True(change.IsMarkedDone);
        Assert.Equal("✓ DONE (M)", change.StatusBadgeText);

        var snapshot = coordinator.CaptureGraphSnapshot()!;
        Assert.True(snapshot.Mutations.Single().IsMarkedDone);
        var reopened = CreateCoordinator();
        reopened.RestoreGraphSnapshot(snapshot);
        Assert.True(reopened.OrderedMutationQueue.Single().IsMarkedDone);
    }

    [Fact]
    public void A_rejected_change_stays_rejected_through_history_and_can_be_brought_back()
    {
        var plan = new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A"), PlanBuilder.Target("m2", "FileA.cs", "B")).Build();
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(plan);
        coordinator.RejectMutation(coordinator.OrderedMutationQueue[0].ScopedId);
        var snapshot = coordinator.CaptureGraphSnapshot()!;
        Assert.True(snapshot.Mutations.Single(m => m.MutationId == "m1").IsRejected);

        var reopened = CreateCoordinator();
        reopened.RestoreGraphSnapshot(snapshot);
        var rejected = reopened.OrderedMutationQueue.Single(m => m.Id == "m1");
        Assert.True(rejected.IsRejected);
        Assert.False(reopened.StagingGraph!.ContainsVertex(rejected)); // in its file's rejected list, as before

        reopened.RestoreRejectedMutations();

        Assert.False(rejected.IsRejected);
        Assert.Equal(MutationState.Pending, rejected.State);
        Assert.NotEqual(MutationLifecycleState.Discarded, reopened.WorkflowEngine.Items.Single(i => i.Id.MutationId == "m1").State);
    }

    [Fact]
    public void A_change_skipped_in_older_history_is_brought_back_too()
    {
        var plan = new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build();
        var older = new SnapshotBuilder(plan).Build() with
        {
            Mutations = new[] { new MutationOverlay(ScopedMutationId.DirectScope, "m1", MutationState.Skipped, MutationAction.ReplaceBlock, "anchorA", "code", false, null) },
            ActiveQueue = new[] { ScopedMutationId.Direct("m1") }
        };
        var coordinator = CreateCoordinator();
        coordinator.RestoreGraphSnapshot(older);

        coordinator.RestoreRejectedMutations();

        Assert.Equal(MutationState.Pending, coordinator.OrderedMutationQueue.Single().State);
        Assert.NotEqual(MutationLifecycleState.Discarded, coordinator.WorkflowEngine.Items.Single().State);
    }

    [Fact]
    public void A_change_brought_back_after_a_reject_can_be_applied_again()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("m1", "FileA.cs", "A")).Build());
        var change = coordinator.OrderedMutationQueue.Single();

        coordinator.RejectMutation(change.ScopedId);
        Assert.Equal(MutationLifecycleState.Discarded, coordinator.WorkflowEngine.Items.Single().State);

        coordinator.RejectMutation(change.ScopedId); // brought back

        Assert.False(change.IsRejected);
        Assert.Equal(MutationState.Pending, change.State);
        Assert.NotEqual(MutationLifecycleState.Discarded, coordinator.WorkflowEngine.Items.Single().State);
    }

    [Fact]
    public void Rejecting_the_open_changes_leaves_applied_ones_and_restoring_brings_every_rejected_one_back()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(
            PlanBuilder.Target("m1", "FileA.cs", "A"),
            PlanBuilder.Target("m2", "FileA.cs", "B"),
            PlanBuilder.Target("m3", "FileB.cs", "C")).Build());
        var queue = coordinator.OrderedMutationQueue;
        queue[0].State = MutationState.Applied;
        coordinator.RejectMutation(queue[1].ScopedId); // rejected by hand before

        coordinator.RejectOpenMutations();

        Assert.False(queue[0].IsRejected);
        Assert.True(queue[1].IsRejected);
        Assert.True(queue[2].IsRejected);
        Assert.Equal(MutationLifecycleState.Discarded, coordinator.WorkflowEngine.Items.Single(i => i.Id.MutationId == "m3").State);

        coordinator.RestoreRejectedMutations();

        Assert.All(queue, m => Assert.False(m.IsRejected));
        Assert.Equal(MutationState.Applied, queue[0].State);
        Assert.All(coordinator.WorkflowEngine.Items.Where(i => i.Id.MutationId != "m1"),
            i => Assert.NotEqual(MutationLifecycleState.Discarded, i.State));
    }

    [Fact]
    public void RejectAndUnrejectMutation_InLinearViewOrGraph_TogglesCleanlyWithoutVertexNotFoundException()
    {
        var coordinator = CreateCoordinator();

        coordinator.BuildInitialGraph(new PlanBuilder()
            .WithDirectTargets(
                PlanBuilder.Target("m1", "FileA.cs", "A"),
                PlanBuilder.Target("m2", "FileA.cs", "B", dependsOn: "m1"))
            .Build());

        var mut1 = coordinator.OrderedMutationQueue.First(m => m.Id == "m1");
        var mut2 = coordinator.OrderedMutationQueue.First(m => m.Id == "m2");

        // 1. Initial state: both vertices in graph
        Assert.True(coordinator.StagingGraph!.ContainsVertex(mut1));
        Assert.True(coordinator.StagingGraph.ContainsVertex(mut2));
        Assert.False(mut1.IsRejected);

        // 2. Reject mut1: mut1 is removed from graph, mut2 gets bridged to FileGroup
        coordinator.RejectMutation(mut1.ScopedId);
        Assert.True(mut1.IsRejected);
        Assert.False(coordinator.StagingGraph.ContainsVertex(mut1));
        Assert.True(coordinator.StagingGraph.ContainsVertex(mut2));

        // 3. Unreject mut1: mut1 is restored to the graph without exception
        coordinator.RejectMutation(mut1.ScopedId);
        Assert.False(mut1.IsRejected);
        Assert.True(coordinator.StagingGraph.ContainsVertex(mut1));
    }

    [Fact]
    public void MultipleAlternatives_SimultaneouslyExpandedOnGraph_WithDistinctActiveFlagsAndQueueIsolation()
    {
        var coordinator = CreateCoordinator();
        coordinator.BuildInitialGraph(PlanBuilder.TwoAlternatives().Build());

        var hub = coordinator.StagingGraph!.Vertices.OfType<AlternativesHubVertex>().Single();
        var alt1 = hub.AllAlternatives[0];
        var alt2 = hub.AllAlternatives[1];

        // 1. Both alternatives must be present and expanded in graph
        Assert.True(coordinator.StagingGraph.ContainsVertex(alt1));
        Assert.True(coordinator.StagingGraph.ContainsVertex(alt2));
        Assert.True(alt1.IsSubTreeExpanded);
        Assert.True(alt2.IsSubTreeExpanded);

        // 2. Both alternatives' subtrees (FileGroup and Mutation nodes) are present in the graph simultaneously
        foreach (var v in alt1.SubTreeVertices)
        {
            Assert.True(coordinator.StagingGraph.ContainsVertex(v));
        }
        foreach (var v in alt2.SubTreeVertices)
        {
            Assert.True(coordinator.StagingGraph.ContainsVertex(v));
        }

        // 3. Selection and Active flags: alt1 is active, alt2 is inactive proposal
        Assert.True(alt1.IsSelected);
        Assert.False(alt2.IsSelected);

        AssertActiveBranch(alt1, true);
        AssertActiveBranch(alt2, false);
        var alt1Mut = alt1.MutationVertices.Single();
        var alt2Mut = alt2.MutationVertices.Single();

        // 4. Execution queue contains only the active alternative mutations
        Assert.Contains(alt1Mut, coordinator.OrderedMutationQueue);
        Assert.DoesNotContain(alt2Mut, coordinator.OrderedMutationQueue);

        // 5. Inactive branch mutation cannot be armed even if code is present
        alt2Mut.ReplacementCode = "void MethodB() {}";
        Assert.True(alt2Mut.IsLoaded);
        Assert.False(alt2Mut.CanArm);

        // 6. Switch to alternative 2
        coordinator.SwitchAlternativeBranch(alt2);

        // Subtrees of BOTH alternatives remain in the graph
        foreach (var v in alt1.SubTreeVertices) Assert.True(coordinator.StagingGraph.ContainsVertex(v));
        foreach (var v in alt2.SubTreeVertices) Assert.True(coordinator.StagingGraph.ContainsVertex(v));

        // alt2 is now active, alt1 is inactive
        AssertActiveBranch(alt2, true);
        AssertActiveBranch(alt1, false);

        // Queue now isolated to alt2
        Assert.Contains(alt2Mut, coordinator.OrderedMutationQueue);
        Assert.DoesNotContain(alt1Mut, coordinator.OrderedMutationQueue);

        // Now alt2Mut can be armed because it is active
        Assert.True(alt2Mut.CanArm);
    }

    [Fact]
    public void RestoreGraphSnapshot_FromHistoryWithSingleExpandedAlt_ExpandsAllAlternativeSubTrees()
    {
        var coordinator = CreateCoordinator();

        // Historical snapshot: previously only alt1 was recorded in ExpandedAlternativeIds
        var historicalSnapshot = new SnapshotBuilder(PlanBuilder.TwoAlternatives().Build())
            .WithSelectedAlternative("alt1")
            .WithExpandedAlternatives("alt1")
            .WithMutation("alt1", "m1", "anchorA", "void MethodA() {}", queued: true)
            .WithMutation("alt2", "m2", "anchorB", "void MethodB() {}")
            .Build();

        coordinator.RestoreGraphSnapshot(historicalSnapshot);

        var hub = coordinator.StagingGraph!.Vertices.OfType<AlternativesHubVertex>().Single();
        var alt1 = hub.AllAlternatives[0];
        var alt2 = hub.AllAlternatives[1];

        // Both alternatives must be present and expanded in graph
        Assert.True(coordinator.StagingGraph.ContainsVertex(alt1));
        Assert.True(coordinator.StagingGraph.ContainsVertex(alt2));
        Assert.True(alt1.IsSubTreeExpanded);
        Assert.True(alt2.IsSubTreeExpanded);

        // Child vertices of BOTH alternatives must be present in graph
        foreach (var v in alt1.SubTreeVertices) Assert.True(coordinator.StagingGraph.ContainsVertex(v));
        foreach (var v in alt2.SubTreeVertices) Assert.True(coordinator.StagingGraph.ContainsVertex(v));

        // alt1 is active, alt2 is inactive proposal
        AssertActiveBranch(alt1, true);
        AssertActiveBranch(alt2, false);
        var alt1Mut = alt1.MutationVertices.Single();
        var alt2Mut = alt2.MutationVertices.Single();

        // Overlay code restored
        Assert.Equal("void MethodA() {}", alt1Mut.ReplacementCode);
        Assert.Equal("void MethodB() {}", alt2Mut.ReplacementCode);

        // Active arming capability only on active branch
        Assert.True(alt1Mut.CanArm);
        Assert.False(alt2Mut.CanArm);
    }

    /// <summary>
    /// With alternatives the changes are shown under each alternative and the by-file section is hidden, so the
    /// Mutations nav button (which goes to that section) must not stay on from the plan shown before.
    /// </summary>
    [Fact]
    public void LinearManuscriptCoordinator_PlanWithAlternativesAfterADirectPlan_ClearsHasMutations()
    {
        var coordinator = CreateCoordinator();
        var linear = new LinearManuscriptCoordinator(coordinator, new ImmediateUiDispatcher());
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(PlanBuilder.Target("d1", "FileD.cs", "D")).Build());
        Assert.True(linear.HasMutations);
        Assert.False(linear.HasAlternatives);

        coordinator.BuildInitialGraph(PlanBuilder.TwoAlternatives().Build());

        Assert.True(linear.HasAlternatives);
        Assert.Empty(linear.FileGroups);
        Assert.False(linear.HasMutations);
    }

    [Fact]
    public void LinearManuscriptCoordinator_WithAlternatives_RendersMainAlternativeWithFilesThenSecondAlternativeWithFiles()
    {
        var coordinator = CreateCoordinator();
        var dispatcher = new ImmediateUiDispatcher();
        var linear = new LinearManuscriptCoordinator(coordinator, dispatcher);

        coordinator.BuildInitialGraph(PlanBuilder.TwoAlternatives().Build());

        // 1. Must have 2 AlternativeSections
        Assert.True(linear.HasAlternatives);
        Assert.Equal(2, linear.AlternativeSections.Count);

        // 2. First section is the Main Alternative (alt1) with its files and mutations
        var sec1 = linear.AlternativeSections[0];
        Assert.Equal("alt1", sec1.Alternative.Id);
        Assert.True(sec1.Alternative.IsSelected);
        Assert.Single(sec1.FileGroups);
        Assert.Equal("FileA.cs", sec1.FileGroups[0].FilePath);
        Assert.Single(sec1.FileGroups[0].Mutations);
        Assert.Equal("m1", sec1.FileGroups[0].Mutations[0].Id);

        // 3. Second section is the Second Alternative (alt2) with its files and mutations
        var sec2 = linear.AlternativeSections[1];
        Assert.Equal("alt2", sec2.Alternative.Id);
        Assert.False(sec2.Alternative.IsSelected);
        Assert.Single(sec2.FileGroups);
        Assert.Equal("FileB.cs", sec2.FileGroups[0].FilePath);
        Assert.Single(sec2.FileGroups[0].Mutations);
        Assert.Equal("m2", sec2.FileGroups[0].Mutations[0].Id);

        // 4. Switch branch to alt2
        var hub = coordinator.StagingGraph!.Vertices.OfType<AlternativesHubVertex>().Single();
        var alt2Vertex = hub.AllAlternatives[1];
        coordinator.SwitchAlternativeBranch(alt2Vertex);

        // 5. Now alt2 is the Main Alternative and appears first
        Assert.Equal(2, linear.AlternativeSections.Count);
        Assert.Equal("alt2", linear.AlternativeSections[0].Alternative.Id);
        Assert.True(linear.AlternativeSections[0].Alternative.IsSelected);
        Assert.Equal("FileB.cs", linear.AlternativeSections[0].FileGroups[0].FilePath);

        Assert.Equal("alt1", linear.AlternativeSections[1].Alternative.Id);
        Assert.False(linear.AlternativeSections[1].Alternative.IsSelected);
        Assert.Equal("FileA.cs", linear.AlternativeSections[1].FileGroups[0].FilePath);
    }
    [Fact]
    public void StreamAskResponse_ProgressiveUpdates_MutatesSegmentWithoutRecreatingGraph()
    {
        var coordinator = CreateCoordinator();
        var manuscript = new LinearManuscriptCoordinator(coordinator, new ImmediateUiDispatcher());
        Assert.False(manuscript.IsConsultation);
        Assert.Empty(manuscript.ConsultationSegments);

        coordinator.StreamAskResponse("Explain IoC", "Inversion of control", "gpt-4o");

        Assert.NotNull(coordinator.StagingGraph);
        var askVertex = coordinator.StagingGraph.Vertices.OfType<AskResponseVertex>().Single();
        Assert.True(askVertex.IsStreaming);
        Assert.Equal("Inversion of control", askVertex.Segments[0].Content);
        Assert.Equal("Streaming...", askVertex.LatencyDisplay);
        Assert.True(manuscript.IsConsultation);
        Assert.NotNull(manuscript.AskVertex);
        Assert.Single(manuscript.ConsultationSegments);
        Assert.Equal("Inversion of control", manuscript.ConsultationSegments[0].Content);

        var originalGraph = coordinator.StagingGraph;
        var originalSegment = askVertex.Segments[0];

        // Second chunk update
        coordinator.StreamAskResponse("Explain IoC", "Inversion of control is a design pattern", "gpt-4o");

        Assert.Same(originalGraph, coordinator.StagingGraph);
        Assert.Same(originalSegment, askVertex.Segments[0]);
        Assert.Equal("Inversion of control is a design pattern", askVertex.Segments[0].Content);
        Assert.Single(manuscript.ConsultationSegments);
        Assert.Equal("Inversion of control is a design pattern", manuscript.ConsultationSegments[0].Content);

        // Finalize response
        var finalSegments = new IResponseSegment[]
        {
            new WonderBuild.Presentation.Segments.ResponseTextSegment("Inversion of control is a design pattern"),
            new WonderBuild.Presentation.Segments.ResponseTextSegment("Code example:")
        };
        coordinator.MountAskResponse("Explain IoC", finalSegments, "gpt-4o", "450 ms", "120 tokens");

        Assert.False(askVertex.IsStreaming);
        Assert.Equal("450 ms", askVertex.LatencyDisplay);
        Assert.Equal("120 tokens", askVertex.TokensDisplay);
        Assert.Equal(2, askVertex.Segments.Count);
    }

    // A failed synthesis, or an empty result for a non-delete action, must mark the vertex as Error
    // and must not turn the action into a delete.
    [Theory]
    [InlineData("", false, "Operation timed out after 100s", "Operation timed out after 100s")]
    [InlineData("   ", true, null, "Synthesis returned empty replacement code.")]
    public void UpdateMutationResult_WhenSynthesisFailsOrIsEmpty_MarksVertexAsErrorWithoutChangingAction(
        string replacementCode, bool succeeded, string? errorMessage, string expectedError)
    {
        var coordinator = CreateCoordinator();
        var target = new MutationTarget("mut-fail-1", "src/File.cs", "void DoWork()", "DoWork", MutationAction.ReplaceBlock, "Anchor");
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(target).Build());

        var vertex = coordinator.OrderedMutationQueue.Single();
        Assert.Equal(MutationAction.ReplaceBlock, vertex.Action);

        coordinator.UpdateMutationResult(new WonderBuild.Core.Orchestration.Schemas.MutationCodeResult(
            TargetId: "mut-fail-1",
            ReplacementCode: replacementCode,
            SearchAnchor: null,
            Succeeded: succeeded,
            ErrorMessage: errorMessage));

        Assert.Equal(MutationState.Error, vertex.State);
        Assert.Equal(expectedError, vertex.ErrorMessage);
        Assert.Equal(MutationAction.ReplaceBlock, vertex.Action);
        Assert.False(vertex.IsLoaded);
        Assert.False(vertex.CanArm);
    }

    [Fact]
    public void UpdateMutationResult_WithSoftWarning_KeepsMutationPendingAndFlagsVertex()
    {
        var coordinator = CreateCoordinator();
        var target = new MutationTarget("mut-warn-1", "src/File.cs", "void DoWork()", "DoWork", MutationAction.ReplaceBlock, "Anchor");
        coordinator.BuildInitialGraph(new PlanBuilder().WithDirectTargets(target).Build());

        var vertex = coordinator.OrderedMutationQueue.Single();

        var warnedResult = new WonderBuild.Core.Orchestration.Schemas.MutationCodeResult(
            TargetId: "mut-warn-1",
            ReplacementCode: "var x = 1;",
            SearchAnchor: "Anchor",
            Succeeded: true,
            Warning: "anchor matches 3 locations in file");

        coordinator.UpdateMutationResult(warnedResult);

        // Soft flag only: the mutation stays Pending and loaded; the warning is informational.
        Assert.Equal(MutationState.Pending, vertex.State);
        Assert.True(vertex.IsLoaded);
        Assert.Null(vertex.ErrorMessage);
        Assert.Equal("anchor matches 3 locations in file", vertex.ValidationWarning);
        Assert.Contains("⚠", vertex.StatusDisplay);

        // A subsequent clean result (e.g. retry) clears the warning.
        coordinator.UpdateMutationResult(new WonderBuild.Core.Orchestration.Schemas.MutationCodeResult(
            TargetId: "mut-warn-1",
            ReplacementCode: "var x = 2;",
            SearchAnchor: "Anchor",
            Succeeded: true));

        Assert.Null(vertex.ValidationWarning);
        Assert.DoesNotContain("⚠", vertex.StatusDisplay);
    }
}
