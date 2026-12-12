using System.Diagnostics;
using WonderBuild.Core.Vcs;

namespace WonderBuild.Core.Tests.Vcs;

/// <summary>Shared temp-repo plumbing for <see cref="GitCliWorkspace"/> real-git tests.</summary>
public abstract class GitCliWorkspaceTestBase : IDisposable
{
    protected readonly string _root = Path.Combine(Path.GetTempPath(), $"WB_Git_{Guid.NewGuid():N}");
    protected readonly GitCliWorkspace _git = new();

    protected GitCliWorkspaceTestBase()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    protected string InitRepo(string? folder = null, string? extraConfig = null)
    {
        string dir = folder ?? _root;
        Directory.CreateDirectory(dir);
        Git(dir, "init", "-q", "-b", "main");
        AppendGitConfig(dir,
            "[user]\n\tname = WonderBuild Test\n\temail = test@example.invalid\n" +
            "[commit]\n\tgpgsign = false\n" +
            "[core]\n\tautocrlf = false\n" +
            (extraConfig ?? string.Empty));
        return dir;
    }

    protected static void AppendGitConfig(string dir, string configSection) =>
        File.AppendAllText(Path.Combine(dir, ".git", "config"), "\n" + configSection);

    protected static string Git(string dir, params string[] args)
    {
        var result = RunGit(dir, args);
        Assert.True(result.ExitCode == 0, $"git {string.Join(' ', args)}: {result.Error}");
        return result.Output.Trim();
    }

    protected static (int ExitCode, string Output, string Error) RunGit(string dir, params string[] args)
    {
        var info = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(dir);
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        string output = p.StandardOutput.ReadToEnd();
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output, error);
    }

    protected void Write(string relative, string content)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    protected void CommitBaseline()
    {
        Write("a.txt", "one\n");
        Git(_root, "add", "-A");
        Git(_root, "commit", "-q", "-m", "baseline");
    }
}

/// <summary>Pure unit tests for <see cref="GitCliWorkspace"/> (no git subprocesses; always run locally).</summary>
public sealed class GitCliWorkspaceUnitTests : GitCliWorkspaceTestBase
{
    [Theory]
    [InlineData("HEAD")]
    [InlineData("--abort")]
    [InlineData("abc")]
    [InlineData("0123456g")]
    public async Task ShaArguments_AreValidated(string sha)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _git.RevertAsync(_root, sha));
        await Assert.ThrowsAsync<ArgumentException>(() => _git.GetCommitFilesAsync(_root, sha));
    }

    [Fact]
    public void ResolveGitExecutable_SkipsPathEntriesInsideTheWorkspaceAndRelativeOnes()
    {
        string planted = Path.Combine(_root, "tools");
        Directory.CreateDirectory(planted);
        File.WriteAllText(Path.Combine(planted, OperatingSystem.IsWindows() ? "git.exe" : "git"), "not git");
        string realPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var git = new GitCliWorkspace(
            () => string.Join(Path.PathSeparator, planted, ".", "tools", realPath), TimeSpan.FromSeconds(30));

        string resolved = git.ResolveGitExecutable(_root);

        Assert.False(resolved.StartsWith(_root, StringComparison.OrdinalIgnoreCase), resolved);
    }

    [Fact]
    public void ResolveGitExecutable_SkipsMalformedPathEntries_AndHandlesDriveRootWorkspace()
    {
        string realPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        string malformed = "C:\\bad\0entry";
        var git = new GitCliWorkspace(
            () => string.Join(Path.PathSeparator, malformed, realPath), TimeSpan.FromSeconds(30));

        string resolved = git.ResolveGitExecutable(_root);
        Assert.True(File.Exists(resolved), resolved);

        string otherDriveRoot = string.Equals(Path.GetPathRoot(resolved), @"Z:\", StringComparison.OrdinalIgnoreCase) ? @"Y:\" : @"Z:\";
        Assert.Equal(resolved, git.ResolveGitExecutable(otherDriveRoot));
    }

    [Fact]
    public async Task MissingGit_ThrowsAClearError()
    {
        var git = new GitCliWorkspace(() => _root, TimeSpan.FromSeconds(30));

        var error = await Assert.ThrowsAsync<GitCommandException>(() => git.GetStatusAsync(_root));

        Assert.Contains("git was not found on PATH", error.Message);
    }

    [Fact]
    public void ParsePorcelainStatus_ReadsRenamesAndUntracked()
    {
        var changes = GitCliWorkspace.ParsePorcelainStatus("R  new.cs\0old.cs\0 M b.cs\0?? c d.cs\0");

        Assert.Equal(new[] { "R new.cs", "M b.cs", "? c d.cs" }, changes.Select(c => $"{c.Status} {c.Path}"));
    }
}

/// <summary>
/// Real-git commit/status/diff boundary tests. Split into parallel classes and excluded from default local runs via
/// <c>Category=Git</c>; run on demand with <c>dotnet test --filter Category=Git</c> (CI runs all tests).
/// </summary>
[Trait("Category", "Git")]
public sealed class GitCliCommitAndStatusTests : GitCliWorkspaceTestBase
{
    [Fact]
    public async Task CommitAll_OnNewRepository_CommitsUntrackedFilesAndKeepsIgnoredOnes()
    {
        InitRepo();
        Write(".gitignore", "*.log\n");
        Write("src/new file.cs", "class A {}\n");
        Write("build.log", "noise\n");

        var commit = await _git.CommitAllAsync(_root, "First commit");

        Assert.Null(commit.ParentSha);
        Assert.Equal("main", commit.Branch);
        Assert.Equal(new[] { ".gitignore", "src/new file.cs" }, commit.Files.Select(f => f.Path).OrderBy(p => p));
        Assert.All(commit.Files, f => Assert.Equal("A", f.Status));
        Assert.Equal("First commit", Git(_root, "log", "-1", "--format=%s"));
        Assert.True(File.Exists(Path.Combine(_root, "build.log")));
    }

    [Fact]
    public async Task CommitAll_CommitsModifiedDeletedAndUntracked_WithParent()
    {
        InitRepo();
        CommitBaseline();
        Write("b.txt", "two\n");
        Git(_root, "add", "b.txt");
        Git(_root, "commit", "-q", "-m", "b");
        string parent = Git(_root, "rev-parse", "HEAD");
        Write("a.txt", "changed\n");
        File.Delete(Path.Combine(_root, "b.txt"));
        Write("c.txt", "three\n");

        var commit = await _git.CommitAllAsync(_root, "  Change files \n");

        Assert.Equal(parent, commit.ParentSha);
        Assert.Equal(Git(_root, "rev-parse", "HEAD"), commit.Sha);
        Assert.Equal(new[] { "M a.txt", "D b.txt", "A c.txt" }, commit.Files.Select(f => $"{f.Status} {f.Path}"));
        Assert.Equal(string.Empty, Git(_root, "status", "--porcelain"));
        Assert.Equal("Change files", Git(_root, "log", "-1", "--format=%B"));
    }

    [Fact]
    public async Task CommitAll_InSubfolderWorkspace_LeavesChangesOutsideTheFolderOut()
    {
        InitRepo();
        CommitBaseline();
        string workspace = Path.Combine(_root, "app");
        Write("app/inside.txt", "in\n");
        Write("outside.txt", "out\n");
        Write("staged-outside.txt", "staged\n");
        Git(_root, "add", "staged-outside.txt");

        var commit = await _git.CommitAllAsync(workspace, "Only the app folder");

        Assert.Equal(new[] { "app/inside.txt" }, commit.Files.Select(f => f.Path));
        string status = Git(_root, "status", "--porcelain");
        Assert.Contains("A  staged-outside.txt", status);
        Assert.Contains("?? outside.txt", status);
    }

    [Fact]
    public async Task CommitAll_WithNothingToCommit_Throws()
    {
        InitRepo();
        CommitBaseline();

        await Assert.ThrowsAsync<GitCommandException>(() => _git.CommitAllAsync(_root, "Nothing"));
    }

    [Fact]
    public async Task CommitAll_OnDetachedHead_ThrowsAndCommitsNothing()
    {
        InitRepo();
        CommitBaseline();
        Git(_root, "checkout", "-q", "--detach");
        Write("a.txt", "changed\n");

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.CommitAllAsync(_root, "Detached"));

        Assert.Contains("detached", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("baseline", Git(_root, "log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task GetStatus_OutsideARepository_Throws()
    {
        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.GetStatusAsync(_root));

        Assert.Contains("not in a git repository", error.Message);
    }

    [Fact]
    public async Task GetStatus_ReportsBranchAndRename()
    {
        InitRepo();
        CommitBaseline();
        Git(_root, "mv", "a.txt", "renamed.txt");

        var status = await _git.GetStatusAsync(_root);

        Assert.Equal("main", status.Branch);
        Assert.True(status.HasCommits);
        Assert.Equal(new[] { "R renamed.txt" }, status.Changes.Select(c => $"{c.Status} {c.Path}"));
    }

    [Fact]
    public async Task DescribeChanges_LeavesOutSecretLikeContent_AndCaps()
    {
        InitRepo();
        Write("a.txt", "one\n");
        Write(".env", "TOKEN=old\n");
        Write("AppSecrets.json", "SECRET=old\n");
        Write("Cert.KEY", "KEY=old\n");
        Git(_root, "add", "-A");
        Git(_root, "commit", "-q", "-m", "baseline");
        Write("a.txt", "visible change\n");
        Write(".env", "TOKEN=new-secret\n");
        Write("AppSecrets.json", "SECRET=new-app-secret\n");
        Write("Cert.KEY", "KEY=new-key-secret\n");
        Write("untracked.txt", "untracked body\n");

        string text = await _git.DescribeChangesAsync(_root, 100_000);

        Assert.Contains("M .env", text);
        Assert.Contains("M AppSecrets.json", text);
        Assert.Contains("M Cert.KEY", text);
        Assert.Contains("? untracked.txt", text);
        Assert.Contains("+visible change", text);
        Assert.DoesNotContain("new-secret", text);
        Assert.DoesNotContain("new-app-secret", text);
        Assert.DoesNotContain("new-key-secret", text);
        Assert.DoesNotContain("untracked body", text);

        string capped = await _git.DescribeChangesAsync(_root, 40);
        Assert.Equal(40, capped.Length);
        Assert.EndsWith("[diff truncated]", capped);
    }
}

[Trait("Category", "Git")]
public sealed class GitCliRevertTests : GitCliWorkspaceTestBase
{
    [Fact]
    public async Task Revert_UndoesTheCommitWithANewCommit()
    {
        InitRepo();
        CommitBaseline();
        Write("a.txt", "changed\n");
        var commit = await _git.CommitAllAsync(_root, "Change a");

        var result = await _git.RevertAsync(_root, commit.Sha);

        Assert.True(result.Succeeded);
        Assert.Equal(commit.Sha, result.Commit!.ParentSha);
        Assert.Equal("one\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal(new[] { "M a.txt" }, result.Commit.Files.Select(f => $"{f.Status} {f.Path}"));
    }

    [Fact]
    public async Task Revert_WithReferenceStyleConfigured_IsStillFoundBySha()
    {
        InitRepo(extraConfig: "[revert]\n\treference = true\n");
        CommitBaseline();
        Write("a.txt", "changed\n");
        var commit = await _git.CommitAllAsync(_root, "Change a");

        var result = await _git.RevertAsync(_root, commit.Sha);
        var found = await _git.FindRevertOfAsync(_root, commit.Sha);

        Assert.Equal(result.Commit!.Sha, found?.Sha);
        Assert.DoesNotContain("#", Git(_root, "log", "-1", "--format=%s"));
    }

    [Fact]
    public async Task Revert_CancelledOnceGitHasMadeIt_StillReportsTheRevertCommit()
    {
        InitRepo();
        CommitBaseline();
        Write("a.txt", "changed\n");
        var commit = await _git.CommitAllAsync(_root, "Change a");
        using var cts = new CancellationTokenSource();
        string? path = Environment.GetEnvironmentVariable("PATH");
        var git = new GitCliWorkspace(() =>
        {
            if (Git(_root, "rev-parse", "HEAD") != commit.Sha) cts.Cancel();
            return path;
        }, TimeSpan.FromMinutes(1));

        var result = await git.RevertAsync(_root, commit.Sha, cts.Token);

        Assert.True(cts.IsCancellationRequested);
        Assert.True(result.Succeeded);
        Assert.Equal(Git(_root, "rev-parse", "HEAD"), result.Commit!.Sha);
        Assert.Equal(commit.Sha, result.Commit.ParentSha);
    }

    [Fact]
    public async Task Revert_WithUncommittedChanges_ThrowsAndLeavesThemAlone()
    {
        InitRepo();
        CommitBaseline();
        Write("a.txt", "changed\n");
        var commit = await _git.CommitAllAsync(_root, "Change a");
        Write("a.txt", "dirty\n");

        await Assert.ThrowsAsync<GitCommandException>(() => _git.RevertAsync(_root, commit.Sha));

        Assert.Equal("dirty\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
    }

    [Fact]
    public async Task Revert_OnConflict_AbortsAndReportsTheFiles()
    {
        InitRepo();
        CommitBaseline();
        Write("a.txt", "second\n");
        var commit = await _git.CommitAllAsync(_root, "Second");
        Write("a.txt", "third\n");
        await _git.CommitAllAsync(_root, "Third");
        string head = Git(_root, "rev-parse", "HEAD");

        var result = await _git.RevertAsync(_root, commit.Sha);

        Assert.False(result.Succeeded);
        Assert.Equal(new[] { "a.txt" }, result.ConflictFiles);
        Assert.Equal(head, Git(_root, "rev-parse", "HEAD"));
        Assert.Equal("third\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.Equal(string.Empty, Git(_root, "status", "--porcelain"));
    }

    [Fact]
    public async Task WorkspaceOperations_PreserveAnExistingRevert()
    {
        InitRepo();
        Write("app/inside.txt", "inside\n");
        CommitBaseline();
        Write("a.txt", "second\n");
        var second = await _git.CommitAllAsync(_root, "Second");
        Write("a.txt", "third\n");
        await _git.CommitAllAsync(_root, "Third");
        Assert.NotEqual(0, RunGit(_root, "revert", "--no-edit", second.Sha).ExitCode);
        string conflicts = Git(_root, "ls-files", "--unmerged");
        string conflictText = File.ReadAllText(Path.Combine(_root, "a.txt"));
        string workspace = Path.Combine(_root, "app");
        Assert.True((await _git.GetStatusAsync(workspace)).IsClean);

        var revertError = await Assert.ThrowsAsync<GitCommandException>(() => _git.RevertAsync(workspace, second.Sha));
        var commitError = await Assert.ThrowsAsync<GitCommandException>(() => _git.CommitAllAsync(_root, "Resolve conflicts"));

        Assert.Contains("Git operation is already in progress", revertError.Message);
        Assert.Contains("Git operation is already in progress", commitError.Message);
        Assert.Equal(second.Sha, Git(_root, "rev-parse", "REVERT_HEAD"));
        Assert.Equal(conflicts, Git(_root, "ls-files", "--unmerged"));
        Assert.Equal(conflictText, File.ReadAllText(Path.Combine(_root, "a.txt")));
    }

    [Fact]
    public async Task Revert_WithUnknownSha_ThrowsGitErrorWithoutAbortClaim()
    {
        InitRepo();
        CommitBaseline();

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.RevertAsync(_root, "0123456789abcdef0123456789abcdef01234567"));

        Assert.Equal("revert", error.Command);
        Assert.DoesNotContain("could not be aborted", error.Message);
    }
}

[Trait("Category", "Git")]
public sealed class GitCliPushTests : GitCliWorkspaceTestBase
{
    [Fact]
    public async Task GetPushPreview_AndPush_PushesCommitsToUpstream()
    {
        string bare = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "-q", "-b", "main");

        string local = Path.Combine(_root, "local");
        InitRepo(local);
        File.WriteAllText(Path.Combine(local, "a.txt"), "one\n");
        Git(local, "add", "-A");
        Git(local, "commit", "-q", "-m", "baseline");
        Git(local, "remote", "add", "origin", bare);
        Git(local, "push", "-q", "-u", "origin", "main");

        File.WriteAllText(Path.Combine(local, "a.txt"), "two\n");
        await _git.CommitAllAsync(local, "Second");

        var preview = await _git.GetPushPreviewAsync(local);
        Assert.Equal("main", preview.Branch);
        Assert.Equal("origin/main", preview.Upstream);
        Assert.Equal(1, preview.AheadCount);
        Assert.False(preview.HasUncommittedChanges);

        Assert.Equal(Git(local, "rev-parse", "HEAD"), preview.HeadSha);
        Assert.Equal("origin", preview.Remote);
        Assert.Equal("refs/heads/main", preview.MergeRef);

        var pushed = await _git.PushAsync(local, preview);
        Assert.Equal("main", pushed.Branch);
        Assert.Equal("origin/main", pushed.Upstream);
        Assert.False(pushed.AlreadyUpToDate);
        Assert.Equal(Git(local, "rev-parse", "HEAD"), Git(bare, "rev-parse", "refs/heads/main"));

        var afterPreview = await _git.GetPushPreviewAsync(local);
        Assert.Equal(0, afterPreview.AheadCount);
    }

    [Fact]
    public async Task Push_WithoutUpstream_ThrowsClearError()
    {
        InitRepo();
        CommitBaseline();

        var preview = await _git.GetPushPreviewAsync(_root);
        Assert.Equal("main", preview.Branch);
        Assert.Null(preview.Upstream);
        Assert.Null(preview.AheadCount);

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(_root, preview));
        Assert.Contains("upstream", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Push_OnDetachedHead_ThrowsClearError()
    {
        InitRepo();
        CommitBaseline();
        var preview = await _git.GetPushPreviewAsync(_root);
        Git(_root, "checkout", "-q", "--detach");

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(_root, preview));
        Assert.Contains("detached", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Push_WhenRemoteDiverged_ThrowsWithoutForcePushing()
    {
        string bare = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "-q", "-b", "main");

        string local = Path.Combine(_root, "local");
        InitRepo(local);
        File.WriteAllText(Path.Combine(local, "a.txt"), "one\n");
        Git(local, "add", "-A");
        Git(local, "commit", "-q", "-m", "baseline");
        Git(local, "remote", "add", "origin", bare);
        Git(local, "push", "-q", "-u", "origin", "main");

        string other = Path.Combine(_root, "other");
        Git(_root, "clone", "-q", bare, other);
        AppendGitConfig(other, "[user]\n\tname = WonderBuild Test\n\temail = test@example.invalid\n[commit]\n\tgpgsign = false\n");
        File.WriteAllText(Path.Combine(other, "other.txt"), "remote\n");
        Git(other, "add", "-A");
        Git(other, "commit", "-q", "-m", "remote commit");
        Git(other, "push", "-q", "origin", "main");
        string remoteHead = Git(bare, "rev-parse", "refs/heads/main");

        File.WriteAllText(Path.Combine(local, "local.txt"), "local\n");
        await _git.CommitAllAsync(local, "local commit");

        var preview = await _git.GetPushPreviewAsync(local);
        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(local, preview));
        Assert.Equal("push", error.Command);
        Assert.Equal(remoteHead, Git(bare, "rev-parse", "refs/heads/main"));
    }

    /// <summary>A local repo pushed once to a bare remote, with one more commit ahead of it; returns (local, bare).</summary>
    private async Task<(string Local, string Bare)> RepoOneCommitAheadAsync()
    {
        string bare = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "-q", "-b", "main");

        string local = Path.Combine(_root, "local");
        InitRepo(local);
        File.WriteAllText(Path.Combine(local, "a.txt"), "one\n");
        Git(local, "add", "-A");
        Git(local, "commit", "-q", "-m", "baseline");
        Git(local, "remote", "add", "origin", bare);
        Git(local, "push", "-q", "-u", "origin", "main");

        File.WriteAllText(Path.Combine(local, "a.txt"), "two\n");
        await _git.CommitAllAsync(local, "Second");
        return (local, bare);
    }

    [Fact]
    public async Task Push_WhenACommitIsMadeAfterThePreview_PushesNothing()
    {
        var (local, bare) = await RepoOneCommitAheadAsync();
        string remoteBefore = Git(bare, "rev-parse", "refs/heads/main");
        var preview = await _git.GetPushPreviewAsync(local);

        File.WriteAllText(Path.Combine(local, "a.txt"), "three\n");
        await _git.CommitAllAsync(local, "Third, not confirmed");

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(local, preview));
        Assert.Contains("Nothing was pushed", error.Message);
        Assert.Equal(remoteBefore, Git(bare, "rev-parse", "refs/heads/main"));
    }

    [Fact]
    public async Task Push_WhenTheBranchIsSwitchedAfterThePreview_PushesNothing()
    {
        var (local, bare) = await RepoOneCommitAheadAsync();
        string remoteBefore = Git(bare, "rev-parse", "refs/heads/main");
        var preview = await _git.GetPushPreviewAsync(local);

        Git(local, "checkout", "-q", "-b", "other");
        Git(local, "branch", "-q", "--set-upstream-to", "origin/main");

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(local, preview));
        Assert.Contains("branch changed", error.Message);
        Assert.Equal(remoteBefore, Git(bare, "rev-parse", "refs/heads/main"));
    }

    [Fact]
    public async Task Push_WhenThePushUrlChangesAfterThePreview_PushesNothing()
    {
        var (local, bare) = await RepoOneCommitAheadAsync();
        string remoteBefore = Git(bare, "rev-parse", "refs/heads/main");
        var preview = await _git.GetPushPreviewAsync(local);
        Assert.Equal(new[] { bare }, preview.PushUrls!.Select(u => Path.GetFullPath(u)));

        string elsewhere = Path.Combine(_root, "elsewhere.git");
        Directory.CreateDirectory(elsewhere);
        Git(elsewhere, "init", "--bare", "-q", "-b", "main");
        Git(local, "config", "remote.origin.pushurl", elsewhere);

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(local, preview));
        Assert.Contains("pushes to changed", error.Message);
        Assert.Equal(remoteBefore, Git(bare, "rev-parse", "refs/heads/main"));
        Assert.NotEqual(0, RunGit(elsewhere, "rev-parse", "--verify", "-q", "refs/heads/main").ExitCode);
    }

    [Fact]
    public async Task Push_WhenSwitchedToABranchWithoutUpstream_SaysTheBranchChanged()
    {
        var (local, bare) = await RepoOneCommitAheadAsync();
        string remoteBefore = Git(bare, "rev-parse", "refs/heads/main");
        var preview = await _git.GetPushPreviewAsync(local);

        Git(local, "checkout", "-q", "-b", "scratch"); // no upstream

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(local, preview));
        Assert.Contains("branch changed from 'main' to 'scratch'", error.Message);
        Assert.Equal(remoteBefore, Git(bare, "rev-parse", "refs/heads/main"));
    }

    [Fact]
    public async Task Push_WhenTheUpstreamChangesAfterThePreview_PushesNothing()
    {
        var (local, bare) = await RepoOneCommitAheadAsync();
        Git(local, "push", "-q", "origin", "main~1:refs/heads/elsewhere");
        Git(local, "fetch", "-q", "origin");
        var preview = await _git.GetPushPreviewAsync(local);

        Git(local, "branch", "-q", "--set-upstream-to", "origin/elsewhere");

        var error = await Assert.ThrowsAsync<GitCommandException>(() => _git.PushAsync(local, preview));
        Assert.Contains("upstream", error.Message);
        Assert.NotEqual(Git(local, "rev-parse", "HEAD"), Git(bare, "rev-parse", "refs/heads/elsewhere"));
        Assert.NotEqual(Git(local, "rev-parse", "HEAD"), Git(bare, "rev-parse", "refs/heads/main"));
    }

    [Theory]
    [InlineData("https://ghp_secret@github.com/o/r.git", "https://***@github.com/o/r.git")]
    [InlineData("https://user:pass@example.com/r.git", "https://***@example.com/r.git")]
    [InlineData("ssh://git:secret@host/r.git", "ssh://git:***@host/r.git")]
    [InlineData("ssh://git@host/r.git", "ssh://git@host/r.git")]
    [InlineData("git@github.com:o/r.git", "git@github.com:o/r.git")]
    [InlineData("../remote.git", "../remote.git")]
    public void A_push_url_is_shown_without_its_credentials(string url, string shown)
    {
        Assert.Equal(shown, GitUrls.Redact(url));
    }

    [Fact]
    public void DescribePushDrift_SamePreview_IsNull_AndMissingHeadIsDrift()
    {
        var approved = new GitPushPreview("main", "origin/main", 1, false, "abc", "origin", "refs/heads/main");
        Assert.Null(GitCliWorkspace.DescribePushDrift(approved, approved with { AheadCount = 3, HasUncommittedChanges = true }));
        Assert.NotNull(GitCliWorkspace.DescribePushDrift(approved with { HeadSha = null }, approved));
    }
}
