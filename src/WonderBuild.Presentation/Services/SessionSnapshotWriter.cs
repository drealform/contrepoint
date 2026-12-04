using System;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Keeps each staging session's snapshot in its own run's history record: a change in any session, shown or not,
/// writes that session's snapshot to the run it is bound to, once. Two writes are left to others: the generating run's
/// session (its run writes its own lifecycle, <see cref="TaskSnapshotCoordinator"/>) and the selected session while
/// history restores a task into it.
/// </summary>
internal sealed class SessionSnapshotWriter : IDisposable
{
    private readonly IStagingAreaCoordinator _staging;
    private readonly SessionHistoryService _history;
    private readonly PromptExecutionViewModel _prompt;
    private readonly Func<bool> _isRestoringSelected;

    public SessionSnapshotWriter(
        IStagingAreaCoordinator staging,
        SessionHistoryService history,
        PromptExecutionViewModel prompt,
        Func<bool> isRestoringSelected)
    {
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));
        _isRestoringSelected = isRestoringSelected ?? throw new ArgumentNullException(nameof(isRestoringSelected));

        _staging.SessionStateChanged += OnSessionStateChanged;
    }

    public void Dispose() => _staging.SessionStateChanged -= OnSessionStateChanged;

    private void OnSessionStateChanged(IStagingRunTarget session)
    {
        if (session.RunId is not { } run || session.CurrentChangeSet == null) return;
        if (session.IsSelected && _isRestoringSelected()) return;
        if (_prompt.IsGenerating && _prompt.CurrentTaskId == run) return;

        // Each session keeps its run's own answer: the one on screen may be another run's (one generating elsewhere).
        var snapshot = session.CaptureGraphSnapshot();
        if (snapshot == null) return;

        _ = WriteAsync(run, snapshot);
    }

    private async Task WriteAsync(Guid run, TaskGraphSnapshot snapshot)
    {
        try
        {
            await _history.UpdateGraphSnapshotAsync(run, snapshot);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[SessionSnapshotWriter] Could not save the snapshot of run {RunId}.", run);
        }
    }
}
