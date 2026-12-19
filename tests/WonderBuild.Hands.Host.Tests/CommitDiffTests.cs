using System.Diagnostics;
using System.Text.Json;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The commit diff's git: every argument reaches git as it is (a path from the history with a quote in it closed the
/// quote of a joined command line and passed options of its own), and a cancelled read ends git.
/// </summary>
public sealed class CommitDiffTests : IDisposable
{
    private readonly FakeEditorHost _editor = new();
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "wb-commit-diff-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _editor.Dispose();
        if (!Directory.Exists(_temp)) return;
        foreach (string file in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_temp, recursive: true);
    }

    [Theory]
    [InlineData(@"C:\repo\", "0123abc:a\" --output=C:/pwned.txt \"b")]
    [InlineData("/repo", "0123abc:dir/x --output=pwned.txt")]
    public void Git_show_gets_each_argument_as_it_is(string root, string objectName)
    {
        var start = CommitDiff.GitShowStart(root, objectName);

        Assert.Equal(new[] { "-c", "core.fsmonitor=false", "-C", root, "show", objectName }, start.ArgumentList);
        Assert.Equal("", start.Arguments);
        Assert.False(start.UseShellExecute);
    }

    [Theory]
    [InlineData(@"\repo")]
    [InlineData("repo")]
    public async Task A_repository_root_that_is_not_fully_qualified_is_refused(string root)
    {
        if (!OperatingSystem.IsWindows() && root.StartsWith('\\')) return; // "\repo" is a relative name off Windows
        var diff = new CommitDiff(_editor, _ => { }, _temp);
        var p = new RpcParams(JsonSerializer.SerializeToElement(new { repositoryRoot = root, sha = "0123abc", files = new[] { new { status = "M", path = "a.txt" } } }));

        await Assert.ThrowsAsync<RpcException>(() => diff.ShowAsync(p, CancellationToken.None));
    }

    [Fact]
    public async Task A_cancelled_read_ends_the_program_and_leaves_no_partial_file()
    {
        // A program that writes now and then for 30 s, as a git show of a large file streams it.
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "ping", "-n", "30", "127.0.0.1" } }
            : new ProcessStartInfo("ping") { ArgumentList = { "-c", "30", "127.0.0.1" } };
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        Directory.CreateDirectory(_temp);
        string target = Path.Combine(_temp, "out.txt");
        Process? watcher = null;
        using var cancel = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();

        var run = CommitDiff.RunToFileAsync(start, target, cancel.Token, p =>
        {
            watcher = Process.GetProcessById(p.Id); // a handle of the test's own, still valid after the run disposes its
            cancel.CancelAfter(300);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        using (watcher)
        {
            Assert.NotNull(watcher);
            Assert.True(watcher!.WaitForExit(5000), "The program was not ended.");
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Took {watch.Elapsed}.");
        Assert.False(File.Exists(target));
    }

    [Fact]
    [Trait("Category", "Git")]
    public async Task A_path_that_reads_like_an_option_is_shown_as_a_path_under_a_root_that_ends_in_a_separator()
    {
        string repo = _editor.Root;
        Git(repo, "init", "-q");
        File.AppendAllText(Path.Combine(repo, ".git", "config"), "\n[user]\n\temail = t@example.invalid\n\tname = Test\n[commit]\n\tgpgsign = false\n");
        const string tricky = "dir/x --output=pwned.txt";
        _editor.Write(tricky, "one\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "first");
        string parent = Git(repo, "rev-parse", "HEAD").Trim();
        _editor.Write(tricky, "two\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "second");
        string sha = Git(repo, "rev-parse", "HEAD").Trim();

        var diff = new CommitDiff(_editor, _ => { }, _temp);
        var p = new RpcParams(JsonSerializer.SerializeToElement(new
        {
            // A trailing separator escaped the closing quote of the joined command line.
            repositoryRoot = repo + Path.DirectorySeparatorChar, sha, parentSha = parent,
            files = new[] { new { status = "M", path = tricky } },
        }));

        await diff.ShowAsync(p, CancellationToken.None);

        var shown = Assert.Single(_editor.Diffs);
        Assert.Equal(("one\n", "two\n"), (File.ReadAllText(shown.Left).Replace("\r\n", "\n"), File.ReadAllText(shown.Right).Replace("\r\n", "\n")));
        Assert.False(File.Exists(Path.Combine(repo, "pwned.txt")));
        Assert.Empty(Directory.EnumerateFiles(_temp, "pwned.txt", SearchOption.AllDirectories));
    }

    private static string Git(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in new[] { "-C", folder }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(" ", arguments)}: {git.StandardError.ReadToEnd()}");
        return output;
    }
}
