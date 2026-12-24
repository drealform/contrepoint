using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Workspace commits from the task timeline (docs/workspace-commits.md): commit everything in the session's workspace
/// folder, revert a commit with a new one, and show a commit's changes in the editor. Failures are shown to the user
/// here; a cancelled step ends quietly.
/// </summary>
public sealed class WorkspaceCommitCoordinator
{
    private const string FailureTitle = "Workspace commit";
    private const string PushFailureTitle = "Git push";

    private readonly SessionHistoryService _history;
    private readonly IWorkspaceCommitRepository _commits;
    private readonly IWorkspaceGit _git;
    private readonly IEditorWorkspaceActions _editor;
    private readonly IUserConfirmationService _confirmation;
    private readonly ICommitDialogService _dialogs;
    private readonly Func<ISessionInteractionGate> _gate;
    private readonly CommitMessageDrafter _drafter;
    private readonly Func<IAgentProfileProvider> _profiles;
    private readonly SemaphoreSlim _busy = new(1, 1);

    public WorkspaceCommitCoordinator(
        SessionHistoryService history,
        IWorkspaceCommitRepository commits,
        IWorkspaceGit git,
        IEditorWorkspaceActions editor,
        IUserConfirmationService confirmation,
        ICommitDialogService dialogs,
        Func<ISessionInteractionGate> gate,
        CommitMessageDrafter drafter,
        Func<IAgentProfileProvider> profiles)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _commits = commits ?? throw new ArgumentNullException(nameof(commits));
        _git = git ?? throw new ArgumentNullException(nameof(git));
        _editor = editor ?? throw new ArgumentNullException(nameof(editor));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _drafter = drafter ?? throw new ArgumentNullException(nameof(drafter));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
    }

    /// <summary>Raised with the session id after a commit or revert was recorded.</summary>
    public event Action<Guid>? CommitsChanged;

    /// <summary>Raised when <see cref="IsBusy"/> changes.</summary>
    public event Action? BusyStateChanged;

    public bool IsBusy => _busy.CurrentCount == 0;

    public Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default) =>
        _commits.ListCommitsAsync(sessionId, ct);

    /// <summary>Commits every change in the workspace folder after the commit dialog. Returns the commit, or null.</summary>
    public async Task<WorkspaceCommitRecord?> CommitAllAsync(CancellationToken ct = default)
    {
        if (!await _busy.WaitAsync(0, ct)) return null;
        BusyStateChanged?.Invoke();
        try
        {
            return await RunGuardedAsync(() => CommitAllCoreAsync(ct), ct);
        }
        finally
        {
            _busy.Release();
            BusyStateChanged?.Invoke();
        }
    }

    /// <summary>Reverts the commit with a new commit; uncommitted changes are committed first. Returns the revert, or null.</summary>
    public async Task<WorkspaceCommitRecord?> RevertAsync(WorkspaceCommitRecord commit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        if (!await _busy.WaitAsync(0, ct)) return null;
        BusyStateChanged?.Invoke();
        try
        {
            return await RunGuardedAsync(() => RevertCoreAsync(commit, ct), ct);
        }
        finally
        {
            _busy.Release();
            BusyStateChanged?.Invoke();
        }
    }

    /// <summary>Pushes committed changes on the current branch to its configured upstream after confirmation.</summary>
    public async Task<GitPushResult?> PushAsync(CancellationToken ct = default)
    {
        if (!await _busy.WaitAsync(0, ct)) return null;
        BusyStateChanged?.Invoke();
        try
        {
            return await RunGuardedAsync(() => PushCoreAsync(ct), ct, PushFailureTitle);
        }
        finally
        {
            _busy.Release();
            BusyStateChanged?.Invoke();
        }
    }

    public async Task ShowChangesAsync(WorkspaceCommitRecord commit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(commit);
        await RunGuardedAsync<bool>(async () =>
        {
            if (!_editor.IsConnected) throw new InvalidOperationException("Connect VS Code to see the commit's changes.");
            if (!_editor.HostCapabilities.DiffView)
            {
                throw new InvalidOperationException(
                    "The connected editor cannot show a commit's changes. Open the commit in your Git tool instead.");
            }
            if (commit.Files.Count == 0) throw new InvalidOperationException("The commit changed no files in this workspace.");

            var status = await _git.GetStatusAsync(RequireWorkspaceRoot(), ct);
            await _editor.ShowCommitChangesAsync(new ShowCommitChangesPayload(
                status.RepositoryRoot,
                commit.Sha,
                commit.ParentSha,
                $"{commit.ShortSha} {FirstLine(commit.Message)}",
                commit.Files.Select(f => new CommitFileChangePayload(f.Status, f.Path)).ToList()), ct);
            return true;
        }, ct);
    }

    private async Task<WorkspaceCommitRecord?> CommitAllCoreAsync(CancellationToken ct, bool skipEditorCheck = false)
    {
        if (!CheckGate()) return null;
        var session = _history.ActiveSession ?? throw new InvalidOperationException("There is no active session.");
        string root = RequireWorkspaceRoot();

        if (!skipEditorCheck && !await SettleUnsavedEditorsAsync(allowCommitAnyway: true, ct)) return null;

        var status = await _git.GetStatusAsync(root, ct);
        if (status.Branch == null) throw new InvalidOperationException("HEAD is detached: commits are made on the current branch only.");
        if (status.IsClean) throw new InvalidOperationException("There is nothing to commit in the workspace folder.");

        var headers = await _history.ListTaskHeadersAsync(session.Id, ct);
        var previous = await _commits.ListCommitsAsync(session.Id, ct);
        var covered = CoveredSinceLastCommit(headers, previous);

        var dialog = new CommitDialogViewModel(
            status.Branch,
            status.Changes.Select(c => $"{c.Status}  {c.Path}").ToList(),
            CommitMessageDrafter.BuildDefault(covered),
            BuildSuggest(root, covered, out string? unavailable),
            unavailable);
        if (!await _dialogs.ShowAsync(dialog, ct)) return null;
        if (string.IsNullOrWhiteSpace(dialog.Message)) throw new InvalidOperationException("The commit message is empty.");

        var commit = await _git.CommitAllAsync(root, dialog.Message, ct);
        var record = new WorkspaceCommitRecord(
            Guid.NewGuid(), session.Id, commit.Sha, commit.ParentSha, commit.Branch, dialog.Message.Trim(), DateTime.UtcNow,
            LatestTaskId(headers), covered.Select(t => t.Id).ToList(), ToCommittedFiles(commit.Files));
        // Git already recorded the commit; don't let a late cancellation drop it from history.
        try
        {
            await _commits.SaveCommitAsync(record, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[Commit] Committed {Sha} on {Branch}, but history could not record it.", record.ShortSha, record.Branch);
            throw new InvalidOperationException(
                $"Git committed the changes as {record.ShortSha} on {record.Branch}, but the timeline could not record it ({ex.Message}). " +
                "The commit is in Git; to undo it, use Git itself.", ex);
        }
        Serilog.Log.Information("[Commit] Committed {Sha} on {Branch} ({Files} files).", record.ShortSha, record.Branch, record.Files.Count);
        CommitsChanged?.Invoke(session.Id);
        return record;
    }

    private async Task<WorkspaceCommitRecord?> RevertCoreAsync(WorkspaceCommitRecord shown, CancellationToken ct)
    {
        if (!CheckGate()) return null;
        var session = _history.ActiveSession ?? throw new InvalidOperationException("There is no active session.");
        if (shown.SessionId != session.Id) throw new InvalidOperationException("The commit belongs to another session.");

        // INVARIANT: decided on the stored commit, read inside the busy gate. The timeline's copy is refreshed in the
        // background after a revert; acting on it, a second Revert would record the same Git revert again.
        var commit = (await _commits.ListCommitsAsync(session.Id, ct)).FirstOrDefault(c => c.Id == shown.Id)
            ?? throw new InvalidOperationException($"Commit {shown.ShortSha} is no longer in the timeline.");
        if (commit.IsReverted) throw new InvalidOperationException($"Commit {commit.ShortSha} is already reverted.");
        string root = RequireWorkspaceRoot();

        // Git may already hold the revert: one whose history write failed, or one made outside the app. History takes
        // it from Git (matched by SHA) instead of reverting a second time.
        if (await FindStandingRevertAsync(root, commit.Sha, ct) is { } existing)
        {
            var recorded = await RecordRevertAsync(session.Id, commit, existing);
            await _confirmation.ChooseAsync(
                "Already reverted",
                $"Git already has {recorded.ShortSha} reverting {commit.ShortSha} \"{FirstLine(commit.Message)}\", so nothing " +
                "was reverted again. The timeline now shows it.",
                new[] { "OK" }, CancellationToken.None);
            return recorded;
        }

        bool confirmed = await _confirmation.ConfirmAsync(
            "Revert commit?",
            $"Revert {commit.ShortSha} \"{FirstLine(commit.Message)}\"?\n\nA new commit on the current branch undoes its " +
            "changes. Nothing is deleted from history, and the revert can itself be reverted.", ct);
        if (!confirmed) return null;

        if (!await SettleUnsavedEditorsAsync(allowCommitAnyway: false, ct)) return null;

        var status = await _git.GetStatusAsync(root, ct);
        if (!status.IsClean)
        {
            int choice = await _confirmation.ChooseAsync(
                "Uncommitted changes",
                $"The workspace folder has {status.Changes.Count} uncommitted {(status.Changes.Count == 1 ? "change" : "changes")}. " +
                "Commit them first, then revert?",
                new[] { "Commit them first", "Cancel" }, ct);
            if (choice != 0) return null;
            if (await CommitAllCoreAsync(ct, skipEditorCheck: true) == null) return null;
        }

        var result = await _git.RevertAsync(root, commit.Sha, ct);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                result.ConflictFiles.Count > 0
                    ? $"Reverting {commit.ShortSha} conflicts with later changes, so it was not done and nothing changed.\n\nConflicting files:\n" + string.Join("\n", result.ConflictFiles)
                    : $"Reverting {commit.ShortSha} failed, so nothing changed." + (string.IsNullOrWhiteSpace(result.Error) ? string.Empty : "\n\n" + result.Error));
        }

        // INVARIANT: Git has created the revert commit, so nothing from here on may be cancelled: history must get
        // both records, together. If it cannot, the next Revert of this commit finds the revert in Git by SHA and
        // records it then (FindStandingRevertAsync), so it is never reverted twice.
        WorkspaceCommitRecord revert;
        try
        {
            revert = await RecordRevertAsync(session.Id, commit, result.Commit!);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Error(ex, "[Commit] Reverted {Sha} with {RevertSha}, but history could not record it.", commit.ShortSha, result.Commit!.Sha);
            throw new InvalidOperationException(
                $"Git reverted {commit.ShortSha}, but the timeline could not record it ({ex.Message}). Choose Revert on the " +
                "commit again to record it: Git will not revert it a second time.", ex);
        }

        Serilog.Log.Information("[Commit] Reverted {Sha} with {RevertSha}.", commit.ShortSha, revert.ShortSha);
        return revert;
    }

    /// <summary>
    /// The commit in HEAD's history that leaves <paramref name="sha"/>'s changes undone: the last of its revert chain
    /// when that chain is odd (a revert of the revert brings the changes back, so the commit can be reverted again);
    /// null when there is none.
    /// </summary>
    private async Task<GitCommitInfo?> FindStandingRevertAsync(string root, string sha, CancellationToken ct)
    {
        // The chain revert, revert of the revert, ...: an odd length leaves the changes undone, and its last commit is
        // the one that stands. Bounded, as a guard against a history that loops.
        GitCommitInfo? last = null;
        int length = 0;
        for (string current = sha; length < MaxRevertChain && await _git.FindRevertOfAsync(root, current, ct) is { } next; current = next.Sha)
        {
            last = next;
            length++;
        }

        return length % 2 == 1 ? last : null;
    }

    private const int MaxRevertChain = 64;

    /// <summary>
    /// Records Git's <paramref name="reverted"/> commit as the revert of <paramref name="commit"/>: both records together.
    /// Not cancellable: Git already holds the revert.
    /// </summary>
    private async Task<WorkspaceCommitRecord> RecordRevertAsync(Guid sessionId, WorkspaceCommitRecord commit, GitCommitInfo reverted)
    {
        var headers = await _history.ListTaskHeadersAsync(sessionId, CancellationToken.None);
        var revert = new WorkspaceCommitRecord(
            Guid.NewGuid(), sessionId, reverted.Sha, reverted.ParentSha, reverted.Branch,
            $"Revert \"{FirstLine(commit.Message)}\"", DateTime.UtcNow, LatestTaskId(headers), Array.Empty<Guid>(),
            ToCommittedFiles(reverted.Files), RevertsCommitId: commit.Id);
        await _commits.SaveCommitsAsync(new[] { revert, commit with { RevertedByCommitId = revert.Id } }, CancellationToken.None);
        CommitsChanged?.Invoke(sessionId);
        return revert;
    }

    private async Task<GitPushResult?> PushCoreAsync(CancellationToken ct)
    {
        if (!CheckGate()) return null;
        string root = RequireWorkspaceRoot();

        var preview = await _git.GetPushPreviewAsync(root, ct);
        if (preview.Upstream == null)
        {
            throw new InvalidOperationException(
                $"Branch '{preview.Branch}' has no upstream branch configured. Push it once from Git (e.g. git push -u origin {preview.Branch}) to set its upstream.");
        }

        int ahead = preview.AheadCount ?? 0;
        if (ahead == 0)
        {
            throw new InvalidOperationException(
                $"Nothing to push: '{preview.Branch}' has no commits ahead of '{preview.Upstream}'.");
        }

        string commitPhrase = ahead == 1 ? "1 commit" : $"{ahead} commits";
        string dirtyNote = preview.HasUncommittedChanges
            ? "\n\nNote: the workspace folder also has uncommitted changes (only committed changes are pushed)."
            : string.Empty;
        bool confirmed = await _confirmation.ConfirmAsync(
            "Git push?",
            $"Push {commitPhrase} from '{preview.Branch}' to '{preview.Upstream}'" +
            (preview.DisplayDestination is { } destination ? $" at {destination}" : string.Empty) + $"?{dirtyNote}",
            ct);
        if (!confirmed) return null;

        // The preview the user confirmed: the push sends that commit to that upstream, or nothing if either changed.
        var result = await _git.PushAsync(root, preview, ct);
        Serilog.Log.Information("[GitPush] Pushed {Count} commit(s) from {Branch} to {Upstream}.", ahead, result.Branch, result.Upstream);
        await _confirmation.ChooseAsync(
            PushFailureTitle,
            result.AlreadyUpToDate
                ? $"'{result.Branch}' is already up to date with '{result.Upstream}'."
                : $"Pushed {commitPhrase} from '{result.Branch}' to '{result.Upstream}'.",
            new[] { "OK" },
            CancellationToken.None);
        return result;
    }

    /// <summary>
    /// Unsaved editors: Save all, (for a commit) Commit anyway, or Cancel. Without a connected editor they cannot be
    /// checked, which the user is told. Returns false when the user cancelled.
    /// </summary>
    private async Task<bool> SettleUnsavedEditorsAsync(bool allowCommitAnyway, CancellationToken ct)
    {
        string proceed = allowCommitAnyway ? "Commit anyway" : "Revert anyway";
        if (!_editor.IsConnected)
        {
            int blind = await _confirmation.ChooseAsync(
                "Editor not connected",
                "VS Code is not connected, so unsaved editor changes cannot be checked or saved. Only what is saved on disk is used.",
                new[] { proceed, "Cancel" }, ct);
            return blind == 0;
        }

        var dirty = await _editor.ListDirtyFilesAsync(ct);
        if (dirty.Count == 0) return true;

        var choices = allowCommitAnyway ? new[] { "Save all", "Commit anyway", "Cancel" } : new[] { "Save all", "Cancel" };
        string detail = allowCommitAnyway
            ? "Save them first, or commit what is on disk and leave the unsaved edits in the editor?"
            : "A revert rewrites files on disk, so they must be saved first.";
        int choice = await _confirmation.ChooseAsync(
            "Unsaved editors",
            $"{dirty.Count} {(dirty.Count == 1 ? "file has" : "files have")} unsaved changes:\n{FileList(dirty)}\n\n{detail}",
            choices, ct);
        if (choice == choices.Length - 1) return false;
        if (allowCommitAnyway && choice == 1) return true;

        var remaining = await _editor.SaveAllAsync(ct);
        if (remaining.Count > 0) throw new InvalidOperationException($"These files could not be saved:\n{FileList(remaining)}");
        return true;
    }

    private Func<CancellationToken, Task<string>>? BuildSuggest(
        string root, IReadOnlyList<TaskHeaderRecord> covered, out string? unavailableReason)
    {
        var profiles = _profiles();
        if (profiles.GetActiveProfileConfig() is not { } profile)
        {
            unavailableReason = "No model profile is set up: add one in Settings.";
            return null;
        }

        unavailableReason = null;
        string? effort = PhaseProfileResolver.ResolvePlanReasoningEffort(profile, profiles.SelectedReasoningLevel);
        return async token =>
        {
            string changes = await _git.DescribeChangesAsync(root, CommitMessageDrafter.MaxChangeChars, token);
            return await _drafter.SuggestAsync(profile, effort, covered, changes, token);
        };
    }

    /// <summary>The finished code-changing task runs after the task the session's last commit was drawn after.</summary>
    internal static IReadOnlyList<TaskHeaderRecord> CoveredSinceLastCommit(
        IReadOnlyList<TaskHeaderRecord> headers, IReadOnlyList<WorkspaceCommitRecord> commits)
    {
        var finished = headers
            .Where(h => h.Status != TaskRunStatus.Running && PromptTypes.IsTaskLike(RecordedPromptType.Of(h)))
            .OrderBy(h => h.Sequence)
            .ToList();
        var last = commits.OrderBy(c => c.CreatedAtUtc).LastOrDefault();
        if (last == null) return finished;

        var anchor = last.AfterTaskId is { } id ? headers.FirstOrDefault(h => h.Id == id) : null;
        return anchor != null
            ? finished.Where(h => h.Sequence > anchor.Sequence).ToList()
            : finished.Where(h => h.StartedAtUtc > last.CreatedAtUtc).ToList();
    }

    private static Guid? LatestTaskId(IReadOnlyList<TaskHeaderRecord> headers) =>
        headers.OrderBy(h => h.Sequence).LastOrDefault()?.Id;

    private static IReadOnlyList<CommittedFile> ToCommittedFiles(IReadOnlyList<GitFileChange> files) =>
        files.Select(f => new CommittedFile(f.Status, f.Path)).ToList();

    private bool CheckGate()
    {
        var gate = _gate();
        if (gate.CanSwitchTask) return true;
        throw new InvalidOperationException($"Not now: {gate.LockReason ?? "the session is busy"}.");
    }

    private string RequireWorkspaceRoot()
    {
        string? root = _history.ActiveSession?.WorkspaceRootPath;
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("This session has no workspace folder.");
        return root;
    }

    private async Task<T?> RunGuardedAsync<T>(Func<Task<T?>> action, CancellationToken ct, string failureTitle = FailureTitle)
    {
        try
        {
            return await action();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return default;
        }
        catch (Exception error) when (error is InvalidOperationException or GitCommandException or IOException)
        {
            Serilog.Log.Warning(error, "[Commit] {Message}", error.Message);
            await _confirmation.ChooseAsync(failureTitle, error.Message, new[] { "OK" }, CancellationToken.None);
            return default;
        }
    }

    private static string FileList(IReadOnlyList<string> files) =>
        string.Join("\n", files.Take(12)) + (files.Count > 12 ? $"\n… and {files.Count - 12} more" : string.Empty);

    private static string FirstLine(string text)
    {
        int end = text.IndexOfAny(new[] { '\r', '\n' });
        return (end < 0 ? text : text[..end]).Trim();
    }
}
