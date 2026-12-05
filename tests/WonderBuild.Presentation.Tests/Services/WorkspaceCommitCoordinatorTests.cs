using System.Diagnostics;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>The commit and revert flows against a real git repository in the temp folder; editor and dialogs are fakes.</summary>
public sealed class WorkspaceCommitCoordinatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"WB_CommitFlow_{Guid.NewGuid():N}");
    private readonly EphemeralInMemorySessionRepository _repo = new();
    private readonly ScriptedConfirmation _confirmation = new();
    private readonly FakeCommitDialogService _dialog = new();
    private readonly FakeEditor _editor = new();
    private readonly FakeGate _gate = new();
    private readonly FakeProfiles _profiles = new();
    private readonly SuggestingModel _model = new();
    private SessionHistoryService _history = null!;

    public WorkspaceCommitCoordinatorTests()
    {
        Directory.CreateDirectory(_root);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "WonderBuild Test");
        Git("config", "user.email", "test@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\n");
        Git("add", "-A");
        Git("commit", "-q", "-m", "baseline");

        // With no task runs the default message is empty: the user types one.
        _dialog.OnShow = dialog =>
        {
            if (string.IsNullOrWhiteSpace(dialog.Message)) dialog.Message = "Hand-typed message";
        };
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(_root);
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        string output = p.StandardOutput.ReadToEnd();
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
        return output.Trim();
    }

    private async Task<(WorkspaceCommitCoordinator Coordinator, SessionRecord Session)> CreateAsync(IWorkspaceCommitRepository? commits = null)
    {
        _history = new SessionHistoryService(_repo);
        var session = await _history.CreateNewSessionAsync("s", "key", _root);
        var coordinator = new WorkspaceCommitCoordinator(
            _history, commits ?? _repo, new GitCliWorkspace(), _editor, _confirmation, _dialog, () => _gate,
            new CommitMessageDrafter(TestPrompts.Catalog, _model), () => _profiles);
        return (coordinator, session);
    }

    private async Task<TaskRecord> AddTaskAsync(Guid sessionId, int sequence, string title)
    {
        var task = new TaskRecord() with
        {
            Id = Guid.NewGuid(), SessionId = sessionId, Sequence = sequence, Title = title, UserPrompt = title,
            StartedAtUtc = DateTime.UtcNow, CompletedAtUtc = DateTime.UtcNow, Status = TaskRunStatus.Completed
        };
        await _repo.SaveTaskAsync(task);
        return task;
    }

    // git names the root by its real path: on macOS the temp folder /var/... is really /private/var/....
    private static string Canonical(string path)
    {
        string full = Path.GetFullPath(path).TrimEnd('\\', '/');
        return OperatingSystem.IsMacOS() && full.StartsWith("/private/", StringComparison.Ordinal) ? full["/private".Length..] : full;
    }

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_root, name), content);

    [Fact]
    public async Task Commit_RecordsTheCommitWithCoveredTasks_AndDefaultMessage()
    {
        var (coordinator, session) = await CreateAsync();
        var first = await AddTaskAsync(session.Id, 1, "Add the parser");
        var second = await AddTaskAsync(session.Id, 2, "Wire the parser");
        Write("a.txt", "two\n");
        Write("b.txt", "new\n");
        Guid? changedSession = null;
        coordinator.CommitsChanged += id => changedSession = id;

        var record = await coordinator.CommitAllAsync();

        Assert.NotNull(record);
        Assert.Equal("Wire the parser\n\n- Add the parser\n- Wire the parser", _dialog.LastDialog!.Message.Replace("\r\n", "\n"));
        Assert.Equal(new[] { "M  a.txt", "?  b.txt" }, _dialog.LastDialog.Files);
        Assert.Equal(Git("rev-parse", "HEAD"), record!.Sha);
        Assert.Equal(second.Id, record.AfterTaskId);
        Assert.Equal(new[] { first.Id, second.Id }, record.CoveredTaskIds);
        Assert.Equal(session.Id, changedSession);
        Assert.Single(await _repo.ListCommitsAsync(session.Id));
    }

    [Fact]
    public async Task SecondCommit_CoversOnlyTheTasksAfterTheFirst()
    {
        var (coordinator, session) = await CreateAsync();
        await AddTaskAsync(session.Id, 1, "First");
        Write("a.txt", "two\n");
        await coordinator.CommitAllAsync();
        var later = await AddTaskAsync(session.Id, 2, "Second");
        Write("a.txt", "three\n");

        var record = await coordinator.CommitAllAsync();

        Assert.Equal(new[] { later.Id }, record!.CoveredTaskIds);
        Assert.Equal("Second", _dialog.LastDialog!.Message);
    }

    [Fact]
    public async Task CancelledDialog_CommitsNothing()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        _dialog.Answer = false;

        Assert.Null(await coordinator.CommitAllAsync());

        Assert.Equal("baseline", Git("log", "-1", "--format=%s"));
        Assert.Empty(await _repo.ListCommitsAsync(session.Id));
    }

    [Theory]
    [InlineData(0, true, true)]  // Save all
    [InlineData(1, false, true)] // Commit anyway
    [InlineData(2, false, false)] // Cancel
    public async Task UnsavedEditors_AskSaveCommitAnywayOrCancel(int choice, bool expectSave, bool expectCommit)
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        _editor.Dirty = new[] { Path.Combine(_root, "a.txt") };
        _confirmation.Choices.Enqueue(choice);

        var record = await coordinator.CommitAllAsync();

        Assert.Equal(new[] { "Save all", "Commit anyway", "Cancel" }, _confirmation.LastChoices);
        Assert.Equal(expectSave, _editor.SaveAllCalls == 1);
        Assert.Equal(expectCommit, record != null);
    }

    [Fact]
    public async Task EditorNotConnected_AsksBeforeCommitting()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        _editor.IsConnected = false;
        _confirmation.Choices.Enqueue(0);

        Assert.NotNull(await coordinator.CommitAllAsync());
        Assert.Equal(new[] { "Commit anyway", "Cancel" }, _confirmation.LastChoices);
    }

    [Fact]
    public async Task GateLocked_RefusesWithTheReason()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        _gate.Reason = "Prompt execution is currently streaming.";
        _confirmation.Choices.Enqueue(0);

        Assert.Null(await coordinator.CommitAllAsync());

        Assert.Contains("streaming", _confirmation.LastMessage);
        Assert.Equal("baseline", Git("log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task Suggest_UsesTheModelWithTheDiff()
    {
        var (coordinator, session) = await CreateAsync();
        await AddTaskAsync(session.Id, 1, "Change a");
        Write("a.txt", "two\n");
        _dialog.OnShowAsync = dialog => ((WonderBuild.Presentation.Common.AsyncRelayCommand)dialog.SuggestCommand).ExecuteAsync();
        _model.Answer = "```\nUpdate a.txt\n```";

        var record = await coordinator.CommitAllAsync();

        Assert.Equal("Update a.txt", record!.Message);
        Assert.Contains("+two", _model.LastInput);
        Assert.Contains("- Change a", _model.LastInput);
    }

    [Fact]
    public async Task Suggest_IsUnavailableWithoutAProfile_AndCommitStillWorks()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        _profiles.Profile = null;
        _dialog.OnShow = dialog => dialog.Message = "Typed by hand";

        var record = await coordinator.CommitAllAsync();

        Assert.False(_dialog.LastDialog!.CanSuggestAtAll);
        Assert.Contains("No model profile", _dialog.LastDialog.SuggestToolTip);
        Assert.Equal("Typed by hand", record!.Message);
    }

    [Fact]
    public async Task Revert_WithUncommittedChanges_CommitsThemFirst_ThenReverts()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Write("b.txt", "later work\n");
        _confirmation.Choices.Enqueue(0); // Commit them first

        var revert = await coordinator.RevertAsync(commit);

        Assert.NotNull(revert);
        Assert.Equal(commit.Id, revert!.RevertsCommitId);
        Assert.Equal("one\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal("later work\n", File.ReadAllText(Path.Combine(_root, "b.txt")));
        var stored = await _repo.ListCommitsAsync(session.Id);
        Assert.Equal(3, stored.Count);
        Assert.Equal(revert.Id, stored.Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task Revert_WithUnsavedEditors_OffersOnlySaveOrCancel()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        _editor.Dirty = new[] { Path.Combine(_root, "a.txt") };
        _confirmation.Choices.Enqueue(1); // Cancel

        Assert.Null(await coordinator.RevertAsync(commit));

        Assert.Equal(new[] { "Save all", "Cancel" }, _confirmation.LastChoices);
        Assert.Equal("two\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
    }

    [Fact]
    public async Task Revert_OnConflict_ShowsTheFilesAndChangesNothing()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Write("a.txt", "three\n");
        await coordinator.CommitAllAsync();
        string head = Git("rev-parse", "HEAD");
        _confirmation.Choices.Enqueue(0); // OK on the failure

        Assert.Null(await coordinator.RevertAsync(commit));

        Assert.Contains("a.txt", _confirmation.LastMessage);
        Assert.Equal(head, Git("rev-parse", "HEAD"));
        Assert.All(await _repo.ListCommitsAsync(session.Id), c => Assert.Null(c.RevertedByCommitId));
    }

    [Fact]
    public async Task Revert_AlreadyRevertedInGit_RecordsThatRevert_InsteadOfRevertingAgain()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Git("revert", "--no-edit", commit.Sha); // made outside the app
        string head = Git("rev-parse", "HEAD");
        _confirmation.Choices.Enqueue(0); // OK on "Already reverted"

        var revert = await coordinator.RevertAsync(commit);

        Assert.Equal(head, revert!.Sha);
        Assert.Equal(head, Git("rev-parse", "HEAD"));
        Assert.Equal(0, _confirmation.ConfirmCalls); // no "Revert commit?" for a revert that already exists
        Assert.Equal("Already reverted", _confirmation.Titles.Last());
        var stored = await _repo.ListCommitsAsync(session.Id);
        Assert.Equal(revert.Id, stored.Single(c => c.Id == commit.Id).RevertedByCommitId);
        Assert.Equal(commit.Id, stored.Single(c => c.Id == revert.Id).RevertsCommitId);
    }

    [Fact]
    public async Task Revert_WhoseHistoryWriteFailed_IsRecordedFromGitByTheNextRevert()
    {
        var commits = new FailingCommitSaves(_repo);
        var (coordinator, session) = await CreateAsync(commits);
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        commits.FailNext = true;
        _confirmation.Choices.Enqueue(0); // OK on the failure

        Assert.Null(await coordinator.RevertAsync(commit));
        string gitRevert = Git("rev-parse", "HEAD");
        Assert.NotEqual(commit.Sha, gitRevert);
        Assert.Contains("Choose Revert on the commit again", _confirmation.LastMessage);
        Assert.All(await _repo.ListCommitsAsync(session.Id), c => Assert.Null(c.RevertedByCommitId));

        _confirmation.Choices.Enqueue(0); // OK on "Already reverted"
        var revert = await coordinator.RevertAsync(commit);

        Assert.Equal(gitRevert, revert!.Sha);
        Assert.Equal(gitRevert, Git("rev-parse", "HEAD")); // not reverted a second time
        Assert.Equal(revert.Id, (await _repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task Revert_FromAStaleCopyOfAnAlreadyRevertedCommit_DoesNotRecordTheRevertTwice()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        var revert = (await coordinator.RevertAsync(commit))!;

        // The timeline's copy of the commit is refreshed in the background; Revert is chosen on it before that.
        _confirmation.Choices.Enqueue(0); // OK on any message
        await coordinator.RevertAsync(commit);

        var stored = await _repo.ListCommitsAsync(session.Id);
        Assert.Single(stored, c => c.Sha == revert.Sha);
        Assert.Equal(revert.Id, stored.Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task Revert_ReRevertedAndRevertedAgainInGit_RecordsTheLastRevert()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Git("revert", "--no-edit", commit.Sha);
        Git("revert", "--no-edit", "HEAD"); // the changes are back
        Git("revert", "--no-edit", "HEAD"); // and undone again
        string head = Git("rev-parse", "HEAD");
        _confirmation.Choices.Enqueue(0); // OK on "Already reverted"

        var revert = await coordinator.RevertAsync(commit);

        Assert.Equal(head, revert?.Sha);
        Assert.Equal(head, Git("rev-parse", "HEAD")); // not reverted a fourth time
        Assert.Equal(revert!.Id, (await _repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task Revert_WhoseGitRevertWasItselfReverted_RevertsAgain()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Git("revert", "--no-edit", commit.Sha);
        Git("revert", "--no-edit", "HEAD"); // the changes are back
        string head = Git("rev-parse", "HEAD");

        var revert = await coordinator.RevertAsync(commit);

        Assert.NotNull(revert);
        Assert.NotEqual(head, revert!.Sha);
        Assert.Equal(1, _confirmation.ConfirmCalls);
        Assert.Equal("one\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal(revert.Id, (await _repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    /// <summary>The commit store, except that the next combined save fails once while <see cref="FailNext"/> is set.</summary>
    private sealed class FailingCommitSaves(IWorkspaceCommitRepository inner) : IWorkspaceCommitRepository
    {
        public bool FailNext { get; set; }

        public Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default) => inner.ListCommitsAsync(sessionId, ct);

        public Task SaveCommitAsync(WorkspaceCommitRecord commit, CancellationToken ct = default) => inner.SaveCommitAsync(commit, ct);

        public Task SaveCommitsAsync(IReadOnlyList<WorkspaceCommitRecord> commits, CancellationToken ct = default)
        {
            if (!FailNext) return inner.SaveCommitsAsync(commits, ct);
            FailNext = false;
            return Task.FromException(new IOException("The history store is busy."));
        }
    }

    [Fact]
    public async Task ShowChanges_SendsRepositoryRootAndFilesToTheEditor()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;

        await coordinator.ShowChangesAsync(commit);

        var shown = _editor.Shown!;
        Assert.Equal(Canonical(_root), Canonical(shown.RepositoryRoot), ignoreCase: true);
        Assert.Equal(commit.Sha, shown.Sha);
        Assert.Equal(commit.ParentSha, shown.ParentSha);
        Assert.Equal(new[] { "M a.txt" }, shown.Files.Select(f => $"{f.Status} {f.Path}"));
    }

    [Fact]
    public async Task ShowChanges_ExplainsInsteadOfAskingAnEditorWithoutADiffView()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        _editor.HostCapabilities = HandsProtocol.LegacyVsCodeHost.Capabilities with { DiffView = false };
        _confirmation.Choices.Enqueue(0); // OK on the explanation

        await coordinator.ShowChangesAsync(commit);

        Assert.Null(_editor.Shown);
        Assert.Contains("cannot show a commit's changes", _confirmation.LastMessage);
    }

    [Fact]
    public void CoveredSinceLastCommit_FallsBackToTimeWhenTheAnchorTaskIsGone()
    {
        var now = DateTime.UtcNow;
        TaskHeaderRecord Header(int seq, DateTime started) =>
            new(Guid.NewGuid(), Guid.Empty, seq, $"T{seq}", null, started, started, TaskRunStatus.Completed, TaskMutationSummary.Empty);
        var before = Header(1, now.AddMinutes(-10));
        var after = Header(2, now.AddMinutes(5));
        var commit = new WorkspaceCommitRecord() with { CreatedAtUtc = now, AfterTaskId = Guid.NewGuid() };

        var covered = WorkspaceCommitCoordinator.CoveredSinceLastCommit(new[] { before, after }, new[] { commit });

        Assert.Equal(new[] { after.Id }, covered.Select(t => t.Id));
    }

    [Fact]
    public async Task Commit_RaisesBusyStateChanged_AndClearsIsBusyAfterwards()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        var busyStates = new List<bool>();
        coordinator.BusyStateChanged += () => busyStates.Add(coordinator.IsBusy);

        var record = await coordinator.CommitAllAsync();

        Assert.NotNull(record);
        Assert.Equal(new[] { true, false }, busyStates);
        Assert.False(coordinator.IsBusy);
    }

    [Fact]
    public async Task Revert_OfflineWithUncommittedChanges_AsksEditorNotConnectedOnlyOnce()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Write("b.txt", "later work\n");
        _editor.IsConnected = false;
        _confirmation.Choices.Enqueue(0); // Editor not connected -> Revert anyway
        _confirmation.Choices.Enqueue(0); // Uncommitted changes -> Commit them first

        var revert = await coordinator.RevertAsync(commit);

        Assert.NotNull(revert);
        Assert.Equal(2, _confirmation.Titles.Count);
        Assert.Equal(new[] { "Editor not connected", "Uncommitted changes" }, _confirmation.Titles);
    }

    [Fact]
    public void CoveredSinceLastCommit_ExcludesAskPlanAndLegacyBug_AndAdvancesPastAskAnchor()
    {
        var now = DateTime.UtcNow;
        TaskHeaderRecord Header(int seq, string? promptType, bool ranPipeline = false) =>
            new(Guid.NewGuid(), Guid.Empty, seq, $"T{seq}", null, now.AddMinutes(seq), now.AddMinutes(seq),
                TaskRunStatus.Completed, TaskMutationSummary.Empty, PromptType: promptType, RanTaskPipeline: ranPipeline);

        var askBefore = Header(1, "Ask");
        var plan = Header(2, "Plan");
        var legacyBug = Header(3, "Bug", ranPipeline: false);
        var task = Header(4, "Task", ranPipeline: true);
        var pipelineBug = Header(5, "Bug", ranPipeline: true);
        var askAfter = Header(6, "Ask");

        var all = new[] { askBefore, plan, legacyBug, task, pipelineBug, askAfter };

        // Initial commit covers only code-changing runs (Task and pipeline Bug).
        var initialCovered = WorkspaceCommitCoordinator.CoveredSinceLastCommit(all, Array.Empty<WorkspaceCommitRecord>());
        Assert.Equal(new[] { task.Id, pipelineBug.Id }, initialCovered.Select(t => t.Id));

        // After committing at `askAfter`, a later Ask/Plan stays excluded and earlier tasks stay excluded.
        var lastCommit = new WorkspaceCommitRecord() with { CreatedAtUtc = now.AddMinutes(7), AfterTaskId = askAfter.Id };
        var taskAfter = Header(7, "Task", ranPipeline: true);
        var laterCovered = WorkspaceCommitCoordinator.CoveredSinceLastCommit(all.Append(taskAfter).ToList(), new[] { lastCommit });
        Assert.Equal(new[] { taskAfter.Id }, laterCovered.Select(t => t.Id));
    }

    [Fact]
    public async Task CommitDialog_CancelWhileSuggestIsRunning_CompletesSafely()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new CommitDialogViewModel(
            "main",
            new[] { "M  a.txt" },
            "initial",
            async ct =>
            {
                entered.SetResult();
                using var _ = ct.Register(() => release.TrySetCanceled(ct));
                await release.Task;
                return "never";
            },
            null);

        var suggestTask = ((WonderBuild.Presentation.Common.AsyncRelayCommand)dialog.SuggestCommand).ExecuteAsync();
        await entered.Task;

        dialog.NotifyClosed();
        await suggestTask;

        Assert.False(await dialog.Result);
        Assert.False(dialog.IsSuggesting);
    }

    private string SetupBareRemoteWithUpstream()
    {
        string bare = Path.Combine(Path.GetTempPath(), $"WB_Remote_{Guid.NewGuid():N}.git");
        Directory.CreateDirectory(bare);
        var init = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        init.ArgumentList.Add("-C");
        init.ArgumentList.Add(bare);
        init.ArgumentList.Add("init");
        init.ArgumentList.Add("--bare");
        init.ArgumentList.Add("-q");
        init.ArgumentList.Add("-b");
        init.ArgumentList.Add("main");
        using (var p = Process.Start(init)!) { p.WaitForExit(); Assert.Equal(0, p.ExitCode); }

        Git("remote", "add", "origin", bare);
        Git("push", "-q", "-u", "origin", "main");
        return bare;
    }

    private static void DeleteBareRemote(string bare)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(bare, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(bare, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task Push_ConfirmsAndPushesToUpstream_AndReportsBusyState()
    {
        string bare = SetupBareRemoteWithUpstream();
        try
        {
            var (coordinator, _) = await CreateAsync();
            Write("a.txt", "two\n");
            await coordinator.CommitAllAsync();
            _confirmation.Choices.Enqueue(0); // OK on result dialog
            var busyStates = new List<bool>();
            coordinator.BusyStateChanged += () => busyStates.Add(coordinator.IsBusy);

            var result = await coordinator.PushAsync();

            Assert.NotNull(result);
            Assert.Equal("main", result!.Branch);
            Assert.Equal("origin/main", result.Upstream);
            Assert.Equal(1, _confirmation.ConfirmCalls);
            Assert.Contains("1 commit", _confirmation.LastConfirmMessage);
            Assert.Equal(new[] { true, false }, busyStates);
            Assert.False(coordinator.IsBusy);
        }
        finally
        {
            DeleteBareRemote(bare);
        }
    }

    [Fact]
    public async Task Push_CancelledConfirmation_DoesNotPush()
    {
        string bare = SetupBareRemoteWithUpstream();
        try
        {
            var (coordinator, _) = await CreateAsync();
            string remoteBefore = Git("rev-parse", "origin/main");
            Write("a.txt", "two\n");
            await coordinator.CommitAllAsync();
            _confirmation.ConfirmResult = false;

            var result = await coordinator.PushAsync();

            Assert.Null(result);
            Assert.Equal(1, _confirmation.ConfirmCalls);
            Assert.Equal(remoteBefore, Git("rev-parse", "origin/main"));
        }
        finally
        {
            DeleteBareRemote(bare);
        }
    }

    [Fact]
    public async Task Push_WhenAlreadyUpToDate_ShowsMessageAndDoesNotConfirm()
    {
        string bare = SetupBareRemoteWithUpstream();
        try
        {
            var (coordinator, _) = await CreateAsync();
            _confirmation.Choices.Enqueue(0); // OK on failure/info dialog

            var result = await coordinator.PushAsync();

            Assert.Null(result);
            Assert.Equal(0, _confirmation.ConfirmCalls);
            Assert.Contains("no commits ahead", _confirmation.LastMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteBareRemote(bare);
        }
    }

    [Fact]
    public async Task Push_WithUncommittedChanges_NotesThemInConfirmation()
    {
        string bare = SetupBareRemoteWithUpstream();
        try
        {
            var (coordinator, _) = await CreateAsync();
            Write("a.txt", "two\n");
            await coordinator.CommitAllAsync();
            Write("a.txt", "dirty\n");
            _confirmation.Choices.Enqueue(0); // OK on result dialog

            var result = await coordinator.PushAsync();

            Assert.NotNull(result);
            Assert.Contains("uncommitted changes", _confirmation.LastConfirmMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteBareRemote(bare);
        }
    }

    [Fact]
    public async Task Push_WhenGateLocked_RefusesWithReason()
    {
        var (coordinator, _) = await CreateAsync();
        _gate.Reason = "Prompt execution is currently streaming.";
        _confirmation.Choices.Enqueue(0); // OK on failure dialog

        Assert.Null(await coordinator.PushAsync());
        Assert.Contains("streaming", _confirmation.LastMessage);
    }

    private sealed class ScriptedConfirmation : IUserConfirmationService
    {
        public Queue<int> Choices { get; } = new();
        public List<string> Titles { get; } = new();
        public IReadOnlyList<string>? LastChoices { get; private set; }
        public string LastMessage { get; private set; } = string.Empty;
        public bool ConfirmResult { get; set; } = true;
        public int ConfirmCalls { get; private set; }
        public string LastConfirmTitle { get; private set; } = string.Empty;
        public string LastConfirmMessage { get; private set; } = string.Empty;

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            ConfirmCalls++;
            LastConfirmTitle = title;
            LastConfirmMessage = message;
            return Task.FromResult(ConfirmResult);
        }

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Titles.Add(title);
            LastMessage = message;
            if (choices.Count > 1) LastChoices = choices;
            if (Choices.Count == 0) throw new InvalidOperationException($"Unexpected choice dialog '{title}': {message}");
            return Task.FromResult(Choices.Dequeue());
        }
    }

    private sealed class FakeEditor : IEditorWorkspaceActions
    {
        public bool IsConnected { get; set; } = true;
        public HostCapabilities HostCapabilities { get; set; } = HandsProtocol.LegacyVsCodeHost.Capabilities;
        public IReadOnlyList<string> Dirty { get; set; } = Array.Empty<string>();
        public int SaveAllCalls { get; private set; }
        public ShowCommitChangesPayload? Shown { get; private set; }

        public Task<IReadOnlyList<string>> ListDirtyFilesAsync(CancellationToken ct = default) => Task.FromResult(Dirty);

        public Task<IReadOnlyList<string>> SaveAllAsync(CancellationToken ct = default)
        {
            SaveAllCalls++;
            Dirty = Array.Empty<string>();
            return Task.FromResult(Dirty);
        }

        public Task ShowCommitChangesAsync(ShowCommitChangesPayload payload, CancellationToken ct = default)
        {
            Shown = payload;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGate : ISessionInteractionGate
    {
        public string? Reason { get; set; }
        public bool CanSwitchSession => Reason == null;
        public bool CanSwitchTask => Reason == null;
        public bool CanSelectLiveSession => Reason == null;
        public bool CanCreateSession => Reason == null;
        public bool CanDeleteSession => Reason == null;
        public string? LockReason => Reason;
        public event Action? GateStateChanged { add { } remove { } }
        public void SetExecutingSwitch(bool isExecuting) { }
    }

    private sealed class FakeProfiles : IAgentProfileProvider
    {
        public ModelProviderConfig? Profile { get; set; } = new() { ProfileName = "Test" };
        public ModelProviderConfig? GetActiveProfileConfig() => Profile;
        public string SelectedReasoningLevel => "Low";
    }

    private sealed class SuggestingModel : IJournalCompactionModel
    {
        public string Answer { get; set; } = "Suggested";
        public string LastInput { get; private set; } = string.Empty;

        public Task<string> CompleteAsync(
            ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
            CancellationToken ct)
        {
            Assert.Equal("CommitMessage", phaseName);
            LastInput = messages[^1].Content;
            return Task.FromResult(Answer);
        }
    }
}
