using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Brain;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Remote;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;
using WonderBuild.Tests.Shared;
using HandsClient = WonderBuild.Hands.Host.Tests.Remote.EditorSessionTests.HandsClient;

namespace WonderBuild.Hands.Host.Tests.Remote;

/// <summary>
/// The editor's side of the editor protocol in .NET (editor-hosts-plan.md, V1: Visual Studio with the host in the app):
/// <see cref="EditorPluginConnection"/> against the app's <see cref="EditorSession"/>, end to end.
/// </summary>
public sealed class EditorPluginTests : IAsyncDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly EditorAppInfo App = new("1.0.3", Environment.ProcessId);
    private static readonly HostCapabilities Caps = new(true, true, true, true, false, false, true);

    private readonly FakeEditorHost _editor = new();
    private readonly List<Func<Task>> _cleanup = new();

    public async ValueTask DisposeAsync()
    {
        for (int i = _cleanup.Count - 1; i >= 0; i--) await _cleanup[i]();
        _editor.Dispose();
    }

    private sealed class ChoosingEditor : FakeEditorHost, IEditorChoice
    {
        public List<(string Question, IReadOnlyList<string> Options)> Asked { get; } = new();
        public int? Answer { get; set; }

        public Task<int?> ChooseAsync(string question, IReadOnlyList<string> options, CancellationToken ct)
        {
            Asked.Add((question, options));
            return Task.FromResult(Answer);
        }
    }

    private sealed class OpeningEditor : FakeEditorHost, IEditorOpenFolder
    {
        public bool CanOpenFolder { get; init; } = true;
        public List<string> Opened { get; } = new();

        public Task<bool> OpenFolderAsync(string folderPath, CancellationToken ct)
        {
            Opened.Add(folderPath);
            return Task.FromResult(true);
        }
    }

    private async Task<(EditorPluginConnection Plugin, EditorSession Session)> ConnectAsync(string reason = EditorProtocol.ReasonStartup, int quietMs = 50, IEditorHost? host = null)
    {
        var (editorSide, appSide) = await LoopbackAsync();
        var plugin = EditorPluginConnection.Start(editorSide, host ?? _editor, Caps, reason, quietInterval: TimeSpan.FromMilliseconds(quietMs));
        _cleanup.Add(() => { plugin.Dispose(); return Task.CompletedTask; });
        var session = await EditorSession.StartAsync(appSide, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
            pipeName: TestPipeNames.New("WonderBuildBridge-test"));
        _cleanup.Add(session.CloseAsync);
        await plugin.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        return (plugin, session);
    }

    [Fact]
    public async Task The_hello_describes_the_editor_and_the_Hands_methods_run_on_it_in_the_app()
    {
        string path = _editor.Write("src/a.cs", "class A {}\n");
        _editor.Open(path, "class A {}\n", version: 3, dirty: false);
        var (plugin, session) = await ConnectAsync(EditorProtocol.ReasonCommand);

        Assert.Equal(("1.0.3", Environment.ProcessId), (plugin.App!.AppVersion, plugin.App.AppPid));
        var hello = session.Hello;
        Assert.Equal(("fake", "Fake Editor", "0.0.1", Environment.ProcessId), (hello.Identity.HostKind, hello.Identity.HostName, hello.Identity.HandsVersion, hello.Identity.Pid));
        Assert.Equal(EditorProtocol.ReasonCommand, hello.Reason);
        Assert.Equal(_editor.Root, hello.Workspace.Roots.Single());
        Assert.True(hello.Capabilities.Decorations && hello.Capabilities.ProblemsPush && hello.Capabilities.ClipboardPaste);
        Assert.False(hello.Capabilities.DiagnosticsForUnopenedFiles);
        Assert.False(hello.CanReveal);
        Assert.Null(hello.TitleMarker);
        Assert.Null(hello.Keys);

        await using var brain = await HandsClient.ConnectAsync(session.HandsPipeName);
        var info = await brain.CallAsync("host/getInfo");
        Assert.Equal("fake", info.GetProperty("hostKind").GetString());
        var file = await brain.CallAsync("workspace/readFile", new { filePath = path });
        Assert.Contains("class A", file.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Choose_is_offered_and_routed_only_when_the_editor_can_ask()
    {
        using var choosing = new ChoosingEditor();
        var (_, session) = await ConnectAsync(host: choosing);
        Assert.True(session.Hello.Features.Choose);
        choosing.Answer = 2;
        Assert.Equal(2, await session.Editor.ChooseAsync("Which?", new[] { "a", "b", "c" }, default));
        Assert.Equal("Which?", choosing.Asked.Single().Question);
        Assert.Equal(new[] { "a", "b", "c" }, choosing.Asked.Single().Options);
        choosing.Answer = null;
        Assert.Null(await session.Editor.ChooseAsync("Which?", new[] { "a", "b", "c" }, default));

        var (_, plain) = await ConnectAsync();
        Assert.False(plain.Hello.Features.Choose);
    }

    [Fact]
    public async Task Open_folder_is_offered_and_routed_only_when_the_editor_can_open_one()
    {
        using var opening = new OpeningEditor();
        var (_, session) = await ConnectAsync(host: opening);
        Assert.True(session.Hello.Features.OpenFolder);
        Assert.True(session.Editor.CanOpenFolder);
        Assert.True(await session.Editor.OpenFolderAsync(opening.Root, default));
        Assert.Equal(new[] { opening.Root }, opening.Opened);

        using var unable = new OpeningEditor { CanOpenFolder = false };
        var (_, refused) = await ConnectAsync(host: unable);
        Assert.False(refused.Hello.Features.OpenFolder);
        Assert.False(await refused.Editor.OpenFolderAsync(unable.Root, default));
        Assert.Empty(unable.Opened);

        var (_, plain) = await ConnectAsync();
        Assert.False(plain.Hello.Features.OpenFolder);
    }

    private sealed class ClosingEditor : FakeEditorHost, IEditorCloseDocument
    {
        public bool CanCloseDocument { get; init; } = true;
        public List<string> Closed { get; } = new();

        public async Task<CloseDocumentOutcome> CloseDocumentIfUnmodifiedAsync(string filePath, CancellationToken ct)
        {
            if (!await IsOpenInEditorAsync(filePath, ct)) return CloseDocumentOutcome.NotOpen;
            if (IsDirty(filePath)) return CloseDocumentOutcome.Unsaved;
            UserClose(filePath);
            Closed.Add(filePath);
            return CloseDocumentOutcome.Closed;
        }
    }

    [Fact]
    public async Task A_file_created_over_a_leftover_tab_closes_the_tab_through_the_plugin_and_opens_fresh()
    {
        using var closing = new ClosingEditor();
        string path = closing.PathOf("src/gone.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        closing.Open(path, "export const old = 1;\n", dirty: false);
        var (_, session) = await ConnectAsync(host: closing);
        Assert.True(session.Hello.Features.CloseDocument);

        await using var brain = await HandsClient.ConnectAsync(session.HandsPipeName);
        var created = await brain.CallAsync("editor/applyMutation", new
        {
            mutationId = "c1", filePath = path, action = "CreateFile", targetSymbol = "gone.ts", expectedReplacement = "export const created = 2;\n",
        });

        Assert.True(created.GetProperty("success").GetBoolean(), created.ToString());
        Assert.Equal(new[] { path }, closing.Closed);
        Assert.Equal("export const created = 2;\n", File.ReadAllText(path));
        Assert.Equal("export const created = 2;\n", closing.TextOf(path));
        Assert.False(closing.IsDirty(path));

        using var unable = new ClosingEditor { CanCloseDocument = false };
        var (_, refused) = await ConnectAsync(host: unable);
        Assert.False(refused.Hello.Features.CloseDocument);
        Assert.Equal(CloseDocumentOutcome.Failed, await refused.Editor.CloseDocumentIfUnmodifiedAsync(unable.PathOf("a.ts"), default));
    }

    [Fact]
    public async Task Every_editor_member_crosses_the_wire_both_ways()
    {
        var (_, session) = await ConnectAsync();
        var remote = session.Editor;
        string path = _editor.Write("a.cs", "class A {}\n");
        _editor.Open(path, "class A {}\n", version: 7);

        var doc = await remote.GetOpenDocumentAsync(path, default);
        Assert.Equal(("class A {}\n", 7, "csharp", true), (doc!.Text, doc.Version, doc.LanguageId, doc.IsDirty));
        Assert.Null(await remote.GetOpenDocumentAsync(_editor.PathOf("missing.cs"), default));

        var range = new TextRange(new TextPosition(0, 6), new TextPosition(0, 7));
        Assert.Null(await remote.ApplyEditAsync(path, range, "B", expectedVersion: 6, default));
        Assert.Equal(8, await remote.ApplyEditAsync(path, range, "B", expectedVersion: 7, default));
        Assert.Equal("class B {}\n", _editor.TextOf(path));
        Assert.Equal(new[] { path }, await remote.GetDirtyFilesAsync(default));
        Assert.False(await remote.SaveDocumentAsync(path, 7, default));
        Assert.True(await remote.SaveDocumentAsync(path, null, default));
        Assert.Empty(await remote.GetDirtyFilesAsync(default));

        await remote.SelectAsync(path, range, default);
        Assert.Equal((path, range), _editor.Selections.Single());
        await remote.SetHighlightAsync(path, range, HighlightKind.Delete, default);
        Assert.Equal((path, range, HighlightKind.Delete), _editor.Highlight);
        await remote.SetHighlightAsync(path, null, HighlightKind.Change, default);
        Assert.Null(_editor.Highlight);
        await remote.SetClipboardTextAsync("paste me", default);
        Assert.Equal("paste me", _editor.Clipboard);
        await remote.ShowMessageAsync("careful", isWarning: true, default);
        Assert.Contains("careful", _editor.Warnings);
        _editor.ConfirmAnswer = false;
        Assert.False(await remote.ConfirmAsync("Delete?", "Delete", "Keep", default));

        var active = await remote.ShowDocumentAsync(path, default);
        Assert.Equal(path, active.FilePath);
        var editor = await remote.GetActiveEditorAsync(default);
        Assert.Equal(path, editor!.Document.FilePath);
    }

    [Fact]
    public async Task Language_results_keep_their_shape_and_unknowns_stay_null()
    {
        var (_, session) = await ConnectAsync();
        var remote = session.Editor;
        string path = _editor.Write("a.cs", "class A { void M() {} }");
        var whole = new TextRange(new TextPosition(0, 0), new TextPosition(0, 23));
        var name = new TextRange(new TextPosition(0, 6), new TextPosition(0, 7));
        _editor.Symbols[path] = new[] { new DocumentSymbol("A", "class", 4, whole, name, new[] { new DocumentSymbol("M()", "", 5, whole, name, Array.Empty<DocumentSymbol>()) }) };
        _editor.References["A.M"] = new() { new ReferenceSite(path, 3) };
        _editor.ProblemList.Add(new EditorDiagnostic(path, 2, 4, DiagnosticSeverity.Warning, "CS0168", "unused"));
        _editor.ProblemList.Add(new EditorDiagnostic(path, 5, 0, DiagnosticSeverity.Error, null, "broken"));

        var symbols = (await remote.GetDocumentSymbolsAsync(path, default))!;
        Assert.Equal(("A", "class", 4, name), (symbols[0].Name, symbols[0].Detail, symbols[0].Kind, symbols[0].SelectionRange));
        Assert.Equal("M()", symbols.Single().Children.Single().Name);
        Assert.Null(await remote.GetDocumentSymbolsAsync(_editor.PathOf("other.cs"), default));
        Assert.Equal(new ReferenceSite(path, 3), (await remote.FindReferencesAsync("A.M", 10, default))!.Single());
        Assert.Null(await remote.FindReferencesAsync("Nope.X", 10, default));
        var problems = await remote.GetProblemsAsync(default);
        Assert.Equal((DiagnosticSeverity.Warning, "CS0168", 2, 4), (problems[0].Severity, problems[0].Code, problems[0].Line, problems[0].Column));
        Assert.Equal((DiagnosticSeverity.Error, null, "broken"), (problems[1].Severity, problems[1].Code, problems[1].Message));
    }

    /// <summary>"Outer" with a chain of <paramref name="depth"/> - 1 nested symbols below it, built without recursion.</summary>
    private static DocumentSymbol[] Chain(int depth)
    {
        var range = new TextRange(new TextPosition(0, 0), new TextPosition(0, 10));
        IReadOnlyList<DocumentSymbol> children = Array.Empty<DocumentSymbol>();
        for (int level = depth; level > 1; level--) children = new[] { new DocumentSymbol($"Inner{level}", "", 5, range, range, children) };
        return new[] { new DocumentSymbol("Outer", "", 5, range, range, children) };
    }

    private static int Depth(IReadOnlyList<DocumentSymbol> symbols)
    {
        int depth = 0;
        for (var level = symbols; level.Count > 0; level = level[0].Children) depth++;
        return depth;
    }

    private static int Depth(JsonElement symbols)
    {
        int depth = 0;
        for (var level = symbols; level.ValueKind == JsonValueKind.Array && level.GetArrayLength() > 0; depth++)
        {
            level = level[0].TryGetProperty("children", out var children) ? children : default;
        }
        return depth;
    }

    [Fact]
    public void The_message_depth_follows_the_hosts_symbol_depth_limit() =>
        Assert.Equal(WonderBuild.Hands.Host.Core.SymbolDepth.DefaultMax, CommandRouter.MaxSymbolLevels);

    [Fact]
    public async Task A_100_level_outline_crosses_the_wire_and_reaches_the_map_whole()
    {
        // Each level is two JSON levels: past about 31, the default depth of 64 failed the answer, and the request timed out.
        var (_, session) = await ConnectAsync();
        string path = _editor.Write("src/deep.ts", "export class Outer {}\n");
        _editor.Symbols[path] = Chain(100);

        Assert.Equal(100, Depth((await session.Editor.GetDocumentSymbolsAsync(path, default))!));

        var map = await new SymbolMap(session.Editor, Locator, _ => { }).BuildAsync(50, null, null, default);
        // As the Hands router sends it to the app, and as the app's side reads it.
        string line = JsonSerializer.Serialize(map, CommandRouter.Json);
        using var read = JsonDocument.Parse(line, CommandRouter.Document);
        var outline = read.RootElement.GetProperty("outlines").EnumerateArray().Single(o => o.GetProperty("filePath").GetString() == path);
        Assert.Equal(100, Depth(outline.GetProperty("symbols")));
    }

    [Fact]
    public async Task A_tree_deeper_than_the_limit_crosses_cut_at_the_limit()
    {
        var (_, session) = await ConnectAsync();
        string path = _editor.Write("src/deeper.ts", "export class Outer {}\n");
        _editor.Symbols[path] = Chain(CommandRouter.MaxSymbolLevels + 50);

        Assert.Equal(CommandRouter.MaxSymbolLevels, Depth((await session.Editor.GetDocumentSymbolsAsync(path, default))!));
    }

    [Fact]
    public async Task A_quiet_change_pending_when_a_file_becomes_watched_never_follows_its_full_changes()
    {
        var (_, session) = await ConnectAsync(quietMs: 500);
        var remote = session.Editor;
        string path = _editor.Write("w.cs", "abc");
        _editor.Open(path, "abc", version: 1);
        var changes = new System.Collections.Concurrent.ConcurrentQueue<DocumentChange>();
        remote.DocumentChanged += changes.Enqueue;

        // Not watched yet: a quiet change is scheduled, half a second out.
        _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), "q");
        remote.WatchDocuments(new[] { path });
        await WaitUntilAsync(async () =>
        {
            _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), "_");
            await Task.Delay(30);
            return changes.Any(c => c.Edits.Count == 1);
        });
        await Task.Delay(800);

        // The tracker reads TextAfter() of every change past the armed version: an empty quiet one would read as "". One
        // sent before the file was watched (a slow machine) is no harm: only what follows the full changes counts.
        Assert.DoesNotContain(changes.SkipWhile(c => c.Edits.Count == 0), c => c.Edits.Count == 0);
    }

    [Fact]
    public async Task Watched_files_report_each_change_in_full_and_others_only_now_and_then()
    {
        var (_, session) = await ConnectAsync();
        var remote = session.Editor;
        string watched = _editor.Write("w.cs", "abc");
        string other = _editor.Write("o.cs", "xyz");
        _editor.Open(watched, "abc", version: 1);
        _editor.Open(other, "xyz", version: 1);
        var changes = new System.Collections.Concurrent.ConcurrentQueue<DocumentChange>();
        remote.DocumentChanged += changes.Enqueue;

        remote.WatchDocuments(new[] { watched });
        await WaitUntilAsync(async () =>
        {
            // The watch request is fire-and-forget: wait until an edit of the watched file arrives in full.
            _editor.UserEdit(watched, new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), "_");
            await Task.Delay(50);
            return changes.Any(c => c.FilePath == watched && c.Edits.Count == 1);
        });
        await WaitUntilAsync(() => Task.FromResult(changes.Any(c => c.FilePath == watched && c.Edits.Count == 1 && c.TextAfter() == _editor.TextOf(watched))));
        Assert.Equal("_", changes.Last(c => c.FilePath == watched && c.Edits.Count == 1).Edits.Single().Text);

        var editing = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) _editor.UserEdit(other, new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), "q");
        editing.Stop();
        await WaitUntilAsync(() => Task.FromResult(changes.Any(c => c.FilePath == other && c.VersionAfter == 6)));
        await Task.Delay(200);
        var quiet = changes.Where(c => c.FilePath == other).ToList();
        // One per quiet interval (50 ms): a single one, unless the machine stopped between the five edits.
        Assert.InRange(quiet.Count, 1, 1 + (int)(editing.ElapsedMilliseconds / 40));
        Assert.All(quiet, c => Assert.Empty(c.Edits));

        var saved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var problems = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        remote.DocumentSaved += (_, text) => saved.TrySetResult(text);
        remote.DocumentClosed += p => closed.TrySetResult(p);
        remote.ProblemsChanged += () => problems.TrySetResult();
        _editor.UserSave(watched);
        Assert.Equal(_editor.TextOf(watched), await saved.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        _editor.UserClose(other);
        Assert.Equal(other, await closed.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        _editor.RaiseProblemsChanged();
        await problems.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Focus_and_attach_reach_the_app_and_a_close_goes_through_its_user()
    {
        var (plugin, session) = await ConnectAsync();
        var attach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.AttachRequested += _ => attach.TrySetResult();

        // Nothing works with this editor yet: nothing is asked.
        Assert.Null(await plugin.CloseAppAsync(default));

        await using var brain = await HandsClient.ConnectAsync(session.HandsPipeName);
        await brain.CallAsync("host/getInfo");

        await plugin.AttachAsync();
        await attach.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await plugin.FocusAppAsync();
        await brain.WaitForNotificationAsync("window/focusBrain");

        var closing = plugin.CloseAppAsync(default);
        await brain.WaitForNotificationAsync("window/closeBrain");
        await brain.CallAsync("window/closeAnswer", new { closing = false });
        Assert.Equal(CloseOutcome.Cancelled, await closing.WaitAsync(TimeSpan.FromSeconds(30)));

        closing = plugin.CloseAppAsync(default);
        await brain.WaitForNotificationAsync("window/closeBrain");
        await brain.CallAsync("window/closeAnswer", new { closing = true });
        Assert.Equal(CloseOutcome.Closing, await closing.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task The_client_finds_the_app_on_its_pipe_and_a_command_while_connected_asks_for_it_again()
    {
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        using var client = new EditorPluginClient(pipe, _editor, Caps, retryInterval: TimeSpan.FromMilliseconds(100), profileRoot: PipeProfile(pipe, out string? pipeToken));
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });

        // No app: one attempt, then none.
        Assert.Null(await client.ConnectAsync(EditorProtocol.ReasonCommand, TimeSpan.Zero, default));

        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();
        var serving = ServeOneAsync(pipe, sessions, pipeToken);
        var connected = new TaskCompletionSource<EditorPluginConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Connected += c => connected.TrySetResult(c);
        client.Start();

        var connection = await connected.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Same(connection, client.Connection);
        var session = sessions.Single();
        _cleanup.Add(session.CloseAsync);
        Assert.Equal(EditorProtocol.ReasonStartup, session.Hello.Reason);

        var attach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.AttachRequested += _ => attach.TrySetResult();
        Assert.Same(connection, await client.ConnectAsync(EditorProtocol.ReasonCommand, TimeSpan.Zero, default));
        await attach.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // The app leaves: the client is disconnected.
        await session.CloseAsync();
        await WaitUntilAsync(() => Task.FromResult(client.Connection == null));
    }

    [Fact]
    public async Task Closing_the_folder_leaves_the_app_and_opening_one_connects_again_at_once()
    {
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        // A slow background loop: the reconnect below must come from the folder opening, not from the loop.
        using var client = new EditorPluginClient(pipe, _editor, Caps, retryInterval: TimeSpan.FromMinutes(5), profileRoot: PipeProfile(pipe, out string? pipeToken));
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });

        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();
        var serving = ServeOneAsync(pipe, sessions, pipeToken);
        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var first = sessions.Single();
        _cleanup.Add(first.CloseAsync);
        var firstEnded = EndedAsync(first);

        // The same folder again (a solution of the same folder reopened): nothing changes.
        Assert.False(await client.FollowWorkspaceAsync(default));
        Assert.NotNull(client.Connection);

        // The solution closes: the connection ends and nothing reconnects without a folder.
        _editor.NoFolder = true;
        Assert.False(await client.FollowWorkspaceAsync(default));
        Assert.Null(client.Connection);
        // Ended, not HasEnded: the test server below takes the pipe's one instance, which the session lets go last.
        await firstEnded.WaitAsync(TimeSpan.FromSeconds(30));
        // On purpose: the app hears the editor left, not that it was lost.
        Assert.Equal(EditorProtocol.LeavingFolderClosed, first.LeavingReason);
        Assert.False(await client.FollowWorkspaceAsync(default));

        // A folder opens: it connects now, reason startup, so the app decides whether to ask.
        _editor.NoFolder = false;
        var again = ServeOneAsync(pipe, sessions, pipeToken);
        Assert.True(await client.FollowWorkspaceAsync(default));
        await again.WaitAsync(TimeSpan.FromSeconds(30));
        var second = sessions.Last();
        _cleanup.Add(second.CloseAsync);
        Assert.NotSame(first, second);
        Assert.Equal(EditorProtocol.ReasonStartup, second.Hello.Reason);
        Assert.NotNull(client.Connection);
    }

    /// <summary>An editor whose folder can change (a solution of another folder opened).</summary>
    private sealed class SwitchingEditor : FakeEditorHost, IEditorHost
    {
        public string Folder { get; set; } = "";

        /// <summary>Awaited before each workspace answer (the call's number from 1): a test holds a hello there.</summary>
        public Func<int, Task>? BeforeAnswer { get; set; }

        public int Asked;

        async Task<EditorWorkspace> IEditorHost.GetWorkspaceAsync(CancellationToken cancellationToken)
        {
            int call = Interlocked.Increment(ref Asked);
            string folder = Folder;
            if (BeforeAnswer != null) await BeforeAnswer(call);
            return new EditorWorkspace(new[] { folder }, Path.GetFileName(folder));
        }
    }

    [Fact]
    public async Task Another_folder_opening_reconnects_with_the_new_folder()
    {
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        using var editor = new SwitchingEditor();
        editor.Folder = Path.Combine(editor.Root, "A");
        using var client = new EditorPluginClient(pipe, editor, Caps, retryInterval: TimeSpan.FromMinutes(5), profileRoot: PipeProfile(pipe, out string? pipeToken));
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });

        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();
        var serving = ServeAsync(pipe, sessions, 2, pipeToken);
        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await WaitUntilAsync(() => Task.FromResult(sessions.Count == 1));
        var first = sessions.Single();
        _cleanup.Add(first.CloseAsync);
        Assert.Equal(editor.Folder, first.Hello.Workspace.Roots.Single());

        editor.Folder = Path.Combine(editor.Root, "B");
        Assert.True(await client.FollowWorkspaceAsync(default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var second = sessions.Last();
        _cleanup.Add(second.CloseAsync);

        Assert.NotSame(first, second);
        Assert.Equal(editor.Folder, second.Hello.Workspace.Roots.Single());
        Assert.Equal(EditorProtocol.ReasonStartup, second.Hello.Reason);
        await WaitUntilAsync(() => Task.FromResult(first.HasEnded));
        Assert.Equal(EditorProtocol.LeavingFolderClosed, first.LeavingReason);
        Assert.Equal(editor.Folder, client.Connection!.AnnouncedWorkspace!.Roots.Single());
    }

    [Fact]
    public async Task Closing_the_editor_says_it_is_leaving_and_a_dropped_connection_says_nothing()
    {
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();
        string profile = PipeProfile(pipe, out string? pipeToken);

        // The editor closes (Visual Studio's package Close): editor/leaving windowClosing, then the connection ends.
        var closing = new EditorPluginClient(pipe, _editor, Caps, retryInterval: TimeSpan.FromMinutes(5), profileRoot: profile);
        _cleanup.Add(() => { closing.Dispose(); return Task.CompletedTask; });
        var serving = ServeOneAsync(pipe, sessions, pipeToken);
        Assert.NotNull(await closing.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var first = sessions.Single();
        _cleanup.Add(first.CloseAsync);
        var firstEnded = EndedAsync(first);
        await closing.LeaveAsync(EditorProtocol.LeavingWindowClosing);
        Assert.Null(closing.Connection);
        // Ended, not HasEnded: the test server below takes the pipe's one instance, which the session lets go last.
        await firstEnded.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(EditorProtocol.LeavingWindowClosing, first.LeavingReason);

        // A connection that just drops (a crash, or a client disposed without leaving) says nothing: the app sees a loss.
        var dropping = new EditorPluginClient(pipe, _editor, Caps, retryInterval: TimeSpan.FromMinutes(5), profileRoot: profile);
        _cleanup.Add(() => { dropping.Dispose(); return Task.CompletedTask; });
        serving = ServeOneAsync(pipe, sessions, pipeToken);
        Assert.NotNull(await dropping.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var second = sessions.Last();
        _cleanup.Add(second.CloseAsync);
        dropping.Dispose();
        await WaitUntilAsync(() => Task.FromResult(second.HasEnded));
        Assert.Null(second.LeavingReason);
    }

    [Fact]
    public async Task A_folder_change_during_a_hello_of_the_old_folder_reconnects_with_the_new_one()
    {
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        using var editor = new SwitchingEditor();
        string a = Path.Combine(editor.Root, "A"), b = Path.Combine(editor.Root, "B");
        editor.Folder = a;
        using var client = new EditorPluginClient(pipe, editor, Caps, retryInterval: TimeSpan.FromMinutes(5), profileRoot: PipeProfile(pipe, out string? pipeToken));
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });
        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();
        var serving = ServeAsync(pipe, sessions, 2, pipeToken);

        // The hello reads folder A; while its answer is held, the folder changes to B and the editor follows it. The
        // follow finds no connection yet, and waits for the one being made.
        Task<bool>? follow = null;
        editor.BeforeAnswer = async call =>
        {
            if (call != 1) return;
            editor.Folder = b;
            follow = Task.Run(() => client.FollowWorkspaceAsync(default));
            for (int i = 0; i < 3000 && Volatile.Read(ref editor.Asked) < 2; i++) await Task.Delay(10);
            await Task.Delay(100);
        };
        var made = await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default);
        Assert.NotNull(made);
        await WaitUntilAsync(() => Task.FromResult(sessions.Count >= 1));
        var first = sessions.First();
        _cleanup.Add(first.CloseAsync);
        Assert.Equal(a, first.Hello.Workspace.Roots.Single());

        Assert.NotNull(follow);
        Assert.True(await follow!.WaitAsync(TimeSpan.FromSeconds(30)));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var second = sessions.Last();
        _cleanup.Add(second.CloseAsync);

        Assert.Equal(b, second.Hello.Workspace.Roots.Single());
        Assert.Equal(b, client.Connection!.AnnouncedWorkspace!.Roots.Single());
    }

    [Fact]
    public async Task The_editors_settings_go_in_the_hello_and_reach_the_session()
    {
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        string solution = Path.Combine(_editor.Root, "App.sln");
        using var client = new EditorPluginClient(pipe, _editor, Caps, retryInterval: TimeSpan.FromMinutes(5), profileRoot: PipeProfile(pipe, out string? pipeToken))
        {
            Settings = _ => Task.FromResult<IReadOnlyDictionary<string, object?>?>(new Dictionary<string, object?> { ["defaultSolution"] = solution }),
        };
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });
        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();
        var serving = ServeOneAsync(pipe, sessions, pipeToken);

        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var session = sessions.Single();
        _cleanup.Add(session.CloseAsync);

        Assert.Equal(solution, session.Hello.DefaultSolution);
    }

    [Fact]
    public async Task Settings_that_fail_to_read_leave_the_hello_without_them()
    {
        var (editorSide, appSide) = await LoopbackAsync();
        var plugin = EditorPluginConnection.Start(editorSide, _editor, Caps, EditorProtocol.ReasonStartup,
            settings: _ => throw new InvalidOperationException("no solution service"));
        _cleanup.Add(() => { plugin.Dispose(); return Task.CompletedTask; });
        var session = await EditorSession.StartAsync(appSide, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
            pipeName: TestPipeNames.New("WonderBuildBridge-test"));
        _cleanup.Add(session.CloseAsync);

        Assert.Empty(session.Hello.Settings);
        Assert.Null(session.Hello.DefaultSolution);
    }

    [Fact]
    public async Task A_peer_with_a_router_answers_requests_and_one_without_refuses_them()
    {
        var (a, b) = await LoopbackAsync();
        var router = new CommandRouter().Register("x/echo", p => p.RequireString("text") + "!");
        using var answering = new JsonRpcPeer(a, requests: router);
        using var asking = new JsonRpcPeer(b);
        answering.Start();
        asking.Start();

        Assert.Equal("hi!", (await asking.RequestAsync("x/echo", new { text = "hi" }, TimeSpan.FromSeconds(30), default)).GetString());
        var missing = await Assert.ThrowsAsync<RpcException>(() => asking.RequestAsync("x/none", null, TimeSpan.FromSeconds(30), default));
        Assert.Equal(RpcException.MethodNotFound, missing.Code);
        var bad = await Assert.ThrowsAsync<RpcException>(() => asking.RequestAsync("x/echo", new { }, TimeSpan.FromSeconds(30), default));
        Assert.Equal(RpcException.InvalidParams, bad.Code);
        var refused = await Assert.ThrowsAsync<RpcException>(() => answering.RequestAsync("x/echo", new { text = "hi" }, TimeSpan.FromSeconds(30), default));
        Assert.Equal(RpcException.MethodNotFound, refused.Code);
    }

    [Fact]
    public async Task With_a_pipe_token_only_the_hello_that_carries_it_is_answered()
    {
        string token = new('d', 64);

        // The app's hello with the token: a session.
        var (plugin, session) = await ConnectWithTokensAsync(token, token);
        Assert.NotNull(plugin.App);
        Assert.NotNull(session);

        // Another token, or none: the connection closes unanswered, and Ready says why.
        foreach (string? sent in new[] { new string('e', 64), null })
        {
            var (editorSide, appSide) = await LoopbackAsync();
            var refused = EditorPluginConnection.Start(editorSide, _editor, Caps, EditorProtocol.ReasonStartup, pipeToken: token);
            _cleanup.Add(() => { refused.Dispose(); return Task.CompletedTask; });
            await Assert.ThrowsAnyAsync<IOException>(() => EditorSession.StartAsync(appSide, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
                pipeName: TestPipeNames.New("WonderBuildBridge-test"), pipeToken: sent));
            var why = await Assert.ThrowsAsync<EditorPipeTokenException>(() => refused.Ready.WaitAsync(TimeSpan.FromSeconds(30)));
            // No token at all is an app older than the plugin: its user hears so (EditorPluginClient.AppTooOld).
            Assert.Equal(sent == null, why.AppTooOld);
            Assert.False(refused.IsOpen);
        }

        // A request before the hello, even one the editor does not offer: closed, nothing answered (no -32601 either).
        foreach (string method in new[] { EditorProtocol.GetWorkspace, "x/none" })
        {
            var (side, app) = await LoopbackAsync();
            var early = EditorPluginConnection.Start(side, _editor, Caps, EditorProtocol.ReasonStartup, pipeToken: token);
            _cleanup.Add(() => { early.Dispose(); return Task.CompletedTask; });
            using var asking = new JsonRpcPeer(app);
            asking.Start();
            var error = await Record.ExceptionAsync(() => asking.RequestAsync(method, new { }, TimeSpan.FromSeconds(30), default));
            Assert.IsAssignableFrom<IOException>(error);
            await Assert.ThrowsAsync<EditorPipeTokenException>(() => early.Ready.WaitAsync(TimeSpan.FromSeconds(30)));
        }

        // A notification, a response or a line that is not JSON first, then the right hello: closed, the hello unanswered.
        foreach (string first in new[] { "{\"jsonrpc\":\"2.0\",\"method\":\"editor/attach\",\"params\":{}}", "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":true}", "not json" })
        {
            var (side, app) = await LoopbackAsync();
            var early = EditorPluginConnection.Start(side, _editor, Caps, EditorProtocol.ReasonStartup, pipeToken: token);
            _cleanup.Add(() => { early.Dispose(); return Task.CompletedTask; });
            string hello = $"{{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"{EditorProtocol.Hello}\",\"params\":{{\"appVersion\":\"1.0.3\",\"protocolVersion\":1,\"appPid\":1,\"pipeToken\":\"{token}\"}}}}";
            byte[] lines = Encoding.UTF8.GetBytes(first + "\n" + hello + "\n");
            await app.WriteAsync(lines);
            await app.FlushAsync();
            await Assert.ThrowsAsync<EditorPipeTokenException>(() => early.Ready.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal(0, await app.ReadAsync(new byte[256]).AsTask().WaitAsync(TimeSpan.FromSeconds(30)));
        }
    }

    [Fact]
    public async Task A_peer_with_a_gate_handles_nothing_before_it_admits_a_line_and_reads_only_short_lines_until_then()
    {
        // Refused: neither that line nor the one after it is handled, and the peer closes.
        var (a, b) = await LoopbackAsync();
        var handled = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var router = new CommandRouter().Register("x/echo", p => { handled.Enqueue("echo"); return "ok"; });
        using var gated = new JsonRpcPeer(a, requests: router) { Admit = m => m is { } e && e.TryGetProperty("method", out var n) && n.GetString() == "x/open" };
        gated.Notified += (method, _) => handled.Enqueue(method);
        gated.Start();
        await b.WriteAsync(Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"method\":\"x/early\"}\n{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"x/echo\"}\n"));
        await b.FlushAsync();
        Assert.Equal(0, await b.ReadAsync(new byte[64]).AsTask().WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(gated.IsOpen);
        Assert.Empty(handled);

        // Admitted: that line and the rest are handled as usual, long lines too.
        var (c, d) = await LoopbackAsync();
        using var open = new JsonRpcPeer(c, requests: router) { Admit = m => m is { } e && e.TryGetProperty("method", out var n) && n.GetString() == "x/open" };
        open.Notified += (method, _) => handled.Enqueue(method);
        open.Start();
        using var asking = new JsonRpcPeer(d);
        asking.Start();
        await asking.NotifyAsync("x/open", new { });
        Assert.Equal("ok", (await asking.RequestAsync("x/echo", new { pad = new string('p', 10_000) }, TimeSpan.FromSeconds(30), default)).GetString());
        Assert.Equal(new[] { "x/open", "echo" }, handled);

        // Before admission a line past PreAdmissionMaxLineLength closes the connection.
        var (e2, f) = await LoopbackAsync();
        using var capped = new JsonRpcPeer(e2) { Admit = _ => true };
        capped.Start();
        await f.WriteAsync(Encoding.UTF8.GetBytes(new string('x', JsonRpcPeer.PreAdmissionMaxLineLength + 10)));
        await f.FlushAsync();
        await WaitUntilAsync(() => Task.FromResult(!capped.IsOpen));
    }

    private async Task<(EditorPluginConnection Plugin, EditorSession Session)> ConnectWithTokensAsync(string expected, string sent)
    {
        var (editorSide, appSide) = await LoopbackAsync();
        var plugin = EditorPluginConnection.Start(editorSide, _editor, Caps, EditorProtocol.ReasonStartup, pipeToken: expected);
        _cleanup.Add(() => { plugin.Dispose(); return Task.CompletedTask; });
        var session = await EditorSession.StartAsync(appSide, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
            pipeName: TestPipeNames.New("WonderBuildBridge-test"), pipeToken: sent);
        _cleanup.Add(session.CloseAsync);
        await plugin.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        return (plugin, session);
    }

    [Fact]
    public async Task On_Windows_the_client_checks_the_pipe_token_file_of_its_profile_on_each_connection()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        string profile = Directory.CreateTempSubdirectory("cp-pipe-token-").FullName;
        _cleanup.Add(() => { TestFolders.Delete(profile); return Task.CompletedTask; });
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        // A refusal is told at its second attempt here (TokenRefusalGrace: the next test).
        using var client = new EditorPluginClient(pipe, _editor, Caps, log.Enqueue, retryInterval: TimeSpan.FromMinutes(5), profileRoot: profile)
        {
            TokenRefusalGrace = TimeSpan.Zero,
        };
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });
        var told = new System.Collections.Concurrent.ConcurrentQueue<string>();
        client.AppTooOld += told.Enqueue;
        Assert.Equal(Path.Combine(profile, "Contrepoint", "pipe", pipe + ".token"), client.PipeTokenFile);
        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();

        // The file holds another token than the hello's (another user's program on the pipe): refused, logged once.
        string token = WriteToken(client.PipeTokenFile!);
        for (int i = 0; i < 2; i++)
        {
            var refused = ServeOneAsync(pipe, sessions, pipeToken: new string('f', 64));
            Assert.Null(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.Zero, default));
            await Assert.ThrowsAnyAsync<IOException>(() => refused.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        Assert.Single(log, line => line.Contains("Not connecting to the pipe", StringComparison.Ordinal));
        // Another token is no old app: the user is not told to update.
        Assert.Empty(told);

        // The app's own token: connected.
        var serving = ServeOneAsync(pipe, sessions, pipeToken: token);
        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        var first = sessions.Single();
        await first.CloseAsync();
        await WaitUntilAsync(() => Task.FromResult(client.Connection == null));

        // A new token (the app started again): read again for the next connection.
        string next = WriteToken(client.PipeTokenFile!);
        Assert.NotEqual(token, next);
        serving = ServeOneAsync(pipe, sessions, pipeToken: next);
        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        _cleanup.Add(sessions.Last().CloseAsync);
        await sessions.Last().CloseAsync();
        await WaitUntilAsync(() => Task.FromResult(client.Connection == null));

        // No file (an app older than the plugin, or none started for this profile): not answered, the user told once
        // however often it is tried, and the pipe tried again until the app writes its token.
        File.Delete(client.PipeTokenFile!);
        for (int i = 0; i < 2; i++)
        {
            var unanswered = ServeOneAsync(pipe, sessions);
            Assert.Null(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.Zero, default));
            await Assert.ThrowsAnyAsync<IOException>(() => unanswered.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        Assert.Equal(new[] { EditorPipeToken.UpdateOrRestartMessage }, told);
        Assert.Single(log, line => line.Contains("there is no token file", StringComparison.Ordinal));

        string written = WriteToken(client.PipeTokenFile!);
        serving = ServeOneAsync(pipe, sessions, pipeToken: written);
        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        _cleanup.Add(sessions.Last().CloseAsync);
        Assert.Single(told);
    }

    [Fact]
    public async Task On_Windows_a_refusal_for_the_token_is_quiet_until_attempts_meet_it_for_the_grace_time()
    {
        if (!OperatingSystem.IsWindows()) return;
        string pipe = TestPipeNames.New("ContrepointEditor-test");
        string profile = Directory.CreateTempSubdirectory("cp-pipe-grace-").FullName;
        _cleanup.Add(() => { TestFolders.Delete(profile); return Task.CompletedTask; });
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var client = new EditorPluginClient(pipe, _editor, Caps, log.Enqueue, retryInterval: TimeSpan.FromMinutes(5), profileRoot: profile)
        {
            TokenRefusalGrace = TimeSpan.FromHours(1), // these attempts are within it, however slow the machine
        };
        _cleanup.Add(() => { client.Dispose(); return Task.CompletedTask; });
        var told = new System.Collections.Concurrent.ConcurrentQueue<string>();
        client.AppTooOld += told.Enqueue;
        var sessions = new System.Collections.Concurrent.ConcurrentQueue<EditorSession>();

        async Task RefusedAsync(string? pipeToken)
        {
            var unanswered = ServeOneAsync(pipe, sessions, pipeToken);
            Assert.Null(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.Zero, default));
            await Assert.ThrowsAnyAsync<IOException>(() => unanswered.WaitAsync(TimeSpan.FromSeconds(30)));
        }

        // Connected while the app was still writing its token: no file, then the old token, then the app's own.
        await RefusedAsync(null);
        await RefusedAsync(null);
        WriteToken(client.PipeTokenFile!);
        string token = new('9', 64);
        await RefusedAsync(token);
        File.WriteAllText(client.PipeTokenFile!, token);
        var serving = ServeOneAsync(pipe, sessions, pipeToken: token);
        Assert.NotNull(await client.ConnectAsync(EditorProtocol.ReasonStartup, TimeSpan.FromSeconds(30), default));
        await serving.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(told);
        Assert.DoesNotContain(log, line => line.Contains("Not answering", StringComparison.Ordinal) || line.Contains("Not connecting", StringComparison.Ordinal));
        await sessions.Last().CloseAsync();
        await WaitUntilAsync(() => Task.FromResult(client.Connection == null));

        // No file however long it is tried: told once an attempt meets it again after the grace time.
        File.Delete(client.PipeTokenFile!);
        await RefusedAsync(null);
        Assert.Empty(told);
        client.TokenRefusalGrace = TimeSpan.FromMilliseconds(300);
        await Task.Delay(350);
        await RefusedAsync(null);
        Assert.Equal(new[] { EditorPipeToken.UpdateOrRestartMessage }, told);
        Assert.Single(log, line => line.Contains("there is no token file", StringComparison.Ordinal));
    }

    [Fact]
    public async Task On_Windows_the_pipe_token_file_and_its_folder_are_the_users_alone_and_no_tmp_file_stays()
    {
        if (!OperatingSystem.IsWindows()) return;
        await CheckPipeTokenFileAsync();
    }

    /// <summary>
    /// Writes a token as the app does, which tries again until it can: on a CI runner something else (an antivirus scan,
    /// say) held the file past the write's own second of retries (Windows, 2026-12-19 and 2026-12-31). The limit only ends a hang.
    /// </summary>
    private static string WriteToken(string file)
    {
        var trying = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return EditorPipeToken.Write(file); }
            catch (IOException) when (trying.Elapsed < TimeSpan.FromSeconds(30)) { Thread.Sleep(200); }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task CheckPipeTokenFileAsync()
    {
        string profile = Directory.CreateTempSubdirectory("cp-pipe-token-acl-").FullName;
        try
        {
            string file = EditorPipeToken.FileFor(profile, "X.editor");
            string folder = Path.GetDirectoryName(file)!;
            string first = WriteToken(file);
            string second = WriteToken(file);
            Assert.NotEqual(first, second);
            Assert.Equal(second, EditorPipeToken.Read(file));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

            var allowed = new HashSet<string> { System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value, "S-1-5-18", "S-1-5-32-544" };
            foreach (System.Security.AccessControl.FileSystemSecurity security in new System.Security.AccessControl.FileSystemSecurity[]
                     { new FileInfo(file).GetAccessControl(), new DirectoryInfo(folder).GetAccessControl() })
            {
                Assert.True(security.AreAccessRulesProtected);
                var sids = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                    .Cast<System.Security.AccessControl.FileSystemAccessRule>().Select(r => r.IdentityReference.Value).ToHashSet();
                Assert.Subset(allowed, sids);
            }

            // A reader that does not share delete (Neovim's io.open) holds the rename up only while it reads.
            using (var reading = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var writing = Task.Run(() => WriteToken(file));
                await Task.Delay(200);
                reading.Dispose();
                Assert.Equal(await writing, EditorPipeToken.Read(file));
            }
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        }
        finally
        {
            TestFolders.Delete(profile);
        }
    }

    [Fact]
    public void The_pipe_token_file_lives_in_the_profiles_app_folder_and_compares_exactly()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "Contrepoint", "pipe", "ContrepointEditor.token"), EditorPipeToken.FileFor(null, "ContrepointEditor"));
        string root = Path.Combine(Path.GetTempPath(), "profile");
        Assert.Equal(Path.Combine(root, "Contrepoint", "pipe", "X.editor.token"), EditorPipeToken.FileFor(root, "X.editor"));

        Assert.True(EditorPipeToken.Matches("abc", "abc"));
        Assert.False(EditorPipeToken.Matches("abc", "abd"));
        Assert.False(EditorPipeToken.Matches("abc", "abcd"));
        Assert.False(EditorPipeToken.Matches("abc", "ab"));
        Assert.False(EditorPipeToken.Matches("abc", null));
        Assert.False(EditorPipeToken.Matches("", ""));
    }

    private static async Task ServeOneAsync(string pipe, System.Collections.Concurrent.ConcurrentQueue<EditorSession> sessions, string? pipeToken = null)
    {
        var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync();
        sessions.Enqueue(await EditorSession.StartAsync(server, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
            pipeName: TestPipeNames.New("WonderBuildBridge-test"), pipeToken: pipeToken));
    }

    /// <summary>
    /// Completes once <paramref name="session"/> has ended and let its pipe instance go (<see cref="EditorSession.Ended"/>).
    /// <see cref="EditorSession.HasEnded"/> turns true as the session starts ending, before its pipe stream is
    /// disposed: a <see cref="ServeOneAsync"/> for the same pipe made then finds its one instance busy, and the next
    /// connect fails (macOS CI, 2026-12-19). Call it before the session can end.
    /// </summary>
    private static Task EndedAsync(EditorSession session)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Ended += _ => ended.TrySetResult();
        return ended.Task;
    }

    /// <summary>Serves <paramref name="count"/> connections; the next pipe instance waits before a session starts, so a reconnect always finds one.</summary>
    /// <summary>
    /// A profile of its own for a test's client, with the pipe's token file the app writes (Windows): without one a
    /// client answers nothing. The token goes in the test server's hello.
    /// </summary>
    private string PipeProfile(string pipe, out string? token)
    {
        string profile = Directory.CreateTempSubdirectory("cp-pipe-profile-").FullName;
        _cleanup.Add(() => { try { Directory.Delete(profile, recursive: true); } catch (IOException) { } return Task.CompletedTask; });
        token = OperatingSystem.IsWindows() ? WriteToken(EditorPipeToken.FileFor(profile, pipe)) : null;
        return profile;
    }

    private static async Task ServeAsync(string pipe, System.Collections.Concurrent.ConcurrentQueue<EditorSession> sessions, int count, string? pipeToken = null)
    {
        NamedPipeServerStream Listen() => new(pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var next = Listen();
        for (int i = 0; i < count; i++)
        {
            await next.WaitForConnectionAsync();
            var connected = next;
            if (i + 1 < count) next = Listen();
            sessions.Enqueue(await EditorSession.StartAsync(connected, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
                pipeName: TestPipeNames.New("WonderBuildBridge-test"), pipeToken: pipeToken));
        }
    }

    private static async Task<(Stream, Stream)> LoopbackAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = listener.AcceptTcpClientAsync();
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var server = await accept;
        listener.Stop();
        return (server.GetStream(), client.GetStream());
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("The condition was not met in time.");
    }
}
