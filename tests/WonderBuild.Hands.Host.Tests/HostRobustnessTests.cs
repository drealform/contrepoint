using System.Diagnostics;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;
using Xunit.Abstractions;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The workspace boundary through links, and results that arrive out of order: the problem counts, the unsaved files
/// and git's file list.
/// </summary>
public sealed class HostRobustnessTests : IDisposable
{
    private readonly FakeEditorHost _editor = new();
    private readonly ITestOutputHelper _output;
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "wb-hands-outside-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _links = new();

    public HostRobustnessTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        // The links first: a folder delete must never reach through one into its target.
        foreach (string link in _links)
        {
            try
            {
                Directory.Delete(link);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _editor.Dispose();
        try
        {
            Directory.Delete(_outside, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData("src/a\n!echo pwned.txt")]
    [InlineData("src/a\r.txt")]
    [InlineData("src/a\u0000.txt")]
    [InlineData("src/a\t.txt")]
    public async Task A_path_with_a_control_character_never_reaches_the_editor(string relative)
    {
        var refused = await Assert.ThrowsAsync<RpcException>(() =>
            new WorkspaceFiles(_editor).RequireAllowedAsync(_editor.PathOf(relative), CancellationToken.None));

        Assert.Equal(RpcException.InvalidParams, refused.Code);
        Assert.Contains("control character", refused.Message);
    }


    [Theory]
    [InlineData(@"\??\C:\Work\x", @"C:\Work\x")]
    [InlineData(@"\\?\D:\x", @"D:\x")]
    [InlineData(@"\??\UNC\server\share\x", @"\\server\share\x")]
    [InlineData(@"\\?\UNC\server\share", @"\\server\share")]
    [InlineData(@"..\sibling", @"..\sibling")]
    [InlineData(@"C:\plain", @"C:\plain")]
    public void A_link_target_in_NT_form_becomes_the_Win32_path(string target, string expected) =>
        Assert.Equal(expected, WorkspaceFiles.FromNtForm(target));

    [Theory]
    [InlineData(@"\??\Volume{5f1e2c3d-0000-0000-0000-000000000000}\x")]
    [InlineData(@"\\?\GLOBALROOT\Device\HarddiskVolume3\x")]
    public void A_link_target_the_host_cannot_place_is_never_read_as_a_relative_path(string target) =>
        Assert.Same(WorkspaceFiles.Unresolvable, WorkspaceFiles.FromNtForm(target));
    [Fact]
    public async Task A_link_inside_the_workspace_to_an_outside_folder_is_refused()
    {
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "secret");
        string link = _editor.PathOf("linked");
        if (!TryLinkFolder(link, _outside)) return;

        string secret = Path.Combine(link, "secret.txt");
        Assert.True(WorkspaceFiles.IsInside(secret, new[] { _editor.Root })); // as written it looks inside
        Assert.False(WorkspaceFiles.IsInsideResolved(secret, new[] { _editor.Root }));
        Assert.False(WorkspaceFiles.IsInsideResolved(Path.Combine(link, "new.txt"), new[] { _editor.Root })); // a new file there too
        Assert.False(WorkspaceFiles.IsInsideResolved(link, new[] { _editor.Root }));

        var files = new WorkspaceFiles(_editor);
        var refused = await Assert.ThrowsAsync<RpcException>(() => files.RequireAllowedAsync(secret, CancellationToken.None));
        Assert.Contains("outside the open workspace", refused.Message);
        await Assert.ThrowsAsync<RpcException>(() => files.RequireAllowedAsync("linked/secret.txt", CancellationToken.None));
    }

    [Fact]
    public async Task A_link_to_a_folder_inside_the_workspace_stays_allowed_under_its_own_name()
    {
        string real = _editor.Write("src/Real/A.cs", "class A { }");
        string link = _editor.PathOf("alias");
        if (!TryLinkFolder(link, Path.GetDirectoryName(real)!)) return;

        string throughLink = Path.Combine(link, "A.cs");
        Assert.True(WorkspaceFiles.IsInsideResolved(throughLink, new[] { _editor.Root }));
        // The path is used as given: only the check follows the link.
        Assert.Equal(throughLink, await new WorkspaceFiles(_editor).RequireAllowedAsync(throughLink, CancellationToken.None));
    }

    [Fact]
    public async Task Outside_git_the_folder_walks_do_not_follow_links()
    {
        // As git's own list: a link to an outside folder is not read, and one to a parent does not loop.
        File.WriteAllText(Path.Combine(_outside, "secret.cs"), "class Secret { } // needle");
        _editor.Write("src/A.cs", "class A { } // needle");
        if (!TryLinkFolder(_editor.PathOf("src/outside"), _outside) || !TryLinkFolder(_editor.PathOf("src/loop"), _editor.Root)) return;

        var match = Assert.Single(await new WorkspaceFiles(_editor).GrepAsync("needle", CancellationToken.None));
        Assert.EndsWith("A.cs", match.File);

        var map = await new SymbolMap(_editor, new WonderBuild.Hands.Host.Locator.CoreLocator(), _ => { }).BuildAsync(50, null, null, default);
        string outline = System.Text.Json.JsonSerializer.Serialize(map);
        Assert.Contains("A.cs", outline);
        Assert.DoesNotContain("secret.cs", outline);
        Assert.DoesNotContain("loop", outline);

        Assert.EndsWith("A.cs", Assert.Single(LanguageIndex.ListFiles(new[] { _editor.Root }, CancellationToken.None)));
    }

    [Fact]
    public void A_workspace_root_reached_through_a_link_holds_its_files()
    {
        string file = _editor.Write("src/A.cs", "class A { }");
        string rootLink = Path.Combine(_outside, "workspace-link");
        if (!TryLinkFolder(rootLink, _editor.Root)) return;

        // The root as the editor names it may be the link (macOS /var -> /private/var), the file either way.
        Assert.True(WorkspaceFiles.IsInsideResolved(file, new[] { rootLink }));
        Assert.True(WorkspaceFiles.IsInsideResolved(Path.Combine(rootLink, "src", "A.cs"), new[] { _editor.Root }));
        Assert.True(WorkspaceFiles.IsInsideResolved(Path.Combine(rootLink, "src", "New.cs"), new[] { rootLink }));
        Assert.False(WorkspaceFiles.IsInsideResolved(Path.Combine(_outside, "other.txt"), new[] { rootLink }));
    }

    [Fact]
    public void A_knowledge_file_linked_from_outside_the_workspace_is_not_read()
    {
        string sharedFolder = Path.Combine(_outside, "shared");
        Directory.CreateDirectory(sharedFolder);
        File.WriteAllText(Path.Combine(sharedFolder, "notes.md"), "outside");
        _editor.Write("AGENTS.md", "inside");
        if (!TryLinkFolder(_editor.PathOf("shared"), sharedFolder)) return;

        var log = new List<string>();
        var files = WorkspaceKnowledge.Read(_editor.Root, log.Add, coreFiles: new[] { "shared/notes.md" });

        Assert.Equal(new[] { "AGENTS.md" }, files.Select(f => f.RelativePath));
        Assert.Contains(log, l => l.Contains("outside the workspace", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_slow_problem_count_that_finishes_last_does_not_overwrite_the_newer_one()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<EditorDiagnostic>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var oneError = new[] { Diagnostic("a.cs", 0, DiagnosticSeverity.Error) };
        var twoErrors = new[] { Diagnostic("a.cs", 0, DiagnosticSeverity.Error), Diagnostic("b.cs", 1, DiagnosticSeverity.Error) };
        _editor.ProblemsSource = () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                slowStarted.TrySetResult();
                return slow.Task;
            }
            return Task.FromResult<IReadOnlyList<EditorDiagnostic>>(twoErrors);
        };
        var pushes = new List<ProblemsSummaryPayload>();
        var pushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var problems = new Problems(_editor, (_, payload) =>
        {
            lock (pushes) pushes.Add((ProblemsSummaryPayload)payload!);
            pushed.TrySetResult();
        }, pushDebounce: TimeSpan.FromMilliseconds(20));

        _editor.RaiseProblemsChanged();
        await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _editor.RaiseProblemsChanged();
        await pushed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        slow.SetResult(oneError); // the older fetch answers last
        await Task.Delay(150);

        lock (pushes) Assert.Equal(new[] { new ProblemsSummaryPayload(2, 0) }, pushes);
    }

    [Fact]
    public async Task A_slow_unsaved_file_list_that_finishes_last_does_not_overwrite_the_newer_one()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        string a = _editor.PathOf("A.cs"), b = _editor.PathOf("B.cs");
        _editor.DirtyFilesSource = () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                slowStarted.TrySetResult();
                return slow.Task;
            }
            return Task.FromResult<IReadOnlyList<string>>(new[] { a, b });
        };
        var pushes = new List<IReadOnlyList<string>>();
        var pushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = new DirtyFilesWatch(_editor, (_, payload) =>
        {
            lock (pushes) pushes.Add(((DirtyFilesPayload)payload!).Files);
            pushed.TrySetResult();
        }, TimeSpan.FromMilliseconds(20));
        string c = _editor.Write("C.cs", "class C { }");
        _editor.Open(c, "class C { }", dirty: false);

        _editor.UserEdit(c, TextRange.At(new TextPosition(0, 0)), " ");
        await slowStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _editor.UserEdit(c, TextRange.At(new TextPosition(0, 0)), " ");
        await pushed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        slow.SetResult(new[] { a }); // the older fetch answers last
        await Task.Delay(150);

        lock (pushes) Assert.Equal(new[] { new[] { a, b } }, pushes.Select(p => p.ToArray()));
    }

    [Fact]
    public async Task Git_is_asked_once_for_callers_that_ask_together_and_a_slow_list_is_not_stored_expired()
    {
        string root = Path.Combine(_outside, "repo");
        Directory.CreateDirectory(root);
        int runs = 0;
        var release = new ManualResetEventSlim();
        GitFileList.GitRunner git = (arguments, _) =>
        {
            Interlocked.Increment(ref runs);
            release.Wait(TimeSpan.FromSeconds(30));
            return arguments == "ls-files -z --stage" ? "100644 a1 0\tA.cs\0" : "";
        };

        var first = Task.Run(() => GitFileList.For(root, git));
        var second = Task.Run(() => GitFileList.For(root, git));
        // Longer than a list is reused: a list that took this long must still be fresh when it arrives.
        await Task.Delay(TimeSpan.FromSeconds(2.2));
        release.Set();

        Assert.Equal(new[] { "A.cs" }, await first.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(new[] { "A.cs" }, await second.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(new[] { "A.cs" }, GitFileList.For(root, git));
        Assert.Equal(3, Volatile.Read(ref runs)); // one listing: staged, deleted, untracked
    }

    private EditorDiagnostic Diagnostic(string relative, int line, DiagnosticSeverity severity) =>
        new(_editor.PathOf(relative), line, 0, severity, "CS0001", "x");

    /// <summary>
    /// A symbolic link to the folder, or on Windows without the right to make one (no developer mode) a junction. False,
    /// with the reason in the test output, when neither can be made: the test then checks nothing.
    /// </summary>
    private bool TryLinkFolder(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        try
        {
            Directory.CreateSymbolicLink(link, target);
            _links.Add(link);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            if (!OperatingSystem.IsWindows())
            {
                _output.WriteLine($"Skipped: no symbolic link could be made ({ex.Message}).");
                return false;
            }
        }

        var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        using var mklink = Process.Start(start)!;
        var output = mklink.StandardOutput.ReadToEndAsync();
        var error = mklink.StandardError.ReadToEndAsync();
        if (!mklink.WaitForExit(30_000) || mklink.ExitCode != 0 || !Directory.Exists(link))
        {
            _output.WriteLine($"Skipped: neither a symbolic link (developer mode) nor a junction could be made: {error.Result}{output.Result}");
            return false;
        }
        _links.Add(link);
        return true;
    }
}
