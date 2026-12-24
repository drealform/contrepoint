using System.Diagnostics;
using System.Text;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Vcs;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// Coordinator commit, revert, show-changes, and push flows against an in-memory <see cref="IWorkspaceGit"/>.
/// End-to-end real-git integration lives in <see cref="WorkspaceCommitCoordinatorGitSmokeTests"/> (<c>Category=Git</c>).
/// </summary>
public sealed class WorkspaceCommitCoordinatorTests
{
    private const string FakeRoot = @"C:\FakeWorkspace\Repo";

    private readonly InMemoryWorkspaceGit _git = new(FakeRoot);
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
        _git.Write("a.txt", "one\n");
        _git.CommitDirectly("baseline");

        _dialog.OnShow = dialog =>
        {
            if (string.IsNullOrWhiteSpace(dialog.Message)) dialog.Message = "Hand-typed message";
        };
    }

    private async Task<(WorkspaceCommitCoordinator Coordinator, SessionRecord Session)> CreateAsync(IWorkspaceCommitRepository? commits = null)
    {
        _history = new SessionHistoryService(_repo);
        var session = await _history.CreateNewSessionAsync("s", "key", FakeRoot);
        var coordinator = new WorkspaceCommitCoordinator(
            _history, commits ?? _repo, _git, _editor, _confirmation, _dialog, () => _gate,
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

    private void Write(string name, string content) => _git.Write(name, content);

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
        Assert.Equal(_git.HeadSha, record!.Sha);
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

        Assert.Equal("baseline", _git.HeadMessage);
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
        _editor.Dirty = new[] { Path.Combine(FakeRoot, "a.txt") };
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
        Assert.Equal("baseline", _git.HeadMessage);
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
        Assert.Equal("one\n", _git.Read("a.txt"));
        Assert.Equal("later work\n", _git.Read("b.txt"));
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
        _editor.Dirty = new[] { Path.Combine(FakeRoot, "a.txt") };
        _confirmation.Choices.Enqueue(1); // Cancel

        Assert.Null(await coordinator.RevertAsync(commit));

        Assert.Equal(new[] { "Save all", "Cancel" }, _confirmation.LastChoices);
        Assert.Equal("two\n", _git.Read("a.txt"));
    }

    [Fact]
    public async Task Revert_OnConflict_ShowsTheFilesAndChangesNothing()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Write("a.txt", "three\n");
        await coordinator.CommitAllAsync();
        string head = _git.HeadSha;
        _confirmation.Choices.Enqueue(0); // OK on the failure

        Assert.Null(await coordinator.RevertAsync(commit));

        Assert.Contains("a.txt", _confirmation.LastMessage);
        Assert.Equal(head, _git.HeadSha);
        Assert.All(await _repo.ListCommitsAsync(session.Id), c => Assert.Null(c.RevertedByCommitId));
    }

    [Fact]
    public async Task Revert_AlreadyRevertedInGit_RecordsThatRevert_InsteadOfRevertingAgain()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        _git.RevertDirectly(commit.Sha);
        string head = _git.HeadSha;
        _confirmation.Choices.Enqueue(0); // OK on "Already reverted"

        var revert = await coordinator.RevertAsync(commit);

        Assert.Equal(head, revert!.Sha);
        Assert.Equal(head, _git.HeadSha);
        Assert.Equal(0, _confirmation.ConfirmCalls);
        Assert.Equal("Already reverted", _confirmation.Titles.Last());
        var stored = await _repo.ListCommitsAsync(session.Id);
        Assert.Equal(revert.Id, stored.Single(c => c.Id == commit.Id).RevertedByCommitId);
        Assert.Equal(commit.Id, stored.Single(c => c.Id == revert.Id).RevertsCommitId);
    }

    [Fact]
    public async Task Commit_WhoseHistoryWriteFailed_SaysThatGitHasIt()
    {
        // Any exception type: the history store has its own (LiteException).
        var commits = new FailingCommitSaves(_repo) { FailNextCommit = new ApplicationException("The history store is locked.") };
        var (coordinator, session) = await CreateAsync(commits);
        string before = _git.HeadSha;
        Write("a.txt", "two\n");
        _confirmation.Choices.Enqueue(0); // OK on the failure

        Assert.Null(await coordinator.CommitAllAsync());

        Assert.NotEqual(before, _git.HeadSha);
        Assert.Contains(_git.HeadSha[..7], _confirmation.LastMessage);
        Assert.Contains("the timeline could not record it (The history store is locked.)", _confirmation.LastMessage);
        Assert.False(coordinator.IsBusy);
        Assert.Empty(await _repo.ListCommitsAsync(session.Id));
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
        string gitRevert = _git.HeadSha;
        Assert.NotEqual(commit.Sha, gitRevert);
        Assert.Contains("Choose Revert on the commit again", _confirmation.LastMessage);
        Assert.All(await _repo.ListCommitsAsync(session.Id), c => Assert.Null(c.RevertedByCommitId));

        _confirmation.Choices.Enqueue(0); // OK on "Already reverted"
        var revert = await coordinator.RevertAsync(commit);

        Assert.Equal(gitRevert, revert!.Sha);
        Assert.Equal(gitRevert, _git.HeadSha);
        Assert.Equal(revert.Id, (await _repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task Revert_FromAStaleCopyOfAnAlreadyRevertedCommit_DoesNotRecordTheRevertTwice()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        var revert = (await coordinator.RevertAsync(commit))!;

        _confirmation.Choices.Enqueue(0);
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
        _git.RevertDirectly(commit.Sha);
        _git.RevertDirectly(_git.HeadSha); // the changes are back
        _git.RevertDirectly(_git.HeadSha); // and undone again
        string head = _git.HeadSha;
        _confirmation.Choices.Enqueue(0); // OK on "Already reverted"

        var revert = await coordinator.RevertAsync(commit);

        Assert.Equal(head, revert?.Sha);
        Assert.Equal(head, _git.HeadSha);
        Assert.Equal(revert!.Id, (await _repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task Revert_WhoseGitRevertWasItselfReverted_RevertsAgain()
    {
        var (coordinator, session) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        _git.RevertDirectly(commit.Sha);
        _git.RevertDirectly(_git.HeadSha); // the changes are back
        string head = _git.HeadSha;

        var revert = await coordinator.RevertAsync(commit);

        Assert.NotNull(revert);
        Assert.NotEqual(head, revert!.Sha);
        Assert.Equal(1, _confirmation.ConfirmCalls);
        Assert.Equal("one\n", _git.Read("a.txt"));
        Assert.Equal(revert.Id, (await _repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);
    }

    [Fact]
    public async Task ShowChanges_SendsRepositoryRootAndFilesToTheEditor()
    {
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        var commit = (await coordinator.CommitAllAsync())!;

        await coordinator.ShowChangesAsync(commit);

        var shown = _editor.Shown!;
        Assert.Equal(FakeRoot, shown.RepositoryRoot, ignoreCase: true);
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
        _confirmation.Choices.Enqueue(0);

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

        var initialCovered = WorkspaceCommitCoordinator.CoveredSinceLastCommit(all, Array.Empty<WorkspaceCommitRecord>());
        Assert.Equal(new[] { task.Id, pipelineBug.Id }, initialCovered.Select(t => t.Id));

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

    [Fact]
    public async Task Push_ConfirmsAndPushesToUpstream_AndReportsBusyState()
    {
        _git.ConfigureUpstream("origin/main");
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        await coordinator.CommitAllAsync();
        _confirmation.Choices.Enqueue(0);
        var busyStates = new List<bool>();
        coordinator.BusyStateChanged += () => busyStates.Add(coordinator.IsBusy);

        var result = await coordinator.PushAsync();

        Assert.NotNull(result);
        Assert.Equal("main", result!.Branch);
        Assert.Equal("origin/main", result.Upstream);
        Assert.Equal(1, _confirmation.ConfirmCalls);
        Assert.Contains("1 commit", _confirmation.LastConfirmMessage);
        Assert.Contains("https://***@example.com/repo.git", _confirmation.LastConfirmMessage); // where, without the token
        Assert.DoesNotContain("token", _confirmation.LastConfirmMessage);
        Assert.Equal(new[] { true, false }, busyStates);
        Assert.False(coordinator.IsBusy);
    }

    [Fact]
    public async Task Push_CancelledConfirmation_DoesNotPush()
    {
        _git.ConfigureUpstream("origin/main");
        var (coordinator, _) = await CreateAsync();
        string remoteBefore = _git.RemoteHeadSha!;
        Write("a.txt", "two\n");
        await coordinator.CommitAllAsync();
        _confirmation.ConfirmResult = false;

        var result = await coordinator.PushAsync();

        Assert.Null(result);
        Assert.Equal(1, _confirmation.ConfirmCalls);
        Assert.Equal(remoteBefore, _git.RemoteHeadSha);
    }

    [Fact]
    public async Task Push_WhenAlreadyUpToDate_ShowsMessageAndDoesNotConfirm()
    {
        _git.ConfigureUpstream("origin/main");
        var (coordinator, _) = await CreateAsync();
        _confirmation.Choices.Enqueue(0);

        var result = await coordinator.PushAsync();

        Assert.Null(result);
        Assert.Equal(0, _confirmation.ConfirmCalls);
        Assert.Contains("no commits ahead", _confirmation.LastMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Push_WithUncommittedChanges_NotesThemInConfirmation()
    {
        _git.ConfigureUpstream("origin/main");
        var (coordinator, _) = await CreateAsync();
        Write("a.txt", "two\n");
        await coordinator.CommitAllAsync();
        Write("a.txt", "dirty\n");
        _confirmation.Choices.Enqueue(0);

        var result = await coordinator.PushAsync();

        Assert.NotNull(result);
        Assert.Contains("uncommitted changes", _confirmation.LastConfirmMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Push_WhenHeadMovesAfterConfirmation_PushesNothingAndSaysSo()
    {
        _git.ConfigureUpstream("origin/main");
        var (coordinator, _) = await CreateAsync();
        string remoteBefore = _git.RemoteHeadSha!;
        Write("a.txt", "two\n");
        await coordinator.CommitAllAsync();
        // A commit made in the editor while the confirmation was open.
        _git.BeforePush = () => _git.CommitDirectly("made while asked");
        _confirmation.Choices.Enqueue(0);

        var result = await coordinator.PushAsync();

        Assert.Null(result);
        Assert.Equal(remoteBefore, _git.RemoteHeadSha);
        Assert.Contains("Nothing was pushed", _confirmation.LastMessage);
    }

    [Fact]
    public async Task Push_WhenGateLocked_RefusesWithReason()
    {
        var (coordinator, _) = await CreateAsync();
        _gate.Reason = "Prompt execution is currently streaming.";
        _confirmation.Choices.Enqueue(0);

        Assert.Null(await coordinator.PushAsync());
        Assert.Contains("streaming", _confirmation.LastMessage);
    }

    /// <summary>The commit store, except that the next combined save fails once while <see cref="FailNext"/> is set.</summary>
    private sealed class FailingCommitSaves(IWorkspaceCommitRepository inner) : IWorkspaceCommitRepository
    {
        public bool FailNext { get; set; }

        /// <summary>What the next save of a single commit fails with.</summary>
        public Exception? FailNextCommit { get; set; }

        public Task<IReadOnlyList<WorkspaceCommitRecord>> ListCommitsAsync(Guid sessionId, CancellationToken ct = default) => inner.ListCommitsAsync(sessionId, ct);

        public Task SaveCommitAsync(WorkspaceCommitRecord commit, CancellationToken ct = default)
        {
            if (FailNextCommit is not { } error) return inner.SaveCommitAsync(commit, ct);
            FailNextCommit = null;
            return Task.FromException(error);
        }

        public Task SaveCommitsAsync(IReadOnlyList<WorkspaceCommitRecord> commits, CancellationToken ct = default)
        {
            if (!FailNext) return inner.SaveCommitsAsync(commits, ct);
            FailNext = false;
            return Task.FromException(new IOException("The history store is busy."));
        }
    }

    /// <summary>In-memory <see cref="IWorkspaceGit"/> preserving commit history, conflict detection, revert chains, and upstream tracking.</summary>
    private sealed class InMemoryWorkspaceGit : IWorkspaceGit
    {
        private sealed record CommitEntry(
            string Sha,
            string? ParentSha,
            string Message,
            string? RevertsSha,
            Dictionary<string, string> Snapshot,
            IReadOnlyList<GitFileChange> Files);

        private readonly string _root;
        private readonly Dictionary<string, string> _working = new(StringComparer.Ordinal);
        private readonly List<CommitEntry> _commits = new();
        private string? _upstream;
        private string? _remoteHeadSha;
        private int _seq;

        public InMemoryWorkspaceGit(string root) => _root = root;

        public string HeadSha => _commits[^1].Sha;
        public string HeadMessage => _commits[^1].Message;
        public string? RemoteHeadSha => _remoteHeadSha;

        public void Write(string path, string content) => _working[path] = content;
        public string Read(string path) => _working[path];

        public void ConfigureUpstream(string upstream)
        {
            _upstream = upstream;
            _remoteHeadSha = _commits.Count > 0 ? _commits[^1].Sha : null;
        }

        public GitCommitInfo CommitDirectly(string message, string? revertsSha = null)
        {
            var prev = _commits.Count > 0 ? _commits[^1] : null;
            var changes = ComputeChanges(prev?.Snapshot, _working);
            string sha = (++_seq).ToString("x40");
            var entry = new CommitEntry(sha, prev?.Sha, message.Trim(), revertsSha, new Dictionary<string, string>(_working, StringComparer.Ordinal), changes);
            _commits.Add(entry);
            return new GitCommitInfo(entry.Sha, entry.ParentSha, "main", entry.Files);
        }

        public void RevertDirectly(string sha)
        {
            var result = RevertCore(sha);
            if (!result.Succeeded) throw new InvalidOperationException($"Unexpected revert conflict: {string.Join(", ", result.ConflictFiles)}");
        }

        public Task<GitWorkspaceStatus> GetStatusAsync(string workspaceRoot, CancellationToken ct = default)
        {
            var prev = _commits.Count > 0 ? _commits[^1].Snapshot : null;
            var changes = ComputeChanges(prev, _working);
            return Task.FromResult(new GitWorkspaceStatus(_root, "main", _commits.Count > 0, changes));
        }

        public Task<GitCommitInfo> CommitAllAsync(string workspaceRoot, string message, CancellationToken ct = default) =>
            Task.FromResult(CommitDirectly(message));

        public Task<string> DescribeChangesAsync(string workspaceRoot, int maxChars, CancellationToken ct = default)
        {
            var prev = _commits.Count > 0 ? _commits[^1].Snapshot : new Dictionary<string, string>(StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (var change in ComputeChanges(prev, _working))
            {
                sb.AppendLine($"{change.Status} {change.Path}");
                if (_working.TryGetValue(change.Path, out var now))
                {
                    foreach (var line in now.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.AppendLine("+" + line);
                }
            }
            string text = sb.ToString();
            return Task.FromResult(text.Length <= maxChars ? text : text[..maxChars]);
        }

        public Task<IReadOnlyList<GitFileChange>> GetCommitFilesAsync(string workspaceRoot, string sha, CancellationToken ct = default)
        {
            var entry = _commits.Single(c => string.Equals(c.Sha, sha, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(entry.Files);
        }

        public Task<GitRevertResult> RevertAsync(string workspaceRoot, string sha, CancellationToken ct = default) =>
            Task.FromResult(RevertCore(sha));

        private GitRevertResult RevertCore(string sha)
        {
            var head = _commits[^1];
            if (ComputeChanges(head.Snapshot, _working).Count > 0)
            {
                throw new GitCommandException("revert", 1, "Working tree has uncommitted changes.");
            }

            int idx = _commits.FindIndex(c => string.Equals(c.Sha, sha, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) throw new GitCommandException("revert", 1, $"Unknown commit {sha}.");
            var target = _commits[idx];
            var parentSnap = idx > 0 ? _commits[idx - 1].Snapshot : new Dictionary<string, string>(StringComparer.Ordinal);

            var conflicts = new List<string>();
            foreach (var change in target.Files)
            {
                target.Snapshot.TryGetValue(change.Path, out var targetVal);
                _working.TryGetValue(change.Path, out var headVal);
                if (!string.Equals(targetVal, headVal, StringComparison.Ordinal))
                {
                    conflicts.Add(change.Path);
                }
            }
            if (conflicts.Count > 0) return new GitRevertResult(null, conflicts, "Revert conflict.");

            foreach (var change in target.Files)
            {
                if (parentSnap.TryGetValue(change.Path, out var oldVal)) _working[change.Path] = oldVal;
                else _working.Remove(change.Path);
            }

            var info = CommitDirectly($"Revert \"{target.Message}\"\n\nThis reverts commit {target.Sha}.", revertsSha: target.Sha);
            return new GitRevertResult(info, Array.Empty<string>(), null);
        }

        public Task<GitCommitInfo?> FindRevertOfAsync(string workspaceRoot, string sha, CancellationToken ct = default)
        {
            for (int i = _commits.Count - 1; i >= 0; i--)
            {
                var c = _commits[i];
                if (string.Equals(c.RevertsSha, sha, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult<GitCommitInfo?>(new GitCommitInfo(c.Sha, c.ParentSha, "main", c.Files));
                }
            }
            return Task.FromResult<GitCommitInfo?>(null);
        }

        public Task<GitPushPreview> GetPushPreviewAsync(string workspaceRoot, CancellationToken ct = default)
        {
            bool dirty = ComputeChanges(_commits[^1].Snapshot, _working).Count > 0;
            if (_upstream == null) return Task.FromResult(new GitPushPreview("main", null, null, dirty, HeadSha));
            int remoteIdx = _remoteHeadSha == null ? -1 : _commits.FindIndex(c => c.Sha == _remoteHeadSha);
            int ahead = _commits.Count - 1 - remoteIdx;
            return Task.FromResult(new GitPushPreview("main", _upstream, ahead, dirty, HeadSha, "origin", "refs/heads/main",
                new[] { "https://token@example.com/repo.git" }));
        }

        /// <summary>Runs while the user is asked to confirm a push (e.g. a commit made in the editor meanwhile).</summary>
        public Action? BeforePush { get; set; }

        public Task<GitPushResult> PushAsync(string workspaceRoot, GitPushPreview approved, CancellationToken ct = default)
        {
            BeforePush?.Invoke();
            if (_upstream == null) throw new GitCommandException("push", 1, "No upstream configured.");
            if (approved.HeadSha != HeadSha)
            {
                throw new GitCommandException("Nothing was pushed: 'main' has other commits since the push was confirmed.");
            }
            bool upToDate = _remoteHeadSha == HeadSha;
            _remoteHeadSha = HeadSha;
            return Task.FromResult(new GitPushResult("main", _upstream, upToDate, upToDate ? "Everything up-to-date" : "Pushed"));
        }

        private static IReadOnlyList<GitFileChange> ComputeChanges(Dictionary<string, string>? before, Dictionary<string, string> after)
        {
            before ??= new Dictionary<string, string>(StringComparer.Ordinal);
            var changes = new List<GitFileChange>();
            foreach (var key in before.Keys.Union(after.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
            {
                bool had = before.TryGetValue(key, out var oldVal);
                bool has = after.TryGetValue(key, out var newVal);
                if (!had && has) changes.Add(new GitFileChange("?", key));
                else if (had && !has) changes.Add(new GitFileChange("D", key));
                else if (!string.Equals(oldVal, newVal, StringComparison.Ordinal)) changes.Add(new GitFileChange("M", key));
            }
            return changes;
        }
    }

    internal sealed class ScriptedConfirmation : IUserConfirmationService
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

    internal sealed class FakeEditor : IEditorWorkspaceActions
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

    internal sealed class FakeGate : ISessionInteractionGate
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

    internal sealed class FakeProfiles : IAgentProfileProvider
    {
        public ModelProviderConfig? Profile { get; set; } = new() { ProfileName = "Test" };
        public ModelProviderConfig? GetActiveProfileConfig() => Profile;
        public string SelectedReasoningLevel => "Low";
    }

    internal sealed class SuggestingModel : IJournalCompactionModel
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

/// <summary>
/// Real-git smoke tests verifying <see cref="WorkspaceCommitCoordinator"/> against <see cref="GitCliWorkspace"/>.
/// Excluded from default local runs via <c>Category=Git</c>; run on demand with <c>dotnet test --filter Category=Git</c> (CI runs all tests).
/// </summary>
[Trait("Category", "Git")]
public sealed class WorkspaceCommitCoordinatorGitSmokeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"WB_CommitSmoke_{Guid.NewGuid():N}");
    private readonly string _bare = Path.Combine(Path.GetTempPath(), $"WB_RemoteSmoke_{Guid.NewGuid():N}.git");

    public WorkspaceCommitCoordinatorGitSmokeTests()
    {
        Directory.CreateDirectory(_root);
        Git(_root, "init", "-q", "-b", "main");
        File.AppendAllText(Path.Combine(_root, ".git", "config"),
            "\n[user]\n\tname = WonderBuild Test\n\temail = test@example.invalid\n[commit]\n\tgpgsign = false\n[core]\n\tautocrlf = false\n");
        File.WriteAllText(Path.Combine(_root, "a.txt"), "one\n");
        Git(_root, "add", "-A");
        Git(_root, "commit", "-q", "-m", "baseline");
    }

    public void Dispose()
    {
        TryDelete(_root);
        TryDelete(_bare);
    }

    [Fact]
    public async Task CommitShowChangesRevertAndPush_WorkEndToEndAgainstRealGit()
    {
        Directory.CreateDirectory(_bare);
        Git(_bare, "init", "--bare", "-q", "-b", "main");
        Git(_root, "remote", "add", "origin", _bare);
        Git(_root, "push", "-q", "-u", "origin", "main");

        var repo = new EphemeralInMemorySessionRepository();
        var history = new SessionHistoryService(repo);
        var session = await history.CreateNewSessionAsync("s", "key", _root);
        var confirmation = new WorkspaceCommitCoordinatorTests.ScriptedConfirmation();
        var dialog = new FakeCommitDialogService { OnShow = d => { if (string.IsNullOrWhiteSpace(d.Message)) d.Message = "Real commit"; } };
        var editor = new WorkspaceCommitCoordinatorTests.FakeEditor();
        var coordinator = new WorkspaceCommitCoordinator(
            history, repo, new GitCliWorkspace(), editor, confirmation, dialog,
            () => new WorkspaceCommitCoordinatorTests.FakeGate(),
            new CommitMessageDrafter(TestPrompts.Catalog, new WorkspaceCommitCoordinatorTests.SuggestingModel()),
            () => new WorkspaceCommitCoordinatorTests.FakeProfiles());

        File.WriteAllText(Path.Combine(_root, "a.txt"), "two\n");
        var commit = (await coordinator.CommitAllAsync())!;
        Assert.Equal(Git(_root, "rev-parse", "HEAD"), commit.Sha);

        await coordinator.ShowChangesAsync(commit);
        Assert.Equal(commit.Sha, editor.Shown!.Sha);
        Assert.Equal(new[] { "M a.txt" }, editor.Shown.Files.Select(f => $"{f.Status} {f.Path}"));

        var revert = (await coordinator.RevertAsync(commit))!;
        Assert.Equal("one\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal(revert.Id, (await repo.ListCommitsAsync(session.Id)).Single(c => c.Id == commit.Id).RevertedByCommitId);

        confirmation.Choices.Enqueue(0); // OK on push summary
        var pushed = (await coordinator.PushAsync())!;
        Assert.Equal("origin/main", pushed.Upstream);
        Assert.Equal(Git(_root, "rev-parse", "HEAD"), Git(_bare, "rev-parse", "refs/heads/main"));
    }

    private static string Git(string dir, params string[] args)
    {
        var info = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(dir);
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        string output = p.StandardOutput.ReadToEnd();
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
        return output.Trim();
    }

    private static void TryDelete(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
