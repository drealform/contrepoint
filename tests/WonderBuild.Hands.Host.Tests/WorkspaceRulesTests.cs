using System.Diagnostics;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Symbols;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The per-session workspace rules ported from VS Code Hands: the C# language-index check (languageIndex.test.ts), the
/// repository-subfolder opt-in (repoContext.test.ts) and the harness-knowledge notice (harnessKnowledgeNotice.test.ts).
/// </summary>
public sealed class WorkspaceRulesTests : IDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly HostCapabilities Capabilities = new(true, false, true, false, false, false, true);

    private readonly FakeEditorHost _fake = new();
    private readonly AskingEditor _editor;

    public WorkspaceRulesTests()
    {
        _editor = new AskingEditor(_fake);
    }

    public void Dispose() => _fake.Dispose();

    // --- Language index: the check ---

    private string Core => _fake.Write("src/Core/Core.csproj", "<Project />");
    private string Tests => _fake.Write("tests/Core.Tests/Core.Tests.csproj", "<Project />");

    private string Source(string relative, string? typeName)
    {
        string path = _fake.Write(relative, "// source");
        if (typeName != null)
        {
            var range = new TextRange(new TextPosition(0, 0), new TextPosition(9, 1));
            var type = new DocumentSymbol(typeName, "", SymbolKinds.Class, range, range, Array.Empty<DocumentSymbol>());
            _fake.Symbols[Path.GetFullPath(path)] = new[] { new DocumentSymbol("WonderBuild.Core", "", SymbolKinds.Namespace, range, range, new[] { type }) };
        }
        return path;
    }

    /// <summary>The declaration search finds the type in these files (the language server loaded their projects).</summary>
    private void Indexed(string typeName, params string[] files) => _fake.Declarations[typeName] = files.ToList();

    private Task<LanguageIndexStatusPayload?> CheckAsync(string? defaultSolution = null) =>
        LanguageIndex.CheckCSharpAsync(_editor, defaultSolution, CancellationToken.None);

    private static void AssertStatus(LanguageIndexStatusPayload? status, int projectCount, params string[] unloaded)
    {
        Assert.NotNull(status);
        Assert.Equal("csharp", status!.Language);
        Assert.Equal(projectCount, status.ProjectCount);
        Assert.Equal(unloaded, status.UnloadedProjects);
    }

    [Fact]
    public async Task The_check_names_the_projects_whose_declared_type_the_declaration_search_cannot_find()
    {
        _ = Core;
        _ = Tests;
        string formatter = Source("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter");
        Source("tests/Core.Tests/SourceCodeFormatterTests.cs", "SourceCodeFormatterTests");
        Indexed("SourceCodeFormatter", formatter);

        AssertStatus(await CheckAsync(), 2, "tests/Core.Tests/Core.Tests.csproj");
    }

    // --- An editor without per-file symbols (Visual Studio leaves outlines to the host): the host's C# parser names the type ---

    /// <summary>A C# file the editor gives no symbols for (null: no provider), declaring <paramref name="typeName"/>.</summary>
    private string Unoutlined(string relative, string typeName) =>
        _fake.Write(relative, $"namespace WonderBuild.Core;\n\npublic class {typeName}\n{{\n}}\n");

    [Fact]
    public async Task Without_editor_symbols_the_host_parses_the_type_and_the_editors_search_decides()
    {
        _ = Core;
        _ = Tests;
        Indexed("SourceCodeFormatter", Unoutlined("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter"));
        Unoutlined("tests/Core.Tests/SourceCodeFormatterTests.cs", "SourceCodeFormatterTests");

        AssertStatus(await CheckAsync(), 2, "tests/Core.Tests/Core.Tests.csproj");
    }

    [Fact]
    public async Task Without_editor_symbols_every_project_found_is_a_complete_index()
    {
        _ = Core;
        Indexed("SourceCodeFormatter", Unoutlined("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter"));

        AssertStatus(await CheckAsync(), 1);
    }

    [Fact]
    public async Task Without_editor_symbols_a_search_that_finds_nothing_probed_nothing_rather_than_every_project_unloaded()
    {
        _ = Core;
        _ = Tests;
        Unoutlined("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter");
        Unoutlined("tests/Core.Tests/SourceCodeFormatterTests.cs", "SourceCodeFormatterTests");

        // An editor with no C# language service, or one still loading: nothing is known, so the check runs again.
        AssertStatus(await CheckAsync(), 0);
    }

    [Fact]
    public async Task The_check_reports_a_complete_index_when_every_probed_type_is_found_in_its_own_file()
    {
        _ = Core;
        _ = Tests;
        Indexed("SourceCodeFormatter", Source("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter"));
        Indexed("SourceCodeFormatterTests", Source("tests/Core.Tests/SourceCodeFormatterTests.cs", "SourceCodeFormatterTests"));

        AssertStatus(await CheckAsync(), 2);
    }

    [Fact]
    public async Task A_type_found_only_in_another_file_does_not_count()
    {
        _ = Core;
        Source("src/Core/Formatter.cs", "Formatter");
        Indexed("Formatter", _fake.PathOf("elsewhere/Formatter.cs"));

        AssertStatus(await CheckAsync(), 1, "src/Core/Core.csproj");
    }

    [Fact]
    public async Task The_check_skips_files_without_a_type_and_leaves_out_a_project_with_none()
    {
        _ = Core;
        _ = Tests;
        Source("src/Core/GlobalUsings.cs", "ShouldNeverBeProbed");
        Indexed("SourceCodeFormatter", Source("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter"));

        var status = await CheckAsync();

        Assert.Equal(new[] { "SourceCodeFormatter" }, _editor.DeclarationQueries);
        AssertStatus(status, 1);
    }

    [Fact]
    public async Task A_file_of_a_nested_project_counts_for_that_project_not_the_one_above_it()
    {
        _ = Core;
        _fake.Write("src/Core/Plugins/Plugins.csproj", "<Project />");
        Source("src/Core/Plugins/Plugin.cs", "Plugin");

        AssertStatus(await CheckAsync(), 1, "src/Core/Plugins/Plugins.csproj");
    }

    [Fact]
    public async Task Only_the_projects_of_the_solution_at_the_workspace_root_are_probed()
    {
        _ = Core;
        _ = Tests;
        _fake.Write("tools/Tool/Tool.csproj", "<Project />");
        Indexed("SourceCodeFormatter", Source("src/Core/SourceCodeFormatter.cs", "SourceCodeFormatter"));
        Indexed("SourceCodeFormatterTests", Source("tests/Core.Tests/SourceCodeFormatterTests.cs", "SourceCodeFormatterTests"));
        Source("tools/Tool/Tool.cs", "Tool");
        _fake.Write("App.slnx", "<Solution>\n  <Folder Name=\"/src/\">\n    <Project Path=\"src/Core/Core.csproj\" />\n  </Folder>\n  <Project Path=\"tests\\Core.Tests\\Core.Tests.csproj\" />\n</Solution>");

        var status = await CheckAsync();

        AssertStatus(status, 2); // Tool.csproj is outside the solution: never loaded, never reported
        Assert.DoesNotContain("Tool", _editor.DeclarationQueries);
    }

    [Fact]
    public async Task A_solution_in_a_subfolder_is_used_when_the_workspace_root_has_none()
    {
        _fake.Write("app/src/Core/Core.csproj", "<Project />");
        _fake.Write("tools/Tool/Tool.csproj", "<Project />");
        Indexed("Core", Source("app/src/Core/Core.cs", "Core"));
        Source("tools/Tool/Tool.cs", "Tool");
        _fake.Write("app/App.slnx", "<Solution>\n  <Project Path=\"src/Core/Core.csproj\" />\n</Solution>");

        AssertStatus(await CheckAsync(), 1); // Tool.csproj is in no opened solution: not reported
    }

    [Fact]
    public async Task The_editors_default_solution_setting_names_the_solution_to_probe()
    {
        _ = Core;
        _ = Tests;
        Source("src/Core/Formatter.cs", "Formatter");
        Indexed("FormatterTests", Source("tests/Core.Tests/FormatterTests.cs", "FormatterTests"));
        _fake.Write("All.slnx", "<Solution>\n  <Project Path=\"src/Core/Core.csproj\" />\n  <Project Path=\"tests/Core.Tests/Core.Tests.csproj\" />\n</Solution>");
        _fake.Write("Tests.slnx", "<Solution>\n  <Project Path=\"tests/Core.Tests/Core.Tests.csproj\" />\n</Solution>");

        AssertStatus(await CheckAsync("Tests.slnx"), 1);
        AssertStatus(await CheckAsync(_fake.PathOf("All.slnx")), 2, "src/Core/Core.csproj");
        // "disable" opens no solution: the solutions at the root are used (both, so no project is reported wrongly).
        AssertStatus(await CheckAsync("disable"), 2, "src/Core/Core.csproj");
    }

    [Fact]
    public void The_projects_of_a_slnx_and_of_a_classic_sln_are_read()
    {
        Assert.Equal(new[] { "src/A/A.csproj" }, LanguageIndex.ParseSolutionProjects("<Solution>\n  <Project Path=\"src/A/A.csproj\" />\n  <Project Path=\"docs/readme.md\" />\n</Solution>"));
        string sln = string.Join("\r\n",
            "Microsoft Visual Studio Solution File, Format Version 12.00",
            "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"A\", \"src\\A\\A.csproj\", \"{11111111-1111-1111-1111-111111111111}\"",
            "EndProject",
            "Project(\"{2150E333-8FDC-42A3-9474-1A3956D46DE8}\") = \"Folder\", \"Folder\", \"{22222222-2222-2222-2222-222222222222}\"",
            "EndProject");
        Assert.Equal(new[] { "src\\A\\A.csproj" }, LanguageIndex.ParseSolutionProjects(sln));
    }

    [Fact]
    public async Task The_check_is_null_for_a_workspace_without_csharp_projects()
    {
        _fake.Write("index.ts", "export {};");
        Assert.Null(await CheckAsync());
    }

    [Fact]
    public async Task Without_a_language_server_no_project_can_be_probed()
    {
        _ = Core;
        _fake.Write("src/Core/Formatter.cs", "public class Formatter { }"); // no document symbols from the editor

        AssertStatus(await CheckAsync(), 0);
    }

    [Fact]
    public void At_most_five_projects_are_named()
    {
        var status = new LanguageIndexStatusPayload("csharp", 24, new[] { "a/A.csproj", "b/B.csproj", "c/C.csproj", "d/D.csproj", "e/E.csproj", "f/F.csproj", "g/G.csproj" });
        Assert.Equal("7 of 24 C# projects are not loaded in the editor: A, B, C, D, E and 2 more", LanguageIndex.Describe(status));
    }

    // --- Language index: the watch ---

    private static readonly LanguageIndexStatusPayload Incomplete = new("csharp", 2, new[] { "tests/Core.Tests/Core.Tests.csproj" });
    private static readonly LanguageIndexStatusPayload Complete = new("csharp", 2, Array.Empty<string>());

    private sealed record WatchRun(List<LanguageIndexStatusPayload> Sent, List<string> Warnings, LanguageIndexStatusPayload? Incomplete);

    /// <summary>Starts a watch whose checks answer from <paramref name="answers"/> in turn; returns after <paramref name="checks"/> checks ran.</summary>
    private static async Task<WatchRun> RunWatchAsync(LanguageIndexStatusPayload[] answers, int checks, TimeSpan grace)
    {
        var sent = new List<LanguageIndexStatusPayload>();
        var warnings = new List<string>();
        int ran = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = new LanguageIndexWatch(
            ct =>
            {
                var answer = answers[Math.Min(ran, answers.Length - 1)];
                if (++ran == checks)
                {
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(50);
                        done.TrySetResult();
                    });
                }
                return Task.FromResult<LanguageIndexStatusPayload?>(answer);
            },
            status => { lock (sent) sent.Add(status); },
            (message, _) => { lock (warnings) warnings.Add(message); return Task.CompletedTask; },
            _ => { },
            new LanguageIndexTiming(grace, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)));
        watch.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var incomplete = watch.Incomplete;
        watch.Dispose();
        lock (sent) lock (warnings) return new WatchRun(sent.ToList(), warnings.ToList(), incomplete);
    }

    [Fact]
    public async Task The_watch_reports_a_change_once_warns_once_when_projects_stop_loading_and_clears_when_they_load_again()
    {
        var run = await RunWatchAsync(new[] { Complete, Incomplete, Incomplete, Complete }, 4, TimeSpan.Zero);

        Assert.Equal(new[] { Complete, Incomplete, Complete }, run.Sent);
        var warning = Assert.Single(run.Warnings);
        Assert.Contains("1 of 2 C# projects are not loaded in the editor: Core.Tests", warning);
        Assert.StartsWith("Contrepoint: ", warning);
    }

    [Fact]
    public async Task The_watch_does_not_report_projects_still_loading_within_the_grace_period()
    {
        var run = await RunWatchAsync(new[] { Incomplete, Incomplete }, 2, TimeSpan.FromMinutes(1));

        Assert.Empty(run.Sent);
        Assert.Empty(run.Warnings);
        Assert.Null(run.Incomplete);
    }

    [Fact]
    public async Task The_watch_reports_nothing_while_no_project_could_be_probed_yet_then_the_first_real_result()
    {
        var unknown = new LanguageIndexStatusPayload("csharp", 0, Array.Empty<string>());
        var run = await RunWatchAsync(new[] { unknown, unknown, Incomplete }, 3, TimeSpan.Zero);

        Assert.Equal(new[] { Incomplete }, run.Sent); // a check that probed nothing must not read as a complete index
        Assert.Single(run.Warnings);
    }

    [Fact]
    public async Task The_watch_hands_the_reference_lookup_the_last_incomplete_status()
    {
        var run = await RunWatchAsync(new[] { Incomplete }, 1, TimeSpan.Zero);
        Assert.Equal(Incomplete, run.Incomplete);
    }

    [Fact]
    public async Task A_reference_lookup_carries_the_incomplete_status_and_asks_for_a_check_when_symbols_stay_unresolved()
    {
        int checks = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var again = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var hands = new HandsCommands(_editor, Locator, Capabilities);
        hands.LanguageIndex = new LanguageIndexWatch(
            _ =>
            {
                if (Interlocked.Increment(ref checks) == 1) first.TrySetResult();
                else again.TrySetResult();
                return Task.FromResult<LanguageIndexStatusPayload?>(Incomplete);
            },
            _ => { }, (_, _) => Task.CompletedTask, _ => { },
            new LanguageIndexTiming(TimeSpan.Zero, TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        hands.LanguageIndex.Start();
        await first.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => hands.LanguageIndex.Incomplete != null);

        var result = await ResultAsync(hands, "workspace/findReferenceExcerpts", new { symbols = new[] { "Nope.Missing" }, contextLines = 1, maxPerSymbol = 5 });

        Assert.Equal(1, result.GetProperty("languageIndex").GetProperty("unloadedProjects").GetArrayLength());
        await again.Task.WaitAsync(TimeSpan.FromSeconds(30)); // checked again soon, not after the hour
    }

    [Fact]
    public async Task The_session_sends_the_status_as_workspace_languageIndexChanged_and_again_when_the_app_reconnects()
    {
        _ = Core;
        Indexed("Formatter", Source("src/Core/Formatter.cs", "Formatter"));
        var sent = new List<(string Method, object? Payload)>();
        using var hands = new HandsCommands(_editor, Locator, Capabilities);
        var rules = EditorWorkspaceRules.Attach(hands, _editor, () => null, () => null,
            (method, payload) => { lock (sent) sent.Add((method, payload)); }, _ => { }, CancellationToken.None,
            git: NoGit);

        rules.OnAppConnected();
        await WaitUntilAsync(() => { lock (sent) return sent.Count == 1; });
        rules.OnAppConnected();
        await WaitUntilAsync(() => { lock (sent) return sent.Count == 2; });

        lock (sent)
        {
            Assert.All(sent, s => Assert.Equal("workspace/languageIndexChanged", s.Method));
            var status = Assert.IsType<LanguageIndexStatusPayload>(sent[1].Payload);
            Assert.Equal((1, 0), (status.ProjectCount, status.UnloadedProjects.Count));
        }
    }

    [Fact]
    public async Task The_next_check_waits_until_the_warning_is_shown_and_the_warning_is_cancelled_when_the_watch_stops()
    {
        int checks = 0;
        var warning = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var warningCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = new LanguageIndexWatch(
            _ =>
            {
                Interlocked.Increment(ref checks);
                return Task.FromResult<LanguageIndexStatusPayload?>(Incomplete);
            },
            _ => { },
            async (_, ct) =>
            {
                warning.TrySetResult(ct);
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                finally
                {
                    warningCancelled.TrySetResult();
                }
            },
            _ => { },
            new LanguageIndexTiming(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)));
        watch.Start();
        await warning.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // A recheck every millisecond, but the first check's report is still under way: no second check meanwhile.
        watch.RecheckSoon();
        await Task.Delay(100);
        Assert.Equal(1, Volatile.Read(ref checks));

        watch.Dispose();
        await warningCancelled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref checks));
    }

    // --- Repository around the workspace folder ---

    private static string? NoGit(string arguments, string folder) => null;

    /// <summary>A git that says the folder is <paramref name="prefix"/> inside the repository at <paramref name="top"/>.</summary>
    private static GitFileList.GitRunner GitAt(string top, string prefix) =>
        (arguments, _) => arguments.StartsWith("rev-parse", StringComparison.Ordinal) ? $"{top.Replace('\\', '/')}\n{prefix}\n" : null;

    /// <summary>A repository at the fake editor's root; the workspace folder is its subfolder src/App.</summary>
    private sealed class RepoLayout : IDisposable
    {
        public RepoLayout()
        {
            Root = Path.Combine(Path.GetTempPath(), "wb-repo-" + Guid.NewGuid().ToString("N"));
            Sub = Path.Combine(Root, "src", "App");
            Directory.CreateDirectory(Sub);
            Directory.CreateDirectory(Path.Combine(Root, ".git"));
            File.WriteAllText(Path.Combine(Root, "agents.md"), "Repository rules.");
            File.WriteAllText(Path.Combine(Root, "CLAUDE.md"), "Harness rules.");
            File.WriteAllText(Path.Combine(Root, "README.md"), "Not knowledge.");
            File.WriteAllText(Path.Combine(Root, "src", "agents.md"), "Between root and folder: never read.");
        }

        public string Root { get; }

        public string Sub { get; }

        public GitFileList.GitRunner Git => GitAt(Root, "src/App/");

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void The_repository_root_is_found_above_a_subfolder_and_none_at_the_root_or_outside_a_repository()
    {
        using var repo = new RepoLayout();

        var found = RepositoryContext.FindEnclosingRepository(repo.Sub, repo.Git);
        Assert.NotNull(found);
        Assert.Equal(repo.Root, found!.Root, ignoreCase: true);
        Assert.Equal(2, found.Depth);
        Assert.Null(RepositoryContext.FindEnclosingRepository(repo.Root, GitAt(repo.Root, "")));
        Assert.Null(RepositoryContext.FindEnclosingRepository(repo.Sub, NoGit));
    }

    [Fact]
    public void Git_finds_the_repository_root_of_a_real_repository()
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-gitrepo-" + Guid.NewGuid().ToString("N"));
        string sub = Path.Combine(root, "src", "App");
        Directory.CreateDirectory(sub);
        try
        {
            if (!RunGit("init -q", root)) return; // git not installed
            var found = RepositoryContext.FindEnclosingRepository(sub, GitFileList.RunGit);
            Assert.Equal(Path.GetFullPath(root), found?.Root, ignoreCase: true);
            Assert.Null(RepositoryContext.FindEnclosingRepository(root, GitFileList.RunGit));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void Only_the_knowledge_files_at_the_root_are_read_labelled_from_the_folder_and_a_harness_file_only_when_there_are_none()
    {
        using var repo = new RepoLayout();

        var files = RepositoryContext.ReadRepositoryKnowledge(new EnclosingRepository(repo.Root, 2), _ => { });
        var file = Assert.Single(files);
        Assert.Equal(("../../agents.md", "Repository rules."), (file.RelativePath, file.Content));

        File.Delete(Path.Combine(repo.Root, "agents.md"));
        file = Assert.Single(RepositoryContext.ReadRepositoryKnowledge(new EnclosingRepository(repo.Root, 1), _ => { }));
        Assert.Equal(("../CLAUDE.md", "Harness rules."), (file.RelativePath, file.Content));
    }

    /// <summary>A Hands over the repository's subfolder, with the session rules attached.</summary>
    private (HandsCommands Hands, EditorWorkspaceRules Rules, AskingEditor Editor) Session(RepoLayout repo, IWorkspaceChoiceStore store, bool canChoose = true)
    {
        var editor = new AskingEditor(_fake) { Roots = new[] { repo.Sub } };
        var hands = new HandsCommands(editor, Locator, Capabilities);
        var rules = EditorWorkspaceRules.Attach(hands, editor, () => store, () => null, (_, _) => { }, _ => { }, CancellationToken.None,
            canChoose, git: repo.Git);
        return (hands, rules, editor);
    }

    private static async Task<string[]> KnowledgeAsync(HandsCommands hands)
    {
        var result = await ResultAsync(hands, "workspace/getKnowledge");
        return result.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("relativePath").GetString()!).ToArray();
    }

    [Fact]
    public async Task A_failed_repository_detection_is_tried_again_and_a_cancelled_caller_stops_waiting()
    {
        using var repo = new RepoLayout();
        var store = new InMemoryWorkspaceChoiceStore();
        await store.SaveAsync(repo.Sub, new WorkspaceChoices(UseRepositoryKnowledge: true), CancellationToken.None);
        var editor = new AskingEditor(_fake) { Roots = new[] { repo.Sub } };
        int calls = 0;
        var gitBlocks = new ManualResetEventSlim(false);
        GitFileList.GitRunner git = (arguments, folder) =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1) throw new InvalidOperationException("git crashed");
            return repo.Git(arguments, folder);
        };
        var context = new RepositoryContext(editor, () => store, _ => { }, git: git);

        Assert.Empty(await context.KnowledgeAsync(CancellationToken.None)); // the first detection failed
        Assert.Equal(new[] { "../../agents.md" }, (await context.KnowledgeAsync(CancellationToken.None)).Select(f => f.RelativePath));
        Assert.Equal(2, calls);

        // A detection that hangs: the caller's token ends its wait.
        var hanging = new RepositoryContext(editor, () => store, _ => { }, git: (_, _) => { gitBlocks.Wait(TimeSpan.FromSeconds(30)); return null; });
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hanging.KnowledgeAsync(cancel.Token)).WaitAsync(TimeSpan.FromSeconds(30));
        gitBlocks.Set();
    }

    [Fact]
    public async Task The_repository_files_come_after_the_folders_own_knowledge_once_the_user_opted_in()
    {
        using var repo = new RepoLayout();
        File.WriteAllText(Path.Combine(repo.Sub, "agents.md"), "Folder rules.");
        var store = new InMemoryWorkspaceChoiceStore();
        await store.SaveAsync(repo.Sub, new WorkspaceChoices(UseRepositoryKnowledge: true), CancellationToken.None);
        var (hands, _, _) = Session(repo, store);
        using (hands)
        {
            Assert.Equal(new[] { "agents.md", "../../agents.md" }, await KnowledgeAsync(hands));
        }
    }

    [Fact]
    public async Task The_user_is_asked_once_when_the_app_connects_and_nothing_from_outside_is_sent_until_they_opt_in()
    {
        using var repo = new RepoLayout();
        var (hands, rules, editor) = Session(repo, new InMemoryWorkspaceChoiceStore());
        using (hands)
        {
            editor.Answer = null;
            Assert.Empty(await KnowledgeAsync(hands));
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);

            var question = Assert.Single(editor.Questions);
            Assert.Contains("part of the repository", question.Question);
            Assert.Equal(new[] { RepositoryContext.UseChoice, RepositoryContext.OffChoice }, question.Options);
            Assert.Empty(await KnowledgeAsync(hands));
        }
    }

    [Fact]
    public async Task The_core_knowledge_files_listed_in_the_app_are_sent_and_a_changed_list_applies_at_the_next_request()
    {
        using var repo = new RepoLayout();
        Directory.CreateDirectory(Path.Combine(repo.Sub, "docs"));
        File.WriteAllText(Path.Combine(repo.Sub, "CONTREPOINT.md"), "rules");
        File.WriteAllText(Path.Combine(repo.Sub, "docs", "style.md"), "style");
        var store = new InMemoryWorkspaceChoiceStore();
        var (hands, _, _) = Session(repo, store);
        using (hands)
        {
            Assert.Equal(new[] { "CONTREPOINT.md" }, await KnowledgeAsync(hands));

            await store.SaveAsync(repo.Sub, new WorkspaceChoices { CoreKnowledgeFiles = new[] { "docs/style.md", "docs/gone.md" } }, CancellationToken.None);
            Assert.Equal(new[] { "CONTREPOINT.md", "docs/style.md" }, await KnowledgeAsync(hands));
        }
    }

    [Fact]
    public void The_list_says_where_each_file_comes_from_and_why_one_is_not_sent()
    {
        using var repo = new RepoLayout();
        Directory.CreateDirectory(Path.Combine(repo.Sub, "docs"));
        foreach (string file in new[] { "agents.md", "docs/style.md", "docs/team.md", "CLAUDE.md" }) File.WriteAllText(Path.Combine(repo.Sub, file), "x");
        File.WriteAllText(Path.Combine(repo.Sub, "package.json"), """{ "wb": { "knowledgeFiles": ["docs/team.md", "docs/style.md"] } }""");

        var list = WorkspaceKnowledge.List(repo.Sub, new[] { "docs/style.md", "../outside.md", "docs", "gone.md", "AGENTS.md" });

        Assert.Equal(new[]
        {
            ("../outside.md", KnowledgeOrigin.App, "outside the workspace"),
            ("agents.md", KnowledgeOrigin.Automatic, null),
            ("docs", KnowledgeOrigin.App, "a folder, not a file"),
            ("docs/style.md", KnowledgeOrigin.App, null),
            ("docs/team.md", KnowledgeOrigin.PackageJson, null),
            ("gone.md", KnowledgeOrigin.App, "not found"),
        }, list.Select(e => (e.RelativePath, e.Origin, e.Problem)));
    }

    [Fact]
    public async Task The_roots_knowledge_files_are_sent_after_use_repository_knowledge_files_and_stop_after_a_reset()
    {
        using var repo = new RepoLayout();
        var store = new InMemoryWorkspaceChoiceStore();
        var (hands, rules, editor) = Session(repo, store);
        using (hands)
        {
            editor.Answer = 0;
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);

            Assert.True((await store.LoadAsync(repo.Sub, CancellationToken.None)).UseRepositoryKnowledge);
            Assert.Equal(new[] { "../../agents.md" }, await KnowledgeAsync(hands));

            // The app's reset clears the answer: the next request sends nothing from outside the folder.
            await store.SaveAsync(repo.Sub, WorkspaceChoices.None, CancellationToken.None);
            Assert.Empty(await KnowledgeAsync(hands));
        }
    }

    [Fact]
    public async Task The_question_stays_quiet_after_dont_show_again_in_a_later_session_too()
    {
        using var repo = new RepoLayout();
        var store = new InMemoryWorkspaceChoiceStore();
        var (hands, rules, editor) = Session(repo, store);
        using (hands)
        {
            editor.Answer = 1;
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);
            Assert.True((await store.LoadAsync(repo.Sub, CancellationToken.None)).RepositoryWarningOff);
        }

        var (later, laterRules, laterEditor) = Session(repo, store);
        using (later)
        {
            await laterRules.Repository.OnAppConnectedAsync(CancellationToken.None);
            Assert.Empty(laterEditor.Questions);
        }
    }

    [Fact]
    public async Task An_editor_that_can_open_a_folder_is_offered_the_repository_root_and_opening_it_remembers_nothing()
    {
        using var repo = new RepoLayout();
        var store = new InMemoryWorkspaceChoiceStore();
        var (hands, rules, editor) = Session(repo, store);
        using (hands)
        {
            editor.CanOpenFolder = true;
            editor.Answer = 1;
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);

            var question = Assert.Single(editor.Questions);
            Assert.Equal(new[] { RepositoryContext.UseChoice, RepositoryContext.OpenChoice, RepositoryContext.OffChoice }, question.Options);
            Assert.Equal(new[] { repo.Root }, editor.OpenedFolders);
            Assert.Equal(WorkspaceChoices.None, await store.LoadAsync(repo.Sub, CancellationToken.None));
            Assert.Empty(await KnowledgeAsync(hands));
        }
    }

    [Fact]
    public async Task With_the_repository_root_offered_dont_show_again_is_still_remembered()
    {
        using var repo = new RepoLayout();
        var store = new InMemoryWorkspaceChoiceStore();
        var (hands, rules, editor) = Session(repo, store);
        using (hands)
        {
            editor.CanOpenFolder = true;
            editor.Answer = 2;
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);

            Assert.True((await store.LoadAsync(repo.Sub, CancellationToken.None)).RepositoryWarningOff);
            Assert.Empty(editor.OpenedFolders);
        }
    }

    [Fact]
    public async Task Without_a_choice_the_editor_confirms_the_opt_in_and_a_decline_is_not_remembered()
    {
        using var repo = new RepoLayout();
        var store = new InMemoryWorkspaceChoiceStore();
        var (hands, rules, editor) = Session(repo, store, canChoose: false);
        using (hands)
        {
            _fake.ConfirmAnswer = false;
            await rules.Repository.OnAppConnectedAsync(CancellationToken.None);

            var confirm = Assert.Single(editor.Confirms);
            Assert.Equal((RepositoryContext.UseChoice, RepositoryContext.NotNow), (confirm.ConfirmLabel, confirm.DeclineLabel));
            Assert.Empty(editor.Questions);
            Assert.Equal(WorkspaceChoices.None, await store.LoadAsync(repo.Sub, CancellationToken.None));
        }
    }

    // --- The notice that a harness file stands in for CONTREPOINT.md ---

    private string HarnessRoot()
    {
        _fake.Write("CLAUDE.md", "Use tabs.");
        return _fake.Root;
    }

    [Fact]
    public async Task The_notice_names_the_file_and_says_only_its_code_conventions_are_used_once_per_session()
    {
        string root = HarnessRoot();
        var notice = new HarnessKnowledgeNotice(_editor, () => new InMemoryWorkspaceChoiceStore(), _ => { });
        _editor.Answer = null;

        await notice.ShowAsync("CLAUDE.md", root, CancellationToken.None);
        await notice.ShowAsync("CLAUDE.md", root, CancellationToken.None);

        var question = Assert.Single(_editor.Questions).Question;
        Assert.Contains("CLAUDE.md", question);
        Assert.Contains("agent harness", question);
        Assert.Contains("CONTREPOINT.md", question);
    }

    [Fact]
    public async Task The_notice_is_not_shown_again_once_dismissed_in_a_later_session_either()
    {
        string root = HarnessRoot();
        var store = new InMemoryWorkspaceChoiceStore();
        _editor.Answer = 1;

        await new HarnessKnowledgeNotice(_editor, () => store, _ => { }).ShowAsync("CLAUDE.md", root, CancellationToken.None);
        await new HarnessKnowledgeNotice(_editor, () => store, _ => { }).ShowAsync("CLAUDE.md", root, CancellationToken.None);

        Assert.Single(_editor.Questions);
        Assert.True((await store.LoadAsync(root, CancellationToken.None)).HarnessNoticeDismissed);
    }

    [Fact]
    public async Task The_notice_copies_the_harness_file_to_contrepoint_md_and_opens_it_to_tune()
    {
        string root = HarnessRoot();
        _editor.Answer = 0;

        await new HarnessKnowledgeNotice(_editor, () => new InMemoryWorkspaceChoiceStore(), _ => { }).ShowAsync("CLAUDE.md", root, CancellationToken.None);

        string target = Path.Combine(root, "CONTREPOINT.md");
        Assert.Equal("Use tabs.", File.ReadAllText(target));
        Assert.Equal(target, _fake.ActivePath);
    }

    [Theory]
    [InlineData("../CLAUDE.md")]
    [InlineData("sub\\CLAUDE.md")]
    [InlineData("C:CLAUDE.md")]
    [InlineData("..")]
    public async Task The_notice_is_never_shown_for_a_path_that_is_not_a_file_name_at_the_root(string fileName)
    {
        string root = HarnessRoot();
        var log = new List<string>();
        _editor.Answer = 0;

        await new HarnessKnowledgeNotice(_editor, () => new InMemoryWorkspaceChoiceStore(), log.Add).ShowAsync(fileName, root, CancellationToken.None);

        Assert.Empty(_editor.Questions);
        Assert.False(File.Exists(Path.Combine(root, "CONTREPOINT.md")));
        Assert.Contains(log, l => l.Contains("not a file name"));
    }

    [Fact]
    public async Task The_notice_never_overwrites_a_contrepoint_md_that_exists_by_then()
    {
        string root = HarnessRoot();
        string target = _fake.Write("CONTREPOINT.md", "My own rules.");
        _editor.Answer = 0;

        await new HarnessKnowledgeNotice(_editor, () => new InMemoryWorkspaceChoiceStore(), _ => { }).ShowAsync("CLAUDE.md", root, CancellationToken.None);

        Assert.Equal("My own rules.", File.ReadAllText(target));
        Assert.Equal(target, _fake.ActivePath);
    }

    [Fact]
    public async Task A_knowledge_request_that_falls_back_to_a_harness_file_shows_the_notice_through_the_session_rules()
    {
        HarnessRoot();
        using var hands = new HandsCommands(_editor, Locator, Capabilities);
        EditorWorkspaceRules.Attach(hands, _editor, () => null, () => null, (_, _) => { }, _ => { }, CancellationToken.None, git: NoGit);
        _editor.Answer = null;

        Assert.Equal(new[] { "CLAUDE.md" }, await KnowledgeAsync(hands));
        await WaitUntilAsync(() => _editor.Questions.Count == 1);
        Assert.Contains("CLAUDE.md", _editor.Questions[0].Question);
    }

    // --- Helpers ---

    private static async Task<JsonElement> ResultAsync(HandsCommands hands, string method, object? @params = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
        var response = JsonDocument.Parse((await hands.CreateRouter().AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result").Clone();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("The condition never held.");
            await Task.Delay(10);
        }
    }

    private static bool RunGit(string arguments, string folder)
    {
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true });
            if (git == null) return false;
            git.WaitForExit(30_000);
            return git.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The fake editor, with the plugin's <c>choose</c>: records the questions and confirms it is asked, and the
    /// declaration searches, and answers <see cref="Answer"/>. <see cref="Roots"/> replaces the workspace folders.
    /// </summary>
    private sealed class AskingEditor : IEditorHost, IEditorChoice, IEditorOpenFolder
    {
        private readonly FakeEditorHost _inner;

        public AskingEditor(FakeEditorHost inner) => _inner = inner;

        public int? Answer { get; set; }

        /// <summary>Off by default: as a plugin that did not offer <c>openFolder</c>.</summary>
        public bool CanOpenFolder { get; set; }

        public List<string> OpenedFolders { get; } = new();

        public Task<bool> OpenFolderAsync(string folderPath, CancellationToken ct)
        {
            lock (OpenedFolders) OpenedFolders.Add(folderPath);
            return Task.FromResult(true);
        }

        public IReadOnlyList<string>? Roots { get; init; }

        public List<(string Question, IReadOnlyList<string> Options)> Questions { get; } = new();

        public List<(string Question, string ConfirmLabel, string DeclineLabel)> Confirms { get; } = new();

        public List<string> DeclarationQueries { get; } = new();

        public Task<int?> ChooseAsync(string question, IReadOnlyList<string> options, CancellationToken ct)
        {
            lock (Questions) Questions.Add((question, options));
            return Task.FromResult(Answer);
        }

        public Task<bool> ConfirmAsync(string question, string confirmLabel, string declineLabel, CancellationToken cancellationToken)
        {
            lock (Confirms) Confirms.Add((question, confirmLabel, declineLabel));
            return _inner.ConfirmAsync(question, confirmLabel, declineLabel, cancellationToken);
        }

        public Task<IReadOnlyList<string>?> FindDeclarationFilesAsync(string name, CancellationToken cancellationToken)
        {
            lock (DeclarationQueries) DeclarationQueries.Add(name);
            return _inner.FindDeclarationFilesAsync(name, cancellationToken);
        }

        public Task<EditorWorkspace> GetWorkspaceAsync(CancellationToken cancellationToken) =>
            Roots is { } roots ? Task.FromResult(new EditorWorkspace(roots, Path.GetFileName(roots[0]))) : _inner.GetWorkspaceAsync(cancellationToken);

        public EditorIdentity Identity => _inner.Identity;
        public Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken cancellationToken) => _inner.GetOpenDocumentAsync(filePath, cancellationToken);
        public Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken cancellationToken) => _inner.IsOpenInEditorAsync(filePath, cancellationToken);
        public Task<ActiveEditor?> GetActiveEditorAsync(CancellationToken cancellationToken) => _inner.GetActiveEditorAsync(cancellationToken);
        public Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken cancellationToken) => _inner.ShowDocumentAsync(filePath, cancellationToken);
        public Task SelectAsync(string filePath, TextRange range, CancellationToken cancellationToken) => _inner.SelectAsync(filePath, range, cancellationToken);
        public Task<IReadOnlyList<string>> GetDirtyFilesAsync(CancellationToken cancellationToken) => _inner.GetDirtyFilesAsync(cancellationToken);
        public Task<bool> SaveAllAsync(CancellationToken cancellationToken) => _inner.SaveAllAsync(cancellationToken);
        public Task<int?> ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken cancellationToken) => _inner.ApplyEditAsync(filePath, range, text, expectedVersion, cancellationToken);
        public Task<bool> SaveDocumentAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken) => _inner.SaveDocumentAsync(filePath, expectedVersion, cancellationToken);
        public Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken) => _inner.ReloadFromDiskAsync(filePath, expectedVersion, cancellationToken);
        public Task<bool> ReplaceSelectionAsync(string text, CancellationToken cancellationToken) => _inner.ReplaceSelectionAsync(text, cancellationToken);
        public Task SetHighlightAsync(string filePath, TextRange? range, HighlightKind kind, CancellationToken cancellationToken) => _inner.SetHighlightAsync(filePath, range, kind, cancellationToken);
        public Task ClearHighlightsAsync(CancellationToken cancellationToken) => _inner.ClearHighlightsAsync(cancellationToken);
        public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) => _inner.SetClipboardTextAsync(text, cancellationToken);
        public Task ShowMessageAsync(string message, bool isWarning, CancellationToken cancellationToken) => _inner.ShowMessageAsync(message, isWarning, cancellationToken);
        public Task<bool> MoveToTrashAsync(string filePath, CancellationToken cancellationToken) => _inner.MoveToTrashAsync(filePath, cancellationToken);
        public Task<IReadOnlyList<DocumentSymbol>?> GetDocumentSymbolsAsync(string filePath, CancellationToken cancellationToken) => _inner.GetDocumentSymbolsAsync(filePath, cancellationToken);
        public Task<IReadOnlyList<ReferenceSite>?> FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken) => _inner.FindReferencesAsync(symbol, maxSites, cancellationToken);
        public Task<IReadOnlyList<ReferenceSite>?> FindReferencesInFileAsync(string filePath, string symbolPath, int maxSites, CancellationToken cancellationToken) => _inner.FindReferencesInFileAsync(filePath, symbolPath, maxSites, cancellationToken);
        public Task<IReadOnlyList<EditorDiagnostic>> GetProblemsAsync(CancellationToken cancellationToken) => _inner.GetProblemsAsync(cancellationToken);
        public Task<IReadOnlyList<EditorDiagnostic>> GetFileDiagnosticsAsync(string filePath, CancellationToken cancellationToken) => _inner.GetFileDiagnosticsAsync(filePath, cancellationToken);
        public Task ShowDiffAsync(string leftPath, string rightPath, string title, string leftLabel, string rightLabel, CancellationToken cancellationToken) => _inner.ShowDiffAsync(leftPath, rightPath, title, leftLabel, rightLabel, cancellationToken);

        public event Action<string, int>? ActiveDocumentChanged { add => _inner.ActiveDocumentChanged += value; remove => _inner.ActiveDocumentChanged -= value; }
        public event Action? ProblemsChanged { add => _inner.ProblemsChanged += value; remove => _inner.ProblemsChanged -= value; }
        public event Action<DocumentChange>? DocumentChanged { add => _inner.DocumentChanged += value; remove => _inner.DocumentChanged -= value; }
        public event Action<string, string>? DocumentSaved { add => _inner.DocumentSaved += value; remove => _inner.DocumentSaved -= value; }
        public event Action<string>? DocumentClosed { add => _inner.DocumentClosed += value; remove => _inner.DocumentClosed -= value; }
    }
}
