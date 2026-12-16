#nullable enable
using WonderBuild.Presentation.Segments;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Common;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.ViewModels.Components;

/// <summary>The selected session and the per-session show and notify logic of the staging area coordinator.</summary>
public sealed partial class StagingAreaCoordinatorViewModel
{
    // ================= THE SELECTED SESSION =================

    private TaskStagingSession Session => _selected.Session;
    private StagingSessionServices Services => _selected.ServicesFor(Session);

    private bool IsSelected(TaskStagingSession session) => ReferenceEquals(_sessions.Selected, session);

    private StagingSessionServices CreateServices(TaskStagingSession session) =>
        new(session, new StagingStatus(_logSink), _directApplyLimit, _dispatcher, _clipboard, _settings, _cueSounds,
            () => NotifyGraphChanged(session), status => OnSessionStatus(session, status), OnDirectlyApplied,
            () => _stagingDispatcher?.EditorKeys);

    /// <summary>Another task's session is shown: redraw it (its events already come through the tracker).</summary>
    private void OnSelectedSessionSwitched() =>
        _dispatcher.Invoke(() =>
        {
            ShowSelectedGraph();
            Redecorate(Session);
            OnMutationQueueStateChanged?.Invoke();
            ArmedItemChanged?.Invoke(Session.Engine.CurrentlyArmedItem);
            if (Services.Status.Last is { } status) StatusReported?.Invoke(status);
            SelectedSessionChanged?.Invoke();
        });

    private void OnSessionChanged(TaskStagingSession session) => NotifyQueueChanged(session);

    private void OnSessionSettled() => ChangeSetSettled?.Invoke();

    // A run may replace its session's graph off the UI thread (D7).
    private void OnSessionGraphReplaced() => _dispatcher.Invoke(() =>
    {
        _planOverlay.LiveGraphReplaced(Session.PlanTaskId);
        ShowSelectedGraph();
    });

    // The plan graph nests each live task's own session's graph, so a selection switch alone does not change it.
    private void ShowSelectedGraph() => NotifyGraphChanged();

    /// <summary>A session that is not shown replaced its graph: the plan graph nests it when it is a task of the shown plan.</summary>
    private void OnAnySessionGraphReplaced(TaskStagingSession session)
    {
        if (IsSelected(session) || session.PlanTaskId == null) return; // the selected one comes through the tracker
        _dispatcher.Invoke(() =>
        {
            if (_planOverlay.LiveGraphReplaced(session.PlanTaskId)) NotifyGraphChanged();
        });
    }

    private void OnSessionRemoved(TaskStagingSession session)
    {
        Unwatch(session);
        if (session.PlanTaskId is { } planTask)
        {
            _dispatcher.Invoke(() =>
            {
                if (_planOverlay.LiveGraphReplaced(planTask)) NotifyGraphChanged();
            });
        }
    }

    private void OnSessionStatus(TaskStagingSession session, string status)
    {
        if (IsSelected(session)) StatusReported?.Invoke(status);
    }

    // ================= ONE SESSION, SHOWN OR NOT =================
    // INVARIANT: these reach the view (StagingGraph, the queue-changed event) only when the session is the selected one.

    private void Clear(TaskStagingSession session)
    {
        foreach (var branch in session.Alternatives()) branch.Unbind();
        foreach (var files in session.Graph?.Vertices.OfType<FileGroupVertex>() ?? Enumerable.Empty<FileGroupVertex>())
        {
            files.ToggleRejectedCommand = null;
            files.RejectedMutations.Clear();
        }

        session.Graph = new StagingGraph();
        session.Reset();
        NotifyQueueChanged(session);
    }

    private void ShowLoadingGraph(TaskStagingSession session)
    {
        session.ClearQueue();
        session.PreferredOrientation = null;
        session.BookmarkedChange = null;
        var settings = _settings.Current;
        session.Graph = LoadingGraphFactory.Create(settings.SpinnerIntensity, settings.GraphTheme);
    }

    private void MountDraftChangeSetRoot(TaskStagingSession session, DraftChangeSetRootPayload draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        _dispatcher.Invoke(() =>
        {
            if (session.Graph == null || session.Graph.Vertices.OfType<ChangeSetRootVertex>().Any()) return;

            var graph = new StagingGraph { SpinnerIntensity = session.Graph.SpinnerIntensity, ActiveRays = session.Graph.ActiveRays };
            foreach (var v in session.Graph.Vertices) graph.AddVertex(v);
            foreach (var e in session.Graph.Edges) graph.AddEdge(e);
            graph.AddVertex(new ChangeSetRootVertex
            {
                GlobalChallengeLevel = draft.ChallengeLevel.ToString().ToLowerInvariant(),
                ArchitecturalNotes = draft.ArchitecturalNotes,
                IsDraft = true
            });

            session.Graph = graph;
            NotifyQueueChanged(session);
        });
    }

    private void BuildInitialGraph(TaskStagingSession session, ChangeSet plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Show(session, session.Load(plan, () => _graphBuilder.BuildGraph(plan, ActionsFor(session))));
    }

    private void UpdateHydratedFiles(TaskStagingSession session, IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        _dispatcher.Invoke(() =>
        {
            if (session.ChangeSet is not { } changeSet) return;
            session.ChangeSet = changeSet with { HydratedFiles = files };
            if (session.Graph?.Vertices.OfType<ChangeSetRootVertex>().FirstOrDefault() is { } root) root.HydratedFiles = files;
        });
    }

    private void UpdateKeptChats(TaskStagingSession session, IReadOnlyList<KeptChatHandle> chats)
    {
        ArgumentNullException.ThrowIfNull(chats);

        _dispatcher.Invoke(() =>
        {
            if (session.ChangeSet is not { } changeSet) return;
            session.ChangeSet = changeSet with { KeptChats = chats.ToArray() };
        });
    }

    private void UpdateFileBaselines(TaskStagingSession session, IReadOnlyList<FileBaseline> baselines)
    {
        ArgumentNullException.ThrowIfNull(baselines);

        _dispatcher.Invoke(() =>
        {
            if (session.ChangeSet == null) return;
            session.Baselines.Merge(baselines);
            session.ChangeSet = session.ChangeSet with { FileBaselines = session.Baselines.Current };
        });
    }

    private static TaskGraphSnapshot? CaptureGraphSnapshot(TaskStagingSession session, string? rawAgentResponse)
    {
        if (rawAgentResponse != null) session.LastAgentResponse = rawAgentResponse;
        else rawAgentResponse = session.LastAgentResponse;

        if (session.ChangeSet is not { } changeSet)
        {
            // An Ask/Consultation answer keeps its response text.
            return session.Graph?.Vertices.OfType<AskResponseVertex>().Any() == true
                ? new TaskGraphSnapshot { RawAgentResponse = rawAgentResponse ?? string.Empty }
                : null;
        }

        var current = changeSet with { FileBaselines = session.Baselines.Current };
        var snapshot = StagingGraphSnapshotHandler.Capture(current, session.Graph, session.ActiveQueue, rawAgentResponse);
        if (snapshot == null) return null;

        var modelOutput = session.ModelOutput.Current;
        return snapshot with
        {
            ModelOutput = modelOutput.IsEmpty ? snapshot.ModelOutput : modelOutput,
            LayoutOrientation = session.PreferredOrientation?.ToString(),
            BookmarkedChange = session.BookmarkedChange
        };
    }

    private void FinalizeExecution(TaskStagingSession session)
    {
        if (session.ChangeSet == null && session.Graph?.Vertices.Any(v => v is LoadingNodeVertex || v is ChangeSetRootVertex { IsDraft: true }) == true)
        {
            Clear(session);
            return;
        }

        _dispatcher.Invoke(() =>
        {
            foreach (var branch in session.Alternatives()) branch.IsLoading = false;
            foreach (var change in session.AllMutationVertices()) change.IsSynthesizing = false;
            session.RefreshCompletion();
        });
    }

    private void RecordModelOutput(TaskStagingSession session, ModelOutputEvent modelEvent, string? scopeId)
    {
        if (session.ModelOutput.Record(modelEvent, scopeId)) _dispatcher.Invoke(() => Redecorate(session));
    }

    private void UpdateMutationResult(TaskStagingSession session, MutationCodeResult result) =>
        _selected.ServicesFor(session).Results.Apply(result);
}
