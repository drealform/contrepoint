using System.Diagnostics;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The problems list, file diagnostics, the problem-count push and the commit diff.</summary>
public sealed class ProblemsAndDiffTests : IDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly SettleTiming Quick = new(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50), TimeSpan.FromSeconds(2));
    private static readonly TimeSpan QuickPushDebounce = TimeSpan.FromMilliseconds(40);

    private readonly FakeEditorHost _editor = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;
    private readonly List<(string Method, JsonElement Params)> _notes = new();
    /// <summary>Called with each note's method as it is sent, after it is recorded.</summary>
    private Action<string>? _onNote;

    public ProblemsAndDiffTests()
    {
        _hands = new HandsCommands(_editor, Locator, new HostCapabilities(true, true, true, true, false, false, true), diagnosticsSettle: Quick, problemsPushDebounce: QuickPushDebounce);
        _hands.Notify = (method, payload) =>
        {
            lock (_notes) _notes.Add((method, JsonSerializer.SerializeToElement(payload)));
            _onNote?.Invoke(method);
        };
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    private async Task<JsonElement> ResultAsync(string method, object? @params = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
        var response = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    private EditorDiagnostic D(string relative, int line, DiagnosticSeverity severity, string message, string? code = "CS0001", int column = 4) =>
        new(_editor.PathOf(relative), line, column, severity, code, message);

    [Fact]
    public async Task Problems_are_distinct_errors_first_with_one_based_positions_and_relative_paths()
    {
        _editor.ProblemList.AddRange(new[]
        {
            D("src/b.cs", 9, DiagnosticSeverity.Warning, "Unused variable"),
            D("src/b.cs", 2, DiagnosticSeverity.Error, "Missing ;\n  here"),
            D("src/b.cs", 2, DiagnosticSeverity.Error, "Missing ; here"), // the same, reported again by a build
            D("src/a.cs", 5, DiagnosticSeverity.Error, "No such name"),
            D("src/a.cs", 1, DiagnosticSeverity.Information, "A hint"),
        });

        var errors = (await ResultAsync("workspace/getProblems", new { includeWarnings = false })).GetProperty("problems").EnumerateArray().ToList();
        Assert.Equal(new[] { ("src/a.cs", 6), ("src/b.cs", 3) }, errors.Select(e => (e.GetProperty("filePath").GetString()!, e.GetProperty("line").GetInt32())));
        Assert.Equal("Missing ; here", errors[1].GetProperty("message").GetString());
        Assert.Equal(5, errors[1].GetProperty("column").GetInt32());

        var all = (await ResultAsync("workspace/getProblems", new { includeWarnings = true })).GetProperty("problems").EnumerateArray().ToList();
        Assert.Equal(3, all.Count);
        Assert.True(all[2].GetProperty("isWarning").GetBoolean());
    }

    [Fact]
    public async Task Counts_are_pushed_on_connect_and_after_a_change_only_when_they_differ()
    {
        List<JsonElement> Pushes()
        {
            lock (_notes) return _notes.Where(n => n.Method == Problems.ChangedNotification).Select(n => n.Params).ToList();
        }
        var secondPush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _onNote = method =>
        {
            if (method == Problems.ChangedNotification && Pushes().Count >= 2) secondPush.TrySetResult();
        };
        _editor.ProblemList.Add(D("a.cs", 0, DiagnosticSeverity.Error, "x"));
        await _hands.OnBrainConnectedAsync(CancellationToken.None);

        _editor.RaiseProblemsChanged(); // same counts: nothing new
        _editor.ProblemList.Add(D("a.cs", 1, DiagnosticSeverity.Warning, "y"));
        _editor.RaiseProblemsChanged();
        // Wait for the second push, then a little more so a third, unwanted one would show.
        await secondPush.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(QuickPushDebounce + TimeSpan.FromMilliseconds(80));

        var pushes = Pushes();
        Assert.Equal(new[] { (1, 0), (1, 1) }, pushes.Select(p => (p.GetProperty("errorCount").GetInt32(), p.GetProperty("warningCount").GetInt32())));
    }

    /// <summary>Nobody awaits the call the app's connection makes, so its error was left unobserved.</summary>
    [Fact]
    public async Task An_editor_that_leaves_while_its_errors_are_counted_is_no_error()
    {
        _editor.ProblemsSource = () => Task.FromException<IReadOnlyList<EditorDiagnostic>>(new IOException("The editor disconnected."));

        await _hands.OnBrainConnectedAsync(CancellationToken.None);

        lock (_notes) Assert.DoesNotContain(_notes, n => n.Method == Problems.ChangedNotification);
    }

    [Fact]
    public async Task Diagnostics_list_a_files_errors_and_flag_those_about_names_only_generated_files_declare()
    {
        string file = _editor.Write("src/Use.cs", "class Use { }");
        string generated = _editor.Write("src/Gen.g.cs", "// <auto-generated/>\nclass Gen { }");
        string handWritten = _editor.Write("src/Real.cs", "class Real { }");
        _editor.Declarations["Gen"] = new() { generated };
        _editor.Declarations["Real"] = new() { handWritten, generated };
        _editor.FileDiagnostics[file] = new()
        {
            new EditorDiagnostic(file, 3, 1, DiagnosticSeverity.Error, "CS0117", "'Gen' does not contain a definition for 'Count'"),
            new EditorDiagnostic(file, 7, 1, DiagnosticSeverity.Error, "CS0117", "'Real' does not contain a definition for 'Size'"),
            new EditorDiagnostic(file, 8, 1, DiagnosticSeverity.Warning, "CS0168", "Unused"),
        };

        var errors = (await ResultAsync("workspace/getDiagnostics", new { filePaths = new[] { file } })).GetProperty("errors").EnumerateArray().ToList();

        Assert.Equal(2, errors.Count);
        Assert.Equal(("src/Use.cs", 4, "CS0117", true), (errors[0].GetProperty("filePath").GetString(), errors[0].GetProperty("line").GetInt32(), errors[0].GetProperty("code").GetString(), errors[0].GetProperty("dependsOnGeneratedCode").GetBoolean()));
        Assert.False(errors[1].GetProperty("dependsOnGeneratedCode").GetBoolean());
    }

    [Fact]
    [Trait("Category", "Git")]
    public async Task A_commit_is_shown_file_by_file_from_git()
    {
        string repo = _editor.Root;
        Git(repo, "init -q");
        File.AppendAllText(Path.Combine(repo, ".git", "config"), "\n[user]\n\temail = t@example.invalid\n\tname = Test\n[commit]\n\tgpgsign = false\n");
        _editor.Write("keep.txt", "one\n");
        _editor.Write("gone.txt", "bye\n");
        Git(repo, "add -A");
        Git(repo, "commit -q -m first");
        string parent = Git(repo, "rev-parse HEAD").Trim();
        _editor.Write("keep.txt", "two\n");
        File.Delete(_editor.PathOf("gone.txt"));
        _editor.Write("new.txt", "hello\n");
        Git(repo, "add -A");
        Git(repo, "commit -q -m second");
        string sha = Git(repo, "rev-parse HEAD").Trim();

        var shown = await ResultAsync("scm/showCommitChanges", new
        {
            repositoryRoot = repo, sha, parentSha = parent, title = "Second",
            files = new[] { new { status = "M", path = "keep.txt" }, new { status = "D", path = "gone.txt" }, new { status = "A", path = "new.txt" } },
        });

        Assert.Equal(3, shown.GetProperty("shown").GetInt32());
        var keep = _editor.Diffs[0];
        Assert.Equal(("one\n", "two\n"), (File.ReadAllText(keep.Left).Replace("\r\n", "\n"), File.ReadAllText(keep.Right).Replace("\r\n", "\n")));
        Assert.Equal(("bye\n", ""), (File.ReadAllText(_editor.Diffs[1].Left).Replace("\r\n", "\n"), File.ReadAllText(_editor.Diffs[1].Right)));
        Assert.Equal(("", "hello\n"), (File.ReadAllText(_editor.Diffs[2].Left), File.ReadAllText(_editor.Diffs[2].Right).Replace("\r\n", "\n")));

        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "2", method = "scm/showCommitChanges", @params = new { repositoryRoot = repo, sha, files = new[] { new { status = "M", path = "../outside.txt" } } } });
        var refused = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.Contains("not inside the repository", refused.GetProperty("error").GetProperty("message").GetString());
    }

    private static string Git(string folder, string arguments)
    {
        var start = new ProcessStartInfo("git", $"-C \"{folder}\" {arguments}") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var git = Process.Start(start)!;
        string output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {arguments}: {git.StandardError.ReadToEnd()}");
        return output;
    }
}
