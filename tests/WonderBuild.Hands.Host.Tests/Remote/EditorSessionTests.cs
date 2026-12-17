using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editing;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Remote;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests.Remote;

/// <summary>
/// The in-app host over the wire (editor-hosts-plan.md, J1): <see cref="RemoteEditorHost"/> and <see cref="EditorSession"/>
/// against <see cref="FakePlugin"/>, which answers from the fake editor the other host tests use.
/// </summary>
public sealed class EditorSessionTests : IAsyncDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly EditorAppInfo App = new("1.0.2", Environment.ProcessId);

    private readonly FakeEditorHost _editor = new();
    private readonly List<IAsyncDisposable> _cleanup = new();

    /// <summary>What the session logged.</summary>
    private readonly List<string> Log = new();

    public async ValueTask DisposeAsync()
    {
        for (int i = _cleanup.Count - 1; i >= 0; i--) await _cleanup[i].DisposeAsync();
        _editor.Dispose();
    }

    private async Task<(FakePlugin Plugin, RemoteEditorHost Remote, JsonRpcPeer Peer)> RemoteAsync()
    {
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor);
        _cleanup.Add(plugin);
        var peer = new JsonRpcPeer(appSide);
        var remote = new RemoteEditorHost(peer, new EditorIdentity("neovim", "Neovim", "0.11.6", "0.1.0", 0), EditorPathMapper.Native, canReveal: true);
        peer.Start();
        _cleanup.Add(new DisposeAction(peer.Dispose));
        return (plugin, remote, peer);
    }

    private async Task<(FakePlugin Plugin, EditorSession Session)> SessionAsync(string? token = null, string reason = EditorProtocol.ReasonStartup)
    {
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor, token, reason: reason);
        _cleanup.Add(plugin);
        var session = await EditorSession.StartAsync(appSide, EditorPathMapper.Native, token, App, Locator, line => { lock (Log) Log.Add(line); }, CancellationToken.None,
            pipeName: "WonderBuildBridge-test-" + Guid.NewGuid().ToString("N"));
        _cleanup.Add(new DisposeAsyncAction(session.CloseAsync));
        return (plugin, session);
    }

    [Fact]
    public async Task Buffers_edits_and_saves_cross_the_wire()
    {
        var (_, remote, _) = await RemoteAsync();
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
        Assert.True(await remote.SaveDocumentAsync(path, 8, default));
        Assert.Empty(await remote.GetDirtyFilesAsync(default));

        await remote.SelectAsync(path, range, default);
        Assert.Equal((path, range), _editor.Selections.Single());
        await remote.SetHighlightAsync(path, range, HighlightKind.Delete, default);
        Assert.Equal((path, range, HighlightKind.Delete), _editor.Highlight);
        await remote.SetClipboardTextAsync("paste me", default);
        Assert.Equal("paste me", _editor.Clipboard);
    }

    [Fact]
    public async Task Language_results_and_a_missing_method_read_as_not_offered()
    {
        var (_, remote, _) = await RemoteAsync();
        string path = _editor.Write("a.cs", "class A { void M() {} }");
        var whole = new TextRange(new TextPosition(0, 0), new TextPosition(0, 23));
        var name = new TextRange(new TextPosition(0, 6), new TextPosition(0, 7));
        _editor.Symbols[path] = new[] { new DocumentSymbol("A", "", 4, whole, name, new[] { new DocumentSymbol("M()", "", 5, whole, name, Array.Empty<DocumentSymbol>()) }) };
        _editor.References["A.M"] = new() { new ReferenceSite(path, 3) };
        _editor.ProblemList.Add(new EditorDiagnostic(path, 2, 4, DiagnosticSeverity.Warning, "CS0168", "unused"));

        var symbols = (await remote.GetDocumentSymbolsAsync(path, default))!;
        Assert.Equal("M()", symbols.Single().Children.Single().Name);
        Assert.Equal(name, symbols[0].SelectionRange);
        Assert.Equal(new ReferenceSite(path, 3), (await remote.FindReferencesAsync("A.M", 10, default))!.Single());
        var problem = (await remote.GetProblemsAsync(default)).Single();
        Assert.Equal((DiagnosticSeverity.Warning, "CS0168", 2, 4), (problem.Severity, problem.Code, problem.Line, problem.Column));
        Assert.Null(await remote.GetDocumentSymbolsAsync(_editor.PathOf("other.cs"), default));
    }

    [Fact]
    public async Task Editor_events_arrive_as_host_events()
    {
        var (_, remote, _) = await RemoteAsync();
        string path = _editor.Write("a.cs", "x");
        _editor.Open(path, "abc", version: 1);
        var changed = new TaskCompletionSource<DocumentChange>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        remote.DocumentChanged += c => changed.TrySetResult(c);
        remote.DocumentSaved += (p, text) => saved.TrySetResult(text);
        remote.DocumentClosed += p => closed.TrySetResult(p);

        _editor.UserEdit(path, new TextRange(new TextPosition(0, 1), new TextPosition(0, 2)), "Z");
        var change = await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((path, 2, "aZc"), (change.FilePath, change.VersionAfter, change.TextAfter()));
        Assert.Equal(new TextPosition(0, 1), change.Edits.Single().Range.Start);

        _editor.UserSave(path);
        Assert.Equal("aZc", await saved.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        _editor.UserClose(path);
        Assert.Equal(path, await closed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Arming_a_change_tells_the_plugin_to_watch_its_file_and_disarming_to_stop()
    {
        var (plugin, remote, _) = await RemoteAsync();
        string path = _editor.Write("a.cs", "class A {}");
        using var tracker = new MutationTracker(remote, Locator, (_, _) => { }, _ => { });

        tracker.Arm(new ArmedChange("m1", path, MutationTraits.Of("ReplaceSymbol"), "class B {}", null, null, null, 1));
        Assert.Equal(new[] { path }, await NextWatchAsync(plugin));
        tracker.Disarm("m1");
        Assert.Empty(await NextWatchAsync(plugin));
    }

    [Fact]
    public async Task A_session_serves_the_Hands_protocol_on_its_own_pipe()
    {
        string path = _editor.Write("src/a.cs", "class A {}\n");
        _editor.Open(path, "class A {}\n", version: 3, dirty: false);
        var (plugin, session) = await SessionAsync();

        Assert.Equal(("neovim", EditorProtocol.ReasonStartup, "[Contrepoint:fake]"), (session.Hello.Identity.HostKind, session.Hello.Reason, session.Hello.TitleMarker));
        Assert.False(session.Hello.Capabilities.WindowReload);
        Assert.Equal(4321, session.Hello.Identity.Pid);

        await using var brain = await HandsClient.ConnectAsync(session.HandsPipeName);
        var info = await brain.CallAsync("host/getInfo");
        Assert.Equal("neovim", info.GetProperty("hostKind").GetString());
        Assert.Equal("0.1.0", info.GetProperty("handsVersion").GetString());
        Assert.Equal(_editor.Root, info.GetProperty("workspaceRoots")[0].GetString());
        Assert.True(info.GetProperty("capabilities").GetProperty("decorations").GetBoolean());
        var keys = info.GetProperty("keys");
        Assert.Equal(("p", ":w"), (keys.GetProperty("paste").GetString(), keys.GetProperty("save").GetString()));
        Assert.False(keys.TryGetProperty("delete", out _));

        var file = await brain.CallAsync("workspace/readFile", new { filePath = path });
        Assert.Contains("class A", file.GetProperty("content").GetString());

        Assert.True((await brain.CallAsync("editor/reveal", new { deadlineMs = 500 })).GetBoolean());
        Assert.Equal(1, plugin.Reveals);

        plugin.Notify(EditorProtocol.FocusBrain);
        await brain.WaitForNotificationAsync("window/focusBrain");
        _editor.RaiseActiveChanged(path, 3);
        var active = await brain.WaitForNotificationAsync("workspace/activeFileChanged");
        Assert.Equal(path, active.GetProperty("filePath").GetString());
    }

    [Theory]
    [InlineData("\"p\"")]
    [InlineData("[\"p\"]")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("{\"paste\":1,\"save\":[],\"delete\":\"   \"}")]
    [InlineData("{\"paste\":\"this is far too long for a key\"}")]
    [InlineData("{\"paste\":\"p\\nq\"}")]
    public void Keys_of_the_wrong_kind_are_left_out_without_failing_the_hello(string keysJson)
    {
        using var hello = JsonDocument.Parse("{\"hostKind\":\"neovim\",\"keys\":" + keysJson + "}");

        var read = EditorSession.ReadHello(hello.RootElement, EditorPathMapper.Native);

        Assert.Equal("neovim", read.Identity.HostKind);
        Assert.Null(read.Keys);
    }

    [Fact]
    public void Good_keys_are_kept_and_a_bad_one_beside_them_is_dropped()
    {
        using var hello = JsonDocument.Parse("""{"hostKind":"neovim","keys":{"paste":" p ","save":":w","delete":7}}""");

        var read = EditorSession.ReadHello(hello.RootElement, EditorPathMapper.Native);

        Assert.Equal(new EditorKeys("p", ":w", null), read.Keys);
    }

    [Fact]
    public async Task A_plugin_that_leaves_ends_the_session_and_the_app_is_told()
    {
        var (plugin, session) = await SessionAsync();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Ended += _ => ended.TrySetResult();
        await using var brain = await HandsClient.ConnectAsync(session.HandsPipeName);
        await brain.CallAsync("host/getInfo");

        // The Hands pipe has no buffer: the notification arrives while the app reads, as the app always does.
        var detaching = brain.WaitForNotificationAsync("window/hostDetaching");
        await plugin.DisposeAsync();
        await detaching.WaitAsync(TimeSpan.FromSeconds(5));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_token_goes_first_and_an_attach_command_is_raised()
    {
        var (plugin, session) = await SessionAsync(token: new string('f', 32), reason: EditorProtocol.ReasonCommand);
        Assert.Equal(EditorProtocol.Auth, plugin.Methods.First());
        Assert.False(plugin.AuthFailed);
        Assert.Equal(EditorProtocol.ReasonCommand, session.Hello.Reason);

        var attach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.AttachRequested += _ => attach.TrySetResult();
        plugin.Notify(EditorProtocol.Attach, new System.Text.Json.Nodes.JsonObject { ["reason"] = "command" });
        await attach.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_wrong_token_fails_the_handshake()
    {
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor, token: new string('a', 32));
        _cleanup.Add(plugin);
        await Assert.ThrowsAnyAsync<IOException>(() => EditorSession.StartAsync(appSide, EditorPathMapper.Native, new string('b', 32), App, Locator, null, CancellationToken.None));
        Assert.True(plugin.AuthFailed);
    }

    [Fact]
    public async Task A_WSL_session_maps_paths_both_ways_and_hides_the_Linux_pid()
    {
        // The app runs on Windows when the plugin is in WSL; elsewhere the temp folder is already a Linux path.
        if (!OperatingSystem.IsWindows()) return;
        var mapper = EditorPathMapper.Wsl("Ubuntu");
        string winPath = _editor.Write("a.cs", "class A {}");
        _editor.Open(winPath, "class A {}", version: 2, dirty: false);
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor, toPlugin: mapper.ToEditor, fromPlugin: mapper.ToApp);
        _cleanup.Add(plugin);
        var session = await EditorSession.StartAsync(appSide, mapper, null, App, Locator, null, CancellationToken.None,
            pipeName: "WonderBuildBridge-test-" + Guid.NewGuid().ToString("N"));
        _cleanup.Add(new DisposeAsyncAction(session.CloseAsync));

        Assert.Equal(0, session.Hello.Identity.Pid);
        Assert.Equal(_editor.Root, session.Hello.Workspace.Roots.Single());
        var doc = await session.Editor.GetOpenDocumentAsync(winPath, default);
        Assert.Equal(winPath, doc!.FilePath);
        Assert.StartsWith("/mnt/", plugin.ToPlugin(winPath));
    }

    private static async Task<string[]> NextWatchAsync(FakePlugin plugin)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (plugin.WatchRequests.TryDequeue(out var paths)) return paths;
            await Task.Delay(20);
        }
        throw new TimeoutException("The plugin was not told which files to watch.");
    }

    private sealed class DisposeAsyncAction(Func<Task> dispose) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await dispose();
    }

    private sealed class DisposeAction(Action dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The app's side of a Hands pipe, minimal: requests in order, notifications kept.</summary>
    private sealed class HandsClient : IAsyncDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly StreamReader _reader;
        private readonly List<JsonElement> _notifications = new();
        private int _id;

        private HandsClient(NamedPipeClientStream pipe)
        {
            _pipe = pipe;
            _reader = new StreamReader(pipe, new UTF8Encoding(false));
        }

        public static async Task<HandsClient> ConnectAsync(string pipeName)
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000);
            return new HandsClient(pipe);
        }

        public async Task<JsonElement> CallAsync(string method, object? parameters = null)
        {
            string id = (++_id).ToString();
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }) + "\n");
            await _pipe.WriteAsync(bytes);
            await _pipe.FlushAsync();
            while (true)
            {
                var message = await ReadAsync();
                if (message.TryGetProperty("id", out var got) && got.GetString() == id)
                {
                    if (message.TryGetProperty("error", out var error)) throw new InvalidOperationException(error.GetProperty("message").GetString());
                    return message.GetProperty("result");
                }
            }
        }

        public async Task<JsonElement> WaitForNotificationAsync(string method)
        {
            while (true)
            {
                var seen = _notifications.FirstOrDefault(n => n.GetProperty("method").GetString() == method);
                if (seen.ValueKind == JsonValueKind.Object)
                {
                    _notifications.Remove(seen);
                    return seen.TryGetProperty("params", out var p) ? p : default;
                }
                await ReadAsync();
            }
        }

        private async Task<JsonElement> ReadAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string line = await _reader.ReadLineAsync(timeout.Token) ?? throw new IOException("The Hands pipe closed.");
            var message = JsonDocument.Parse(line).RootElement.Clone();
            if (!message.TryGetProperty("id", out _)) _notifications.Add(message);
            return message;
        }

        public ValueTask DisposeAsync()
        {
            _pipe.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
