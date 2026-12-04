using Serilog;
using WonderBuild.Core.Llm.PromptCache;

namespace WonderBuild.Core.History;

/// <summary>Domain queries, blob and attachment access, and disposal of the session history service.</summary>
public sealed partial class SessionHistoryService
{
    // --- Domain Query & Persistence Boundary ---

    public Task<IReadOnlyList<SessionRecord>> ListSessionsAsync(string? workspaceKey = null, CancellationToken ct = default)
    {
        return _repository.ListSessionsAsync(workspaceKey, ct);
    }

    public Task<IReadOnlyList<TaskHeaderRecord>> ListTaskHeadersAsync(Guid sessionId, CancellationToken ct = default)
    {
        return _repository.ListTaskHeadersAsync(sessionId, ct);
    }

    public Task<string> SaveBlobAsync(string content, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return _repository.SaveBlobAsync(content, ct);
    }

    /// <summary>
    /// A task's attachments with their saved content, in the task's order. An attachment whose content is missing
    /// or unreadable comes back empty and is logged, so the task can still be opened.
    /// </summary>
    public async Task<IReadOnlyList<PromptAttachment>> LoadTaskAttachmentsAsync(TaskRecord task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.Attachments is not { Count: > 0 }) return Array.Empty<PromptAttachment>();

        var attachments = new List<PromptAttachment>(task.Attachments.Count);
        foreach (var record in task.Attachments)
        {
            ct.ThrowIfCancellationRequested();
            attachments.Add(await LoadTaskAttachmentAsync(task.Id, record, ct));
        }

        return attachments;
    }

    public async Task<PromptAttachment> LoadTaskAttachmentAsync(Guid taskId, TaskAttachmentRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        var content = await LoadAttachmentContentAsync(taskId, record, ct);
        ct.ThrowIfCancellationRequested();
        return new PromptAttachment(record.FileName, record.MimeType, record.Kind, content, record.EstimatedTokens);
    }

    private async Task<ReadOnlyMemory<byte>> LoadAttachmentContentAsync(Guid taskId, TaskAttachmentRecord record, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(record.BlobHash))
        {
            Log.Warning("[SessionHistoryService] Attachment {FileName} of task {TaskId} has no saved content.", record.FileName, taskId);
            return ReadOnlyMemory<byte>.Empty;
        }

        string? base64 = await _repository.GetBlobAsync(record.BlobHash, ct);
        if (base64 == null)
        {
            Log.Warning("[SessionHistoryService] The saved content of attachment {FileName} of task {TaskId} is missing.", record.FileName, taskId);
            return ReadOnlyMemory<byte>.Empty;
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            Log.Warning(ex, "[SessionHistoryService] The saved content of attachment {FileName} of task {TaskId} is unreadable.", record.FileName, taskId);
            return ReadOnlyMemory<byte>.Empty;
        }
    }

    public Task<TaskLogDocument?> GetTaskLogAsync(Guid logId, CancellationToken ct = default)
    {
        return _repository.GetTaskLogAsync(logId, ct);
    }

    /// <summary>Sets the active task's challenge level through <see cref="UpdateTaskChallengeLevelAsync"/>, under the state lock.</summary>
    public void UpdateTaskChallengeLevel(string challengeLevel)
    {
        if (_activeTask is not { } task || string.IsNullOrWhiteSpace(challengeLevel)) return;
        _ = ObserveAsync(UpdateTaskChallengeLevelAsync(task.Id, challengeLevel), "challenge level");
    }

    /// <summary>How long closing waits for a running write; part of the app's 3 s exit budget (App.OnExit, BrainGodotRoot).</summary>
    private static readonly TimeSpan DisposeLockTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Saves what is pending and closes the store. INVARIANT: nothing is closed under a running write. When one still
    /// holds the state lock, the store is left open and the process exit closes it; a call after the write closes it.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        // Several owners close history on exit (the container, TaskSnapshotCoordinator, the history panel): once the
        // store is closed, later calls return without touching the disposed lock.
        if (Volatile.Read(ref _closed)) return;
        await _writeQueue.DisposeAsync();
        try
        {
            if (!await _stateLock.WaitAsync(DisposeLockTimeout))
            {
                Log.Warning("[SessionHistoryService] A history write was still running at exit; the store is left open for it.");
                return;
            }
        }
        catch (ObjectDisposedException)
        {
            return; // closed by an earlier call
        }

        await _repository.DisposeAsync();
        Volatile.Write(ref _closed, true);
        _stateLock.Dispose();
    }

    private bool _closed;
}
