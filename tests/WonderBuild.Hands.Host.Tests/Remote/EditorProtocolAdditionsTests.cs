using System.Text.Json;
using System.Text.Json.Nodes;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Remote;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Hands.Host.Tests.Remote;

/// <summary>
/// The optional additions to the editor protocol (docs/editor-protocol.md): hello settings and capabilities, window
/// activation, the save's <c>advance</c>, the armed change, several diffs in one view, choices, and symbol readiness.
/// Each is offered by the hello; a plugin that offers none is served as before.
/// </summary>
public sealed class EditorProtocolAdditionsTests : IAsyncDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly EditorAppInfo App = new("1.0.3", Environment.ProcessId);
    private static readonly SymbolReadinessTiming Quick = new(new[] { 1, 1 }, new[] { 1, 1, 1 }, ReadinessCapMs: 200, ReadinessPollMs: 1);

    private readonly FakeEditorHost _editor = new();
    private readonly List<Func<ValueTask>> _cleanup = new();

    public async ValueTask DisposeAsync()
    {
        for (int i = _cleanup.Count - 1; i >= 0; i--) await _cleanup[i]();
        _editor.Dispose();
    }

    private async Task<(FakePlugin Plugin, EditorSession Session)> SessionAsync(JsonObject? capabilities = null, JsonObject? settings = null)
    {
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor);
        plugin.ExtraCapabilities = capabilities;
        plugin.Settings = settings;
        _cleanup.Add(plugin.DisposeAsync);
        var session = await EditorSession.StartAsync(appSide, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
            pipeName: TestPipeNames.New("WonderBuildBridge-test"));
        _cleanup.Add(async () => await session.CloseAsync());
        return (plugin, session);
    }

    private static async Task<JsonElement> CallAsync(CommandRouter router, string method, object? parameters = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params = parameters });
        return JsonDocument.Parse((await router.AnswerAsync(line, CancellationToken.None))!).RootElement.Clone();
    }

    private static async Task<T> WithinAsync<T>(Func<T?> read) where T : class
    {
        for (int i = 0; i < 200; i++)
        {
            if (read() is { } value) return value;
            await Task.Delay(10);
        }
        throw new TimeoutException("Nothing arrived.");
    }

    // --- Hello ---

    [Fact]
    public void Hello_settings_and_capabilities_are_read_and_absent_ones_keep_the_defaults()
    {
        using var full = JsonDocument.Parse("""
            {"hostKind":"vscode","capabilities":{"windowActivation":true,"armedChange":true,"showDiffs":true,"choose":true,"openFolder":true,"closeDocument":true},
             "settings":{"defaultSolution":" app.sln ","advanceOnSave":false,"formatOnPasteLanguages":["csharp",3,"TypeScript"],"other":{"a":1}}}
            """);
        using var bare = JsonDocument.Parse("""{"hostKind":"neovim","settings":[1,2]}""");

        var read = EditorSession.ReadHello(full.RootElement, EditorPathMapper.Native);
        var plain = EditorSession.ReadHello(bare.RootElement, EditorPathMapper.Native);

        Assert.Equal(new EditorFeatures(WindowActivation: true, ArmedChange: true, ShowDiffs: true, Choose: true, OpenFolder: true, CloseDocument: true), read.Features);
        Assert.Equal(("app.sln", false), (read.DefaultSolution, read.AdvanceOnSave));
        Assert.True(read.FormatOnPasteLanguages.Contains("csharp") && read.FormatOnPasteLanguages.Contains("typescript"));
        Assert.Equal(2, read.FormatOnPasteLanguages.Count);
        Assert.Equal(1, read.Settings["other"].GetProperty("a").GetInt32());
        Assert.Equal(EditorFeatures.None, plain.Features);
        Assert.Empty(plain.Settings);
        Assert.Equal((null, true), (plain.DefaultSolution, plain.AdvanceOnSave));
        Assert.Empty(plain.FormatOnPasteLanguages);
    }

    // --- Window activation ---

    [Fact]
    public async Task Window_activation_goes_to_the_plugin_as_a_reveal_with_the_token()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["windowActivation"] = true });
        var router = new HandsCommands(session.Editor, Locator, session.Hello.Capabilities).CreateRouter();

        Assert.True((await CallAsync(router, WindowActivationCommands.SupportsMethod)).GetProperty("result").GetBoolean());
        Assert.True((await CallAsync(router, WindowActivationCommands.ActivateMethod, new { activationToken = "startup-id", deadlineMs = 2000 })).GetProperty("result").GetBoolean());
        Assert.True((await CallAsync(router, WindowActivationCommands.ActivateMethod)).GetProperty("result").GetBoolean());

        var reveals = plugin.RevealParams.ToArray();
        Assert.Equal(("startup-id", 2000), (reveals[0]["activationToken"]!.GetValue<string>(), reveals[0]["deadlineMs"]!.GetValue<int>()));
        Assert.Equal((null, WindowActivationCommands.DefaultDeadlineMs), (reveals[1]["activationToken"], reveals[1]["deadlineMs"]!.GetValue<int>()));
    }

    [Theory]
    [InlineData("""{"activationToken":"bad\nvalue"}""")]
    [InlineData("""{"activationToken":""}""")]
    [InlineData("""{"activationToken":7}""")]
    [InlineData("""{"deadlineMs":0}""")]
    [InlineData("""{"deadlineMs":60001}""")]
    public async Task A_bad_token_or_deadline_is_refused_as_a_bad_parameter(string parameters)
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["windowActivation"] = true });
        var router = new HandsCommands(session.Editor, Locator, session.Hello.Capabilities).CreateRouter();

        var answer = await CallAsync(router, WindowActivationCommands.ActivateMethod, JsonDocument.Parse(parameters).RootElement);

        Assert.Equal(RpcException.InvalidParams, answer.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Empty(plugin.RevealParams);
    }

    [Fact]
    public async Task Without_the_capability_the_window_is_not_activatable_and_nothing_is_sent()
    {
        var (plugin, session) = await SessionAsync();
        var router = new HandsCommands(session.Editor, Locator, session.Hello.Capabilities).CreateRouter();

        Assert.False((await CallAsync(router, WindowActivationCommands.SupportsMethod)).GetProperty("result").GetBoolean());
        Assert.False((await CallAsync(router, WindowActivationCommands.ActivateMethod, new { activationToken = "t" })).GetProperty("result").GetBoolean());
        Assert.Empty(plugin.RevealParams);
    }

    // --- Saves, the armed change, choices, diffs ---

    [Fact]
    public async Task A_save_says_whether_it_advances_and_whether_the_editor_made_it_by_itself()
    {
        var (plugin, session) = await SessionAsync();
        string path = _editor.Write("a.cs", "class A {}\n");
        var saves = new List<DocumentSave>();
        var plain = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int order = 0, detailedAt = 0, plainAt = 0;
        session.Editor.DocumentSavedWithDetails += save => { lock (saves) saves.Add(save); detailedAt = Interlocked.Increment(ref order); };
        session.Editor.DocumentSaved += (p, _) => { plainAt = Interlocked.Increment(ref order); if (saves.Count == 3) plain.TrySetResult(p); };

        plugin.Notify(EditorProtocol.DocumentSaved, new JsonObject { ["filePath"] = path, ["text"] = "class A {}\n", ["advance"] = true });
        plugin.Notify(EditorProtocol.DocumentSaved, new JsonObject { ["filePath"] = path, ["text"] = "class A {}\n" });
        plugin.Notify(EditorProtocol.DocumentSaved, new JsonObject { ["filePath"] = path, ["text"] = "class A {}\n", ["automatic"] = true });
        await plain.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(new[] { true, false, false }, saves.Select(s => s.Advance));
        Assert.Equal(new[] { false, false, true }, saves.Select(s => s.Automatic));
        Assert.Equal(new DocumentSave(path, "class A {}\n", true), saves[0]);
        Assert.True(detailedAt < plainAt);
    }

    [Fact]
    public async Task The_armed_change_goes_to_a_plugin_that_offers_it_and_null_clears_it()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["armedChange"] = true });
        string path = _editor.PathOf("a.cs");
        var range = new TextRange(new TextPosition(1, 2), new TextPosition(3, 4));
        IArmedChangeSink sink = session.Editor;

        sink.SetArmedChange(path, range, "old code");
        sink.SetArmedChange(null, null, null);

        var sent = await WithinAsync(() => plugin.AppNotifications.Count(n => n.Method == EditorProtocol.SetArmedChange) == 2
            ? plugin.AppNotifications.Where(n => n.Method == EditorProtocol.SetArmedChange).ToArray()
            : null);
        Assert.Equal(path, sent[0].Params!["filePath"]!.GetValue<string>());
        Assert.Equal(3, sent[0].Params!["range"]!["end"]!["line"]!.GetValue<int>());
        Assert.Equal("old code", sent[0].Params!["expectedText"]!.GetValue<string>());
        Assert.Null(sent[1].Params);
    }

    [Fact]
    public async Task The_armed_change_is_not_sent_to_a_plugin_that_does_not_offer_it()
    {
        var (plugin, session) = await SessionAsync();
        ((IArmedChangeSink)session.Editor).SetArmedChange(_editor.PathOf("a.cs"), null, "x");
        // Anything sent after it arrives after it: a later request's answer proves nothing was sent before.
        await session.Editor.GetDirtyFilesAsync(default);

        Assert.DoesNotContain(plugin.AppNotifications, n => n.Method == EditorProtocol.SetArmedChange);
    }

    [Fact]
    public async Task A_choice_goes_as_choose_when_offered_else_two_options_go_as_a_confirm()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["choose"] = true });
        plugin.ChooseAnswer = 2;
        Assert.Equal(2, await session.Editor.ChooseAsync("Which?", new[] { "a", "b", "c" }, default));
        Assert.Equal(new[] { "a", "b", "c" }, plugin.ChooseParams.Single()["options"]!.AsArray().Select(o => o!.GetValue<string>()));
        plugin.ChooseAnswer = 7;
        Assert.Null(await session.Editor.ChooseAsync("Which?", new[] { "a", "b" }, default));

        var (other, plain) = await SessionAsync();
        // Without choose, a confirm asks for the first option; declining and closing look alike, so neither is an answer.
        _editor.ConfirmAnswer = false;
        Assert.Null(await plain.Editor.ChooseAsync("Enable?", new[] { "Yes", "Not now" }, default));
        Assert.Null(await plain.Editor.ChooseAsync("Which?", new[] { "a", "b", "c" }, default));
        _editor.ConfirmAnswer = true;
        Assert.Equal(0, await plain.Editor.ChooseAsync("Enable?", new[] { "Yes", "Not now" }, default));
        Assert.Equal(0, await plain.Editor.ChooseAsync("Which?", new[] { "a", "b", "c" }, default));
        Assert.Empty(other.ChooseParams);
    }

    [Fact]
    public async Task Several_diffs_go_in_one_call_only_to_a_plugin_that_offers_it()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["showDiffs"] = true });
        var pairs = new[] { new DiffPair(_editor.PathOf("l1"), _editor.PathOf("r1"), "src/a.cs"), new DiffPair(_editor.PathOf("l2"), _editor.PathOf("r2"), "b.cs") };

        Assert.True(session.Editor.CanShowDiffs);
        Assert.True(await session.Editor.ShowDiffsAsync("Commit abc", pairs, default));
        var sent = plugin.ShowDiffsParams.Single();
        Assert.Equal("Commit abc", sent["title"]!.GetValue<string>());
        Assert.Equal(new[] { "src/a.cs", "b.cs" }, sent["pairs"]!.AsArray().Select(p => p!["label"]!.GetValue<string>()));
        Assert.Equal(_editor.PathOf("r2"), sent["pairs"]![1]!["right"]!.GetValue<string>());

        var (other, plain) = await SessionAsync();
        Assert.False(plain.Editor.CanShowDiffs);
        Assert.False(await plain.Editor.ShowDiffsAsync("Commit abc", pairs, default));
        Assert.Empty(other.ShowDiffsParams);
    }

    // --- Restarting the language server ---

    [Fact]
    public async Task A_restart_of_the_language_server_is_told_with_the_counts_and_sent_only_to_a_plugin_that_offers_it()
    {
        foreach (bool offered in new[] { true, false })
        {
            var (plugin, session) = await SessionAsync(new JsonObject { ["restartLanguageServer"] = offered });
            var commands = new HandsCommands(session.Editor, Locator, session.Hello.Capabilities, problemsPushDebounce: TimeSpan.FromMilliseconds(10));
            var pushed = new TaskCompletionSource<ProblemsSummaryPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
            commands.Notify = (_, payload) => { if (payload is ProblemsSummaryPayload summary) pushed.TrySetResult(summary); };

            plugin.Notify(EditorProtocol.ProblemsChanged);
            Assert.Equal(offered, (await pushed.Task.WaitAsync(TimeSpan.FromSeconds(30))).CanRestartLanguageServer);

            var answer = await CallAsync(commands.CreateRouter(), "workspace/restartLanguageServer");
            Assert.Equal(offered, answer.GetProperty("result").GetBoolean());
            Assert.Equal(offered, plugin.Methods.Contains(EditorProtocol.RestartLanguageServer));
        }
    }

    // --- Closing a document ---

    [Fact]
    public async Task A_document_is_closed_only_by_a_plugin_that_offers_it_and_its_answer_is_read()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["closeDocument"] = true });
        string path = _editor.PathOf("src/a.ts");
        Assert.True(session.Hello.Features.CloseDocument);
        Assert.True(session.Editor.CanCloseDocument);

        Assert.Equal(CloseDocumentOutcome.Closed, await session.Editor.CloseDocumentIfUnmodifiedAsync(path, default));
        var sent = plugin.CloseDocumentParams.Single();
        Assert.Equal(path, sent["filePath"]!.GetValue<string>());
        Assert.True(sent["onlyIfUnmodified"]!.GetValue<bool>());
        plugin.CloseDocumentAnswer = new JsonObject { ["closed"] = false, ["reason"] = "unsaved" };
        Assert.Equal(CloseDocumentOutcome.Unsaved, await session.Editor.CloseDocumentIfUnmodifiedAsync(path, default));
        plugin.CloseDocumentAnswer = new JsonObject { ["closed"] = false, ["reason"] = "notOpen" };
        Assert.Equal(CloseDocumentOutcome.NotOpen, await session.Editor.CloseDocumentIfUnmodifiedAsync(path, default));
        plugin.CloseDocumentAnswer = new JsonObject { ["closed"] = false };
        Assert.Equal(CloseDocumentOutcome.Failed, await session.Editor.CloseDocumentIfUnmodifiedAsync(path, default));

        var (other, plain) = await SessionAsync();
        Assert.False(plain.Editor.CanCloseDocument);
        Assert.Equal(CloseDocumentOutcome.Failed, await plain.Editor.CloseDocumentIfUnmodifiedAsync(path, default));
        // A later request's answer proves nothing was sent before it.
        await plain.Editor.GetDirtyFilesAsync(default);
        Assert.Empty(other.CloseDocumentParams);
    }

    // --- Opening a folder ---

    [Fact]
    public async Task A_folder_is_opened_only_by_a_plugin_that_offers_it()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["openFolder"] = true });
        Assert.True(session.Editor.CanOpenFolder);
        Assert.True(await session.Editor.OpenFolderAsync(_editor.Root, default));
        Assert.Equal(_editor.Root, plugin.OpenFolderParams.Single()["path"]!.GetValue<string>());
        plugin.OpenFolderAnswer = false;
        Assert.False(await session.Editor.OpenFolderAsync(_editor.Root, default));

        var (other, plain) = await SessionAsync();
        Assert.False(plain.Editor.CanOpenFolder);
        Assert.False(await plain.Editor.OpenFolderAsync(_editor.Root, default));
        // A later request's answer proves nothing was sent before it.
        await plain.Editor.GetDirtyFilesAsync(default);
        Assert.Empty(other.OpenFolderParams);
    }

    [Fact]
    public async Task A_plugin_that_closes_the_connection_as_it_opens_the_folder_counts_as_opened()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["openFolder"] = true });
        plugin.OpenFolderCloses = true;

        Assert.True(await session.Editor.OpenFolderAsync(_editor.Root, default));
        Assert.Single(plugin.OpenFolderParams);
        // Gone now: nothing more is sent, and it is not reported as opened.
        Assert.False(await session.Editor.OpenFolderAsync(_editor.Root, default));
    }

    [Fact]
    public async Task The_folder_to_open_is_announced_before_the_request_and_only_when_one_is_sent()
    {
        var (plugin, session) = await SessionAsync(new JsonObject { ["openFolder"] = true });
        var announced = new List<(string Folder, int SentBefore)>();
        session.Editor.FolderOpenRequested += folder => announced.Add((folder, plugin.OpenFolderParams.Count));

        Assert.True(await session.Editor.OpenFolderAsync(_editor.Root, default));
        Assert.Equal((_editor.Root, 0), Assert.Single(announced));

        var (_, plain) = await SessionAsync();
        plain.Editor.FolderOpenRequested += folder => announced.Add((folder, -1));
        Assert.False(await plain.Editor.OpenFolderAsync(_editor.Root, default));
        Assert.Single(announced);
    }

    [Fact]
    public async Task The_folder_to_open_goes_in_the_plugins_own_path()
    {
        if (!OperatingSystem.IsWindows()) return;
        var mapper = EditorPathMapper.Wsl("Ubuntu");
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor, toPlugin: mapper.ToEditor, fromPlugin: mapper.ToApp);
        plugin.ExtraCapabilities = new JsonObject { ["openFolder"] = true };
        _cleanup.Add(plugin.DisposeAsync);
        var session = await EditorSession.StartAsync(appSide, mapper, null, App, Locator, null, CancellationToken.None,
            pipeName: TestPipeNames.New("WonderBuildBridge-test"));
        _cleanup.Add(async () => await session.CloseAsync());

        Assert.True(await session.Editor.OpenFolderAsync(_editor.Root, default));

        string sent = plugin.OpenFolderParams.Single()["path"]!.GetValue<string>();
        Assert.StartsWith("/mnt/", sent);
        Assert.Equal(mapper.ToEditor(_editor.Root), sent);
    }

    // --- Symbol readiness ---

    private static DocumentSymbol Class(string name)
    {
        var range = new TextRange(new TextPosition(0, 0), new TextPosition(0, 10));
        return new DocumentSymbol(name, "", 4, range, range, Array.Empty<DocumentSymbol>());
    }

    [Fact]
    public async Task Symbols_not_ready_are_asked_again_until_the_server_answers()
    {
        var (plugin, session) = await SessionAsync();
        SymbolReadiness.For(session.Editor).Timing = Quick;
        string path = _editor.Write("a.ts", "class A {}\n");
        _editor.Symbols[path] = new[] { Class("A") };
        int asked = 0;
        plugin.SymbolsNotReady = _ => Interlocked.Increment(ref asked) <= 2;

        var symbols = await SymbolMap.DocumentSymbolsAsync(session.Editor, path, "class A {}\n", default);

        Assert.Equal("A", symbols!.Single().Name);
        Assert.Equal(3, plugin.SymbolRequests.Count);
    }

    [Fact]
    public async Task A_kind_never_seen_with_symbols_is_not_waited_for_and_reads_as_no_provider()
    {
        var (plugin, session) = await SessionAsync();
        SymbolReadiness.For(session.Editor).Timing = Quick;
        string path = _editor.Write("a.ts", "class A {}\n");
        plugin.SymbolsNotReady = _ => true;

        var symbols = await SymbolMap.DocumentSymbolsAsync(session.Editor, path, "class A {}\n", default);

        Assert.Null(symbols);
        Assert.Equal(3, plugin.SymbolRequests.Count);
        // The plain IEditorHost member reads a server not ready as no symbols, as VS Code's own answer does.
        Assert.Empty((await session.Editor.GetDocumentSymbolsAsync(path, default))!);
    }

    [Fact]
    public async Task A_kind_seen_with_symbols_is_waited_for_and_then_gets_none_rather_than_a_guess()
    {
        var (plugin, session) = await SessionAsync();
        var readiness = SymbolReadiness.For(session.Editor);
        readiness.Timing = Quick;
        string seen = _editor.Write("seen.ts", "class S {}\n");
        string path = _editor.Write("a.ts", "class A {}\n");
        _editor.Symbols[seen] = new[] { Class("S") };
        Assert.Equal("S", (await SymbolMap.DocumentSymbolsAsync(session.Editor, seen, "", default))!.Single().Name);
        plugin.SymbolsNotReady = p => p == path;

        var symbols = await SymbolMap.DocumentSymbolsAsync(session.Editor, path, "class A {}\n", default);

        Assert.NotNull(symbols);
        Assert.Empty(symbols);
        Assert.True(readiness.HasKnownSymbolProvider(path));
        Assert.Equal(1 + 3 + Quick.ServerWaitDelaysMs.Count, plugin.SymbolRequests.Count);
    }

    [Fact]
    public async Task A_csharp_file_whose_server_is_not_ready_gets_the_syntax_symbols_at_once()
    {
        var (plugin, session) = await SessionAsync();
        var readiness = SymbolReadiness.For(session.Editor);
        readiness.Timing = Quick;
        // C# has returned symbols this session, so any other kind would now be waited for.
        string seen = _editor.Write("seen.cs", "class Seen {}\n");
        _editor.Symbols[seen] = new[] { Class("Seen") };
        Assert.Equal("Seen", (await SymbolMap.DocumentSymbolsAsync(session.Editor, seen, "", default))!.Single().Name);
        string path = _editor.Write("a.cs", "class Box { void Open() {} }\n");
        plugin.SymbolsNotReady = p => p == path;
        int before = plugin.SymbolRequests.Count;

        var symbols = await SymbolMap.DocumentSymbolsAsync(session.Editor, path, "class Box { void Open() {} }\n", default);

        Assert.Equal("Box", symbols!.Single().Name);
        Assert.Equal(1, plugin.SymbolRequests.Count - before);
    }

    [Fact]
    public async Task A_plugin_that_never_says_not_ready_is_asked_once_and_an_empty_list_stays_empty()
    {
        var (plugin, session) = await SessionAsync();
        string path = _editor.Write("a.ts", "\n");
        _editor.Symbols[path] = Array.Empty<DocumentSymbol>();

        var symbols = await SymbolMap.DocumentSymbolsAsync(session.Editor, path, "\n", default);

        Assert.Empty(symbols!);
        Assert.Single(plugin.SymbolRequests);
    }

    [Fact]
    public async Task The_symbol_map_waits_for_the_language_server_once_and_keeps_no_outline_built_before_it_answered()
    {
        string path = _editor.Write("src/a.ts", "export class A {}\n");
        _editor.Symbols[path] = new[] { Class("A") };
        var (plugin, session) = await SessionAsync();
        SymbolReadiness.For(session.Editor).Timing = Quick;
        var map = new SymbolMap(session.Editor, Locator, _ => { });

        // A server that never answers in time: the map goes on after the cap, with the file listed without symbols.
        plugin.SymbolsNotReady = _ => true;
        var first = await OutlineSymbolsAsync(map, path);
        Assert.Equal(0, first);

        // Not cached: the next map asks again, and the server has answered.
        plugin.SymbolsNotReady = null;
        int requestsBefore = plugin.SymbolRequests.Count;
        Assert.Equal(1, await OutlineSymbolsAsync(map, path));
        Assert.Equal(requestsBefore + 1, plugin.SymbolRequests.Count); // no second probe
    }

    [Fact]
    public async Task The_symbol_map_probe_waits_until_the_server_answers()
    {
        string path = _editor.Write("src/a.ts", "export class A {}\n");
        _editor.Symbols[path] = new[] { Class("A") };
        var (plugin, session) = await SessionAsync();
        SymbolReadiness.For(session.Editor).Timing = Quick with { ReadinessCapMs = 10_000 };
        int asked = 0;
        plugin.SymbolsNotReady = _ => Interlocked.Increment(ref asked) <= 3;

        Assert.Equal(1, await OutlineSymbolsAsync(new SymbolMap(session.Editor, Locator, _ => { }), path));
        Assert.Equal(5, plugin.SymbolRequests.Count); // three not ready, the probe's answer, the outline's
    }

    [Fact]
    public async Task The_symbol_map_probe_waits_for_the_server_of_a_tsx_only_workspace()
    {
        string path = _editor.Write("src/a.tsx", "export function A() { return null; }\n");
        _editor.Symbols[path] = new[] { Class("A") };
        var (plugin, session) = await SessionAsync();
        SymbolReadiness.For(session.Editor).Timing = Quick with { ReadinessCapMs = 10_000 };
        int asked = 0;
        plugin.SymbolsNotReady = _ => Interlocked.Increment(ref asked) <= 3;

        Assert.Equal(1, await OutlineSymbolsAsync(new SymbolMap(session.Editor, Locator, _ => { }), path));
        Assert.Equal(5, plugin.SymbolRequests.Count); // three not ready, the probe's answer, the outline's
    }

    [Fact]
    public async Task A_language_without_files_in_the_first_map_is_probed_when_a_later_map_has_some()
    {
        string ts = _editor.Write("src/a.ts", "export class A {}\n");
        string cs = _editor.Write("src/B.cs", "class B {}\n");
        _editor.Symbols[ts] = new[] { Class("A") };
        _editor.Symbols[cs] = new[] { Class("B") };
        var (plugin, session) = await SessionAsync();
        var readiness = SymbolReadiness.For(session.Editor);
        readiness.Timing = Quick;

        // A first map scoped to TypeScript: C# has no candidates, and is not settled for the session.
        await readiness.WhenLanguageServersReadyAsync(session.Editor, new[] { ts }, _ => { }, default);
        Assert.DoesNotContain(plugin.SymbolRequests, p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        Assert.False(readiness.EmptyOutlineIsFinal(cs));

        await readiness.WhenLanguageServersReadyAsync(session.Editor, new[] { ts, cs }, _ => { }, default);
        Assert.Contains(plugin.SymbolRequests, p => p.EndsWith("B.cs", StringComparison.OrdinalIgnoreCase));
        Assert.True(readiness.EmptyOutlineIsFinal(cs));
        Assert.Single(plugin.SymbolRequests, p => p.EndsWith("a.ts", StringComparison.OrdinalIgnoreCase)); // TypeScript probed once
    }

    // --- The app's Hands client coming and going ---

    [Fact]
    public async Task The_plugin_hears_when_the_apps_hands_client_attaches_and_detaches_in_order()
    {
        var (plugin, session) = await SessionAsync();

        await using (var brain = await EditorSessionTests.HandsClient.ConnectAsync(session.HandsPipeName))
        {
            await WithinAsync(() => plugin.AppNotifications.Any(n => n.Method == EditorProtocol.Attached) ? "" : null);
        }
        await WithinAsync(() => plugin.AppNotifications.Any(n => n.Method == EditorProtocol.Detached) ? "" : null);

        var seen = plugin.AppNotifications.Select(n => n.Method).Where(m => m is EditorProtocol.Attached or EditorProtocol.Detached).ToList();
        Assert.Equal(new[] { EditorProtocol.Attached, EditorProtocol.Detached }, seen);
        Assert.All(plugin.AppNotifications.Where(n => n.Method is EditorProtocol.Attached or EditorProtocol.Detached),
            n => Assert.Empty(Assert.IsType<JsonObject>(n.Params)));
    }

    [Fact]
    public async Task A_saved_change_asks_the_plugin_to_show_the_app_after_the_app_heard_it_was_applied()
    {
        // The terminal front end cannot raise the editor's terminal it runs in: only the plugin can.
        const string text = "class A\n{\n    int One() => 1;\n}\n";
        var (plugin, session) = await SessionAsync();
        string path = _editor.Write("a.cs", text);
        await using var brain = await EditorSessionTests.HandsClient.ConnectAsync(session.HandsPipeName);
        var located = await brain.CallAsync("editor/locateMutation", new
        {
            mutationId = "a1", filePath = path, action = "ReplaceBlock", targetSymbol = "a.cs",
            anchor = "int One() => 1;", expectedReplacement = "int One() => 2;", baselineText = text,
        });
        Assert.True(located.GetProperty("success").GetBoolean(), located.ToString());
        Assert.DoesNotContain(plugin.AppNotifications, n => n.Method == EditorProtocol.ShowApp);

        _editor.UserEdit(path, _editor.Highlight!.Value.Range, _editor.Clipboard!);
        _editor.UserSave(path);

        await brain.WaitForNotificationAsync("window/focusBrain");
        await WithinAsync(() => plugin.AppNotifications.Any(n => n.Method == EditorProtocol.ShowApp) ? "" : null);
        Assert.Empty(Assert.IsType<JsonObject>(Assert.Single(plugin.AppNotifications, n => n.Method == EditorProtocol.ShowApp).Params));
    }

    [Theory]
    [InlineData("/home/me/app/App.sln", @"\\wsl.localhost\Ubuntu\home\me\app\App.sln")]
    [InlineData("/mnt/c/src/App.sln", @"C:\src\App.sln")]
    [InlineData("App.sln", "App.sln")]
    [InlineData("sub/App.slnx", "sub/App.slnx")]
    [InlineData("disable", "disable")]
    [InlineData(@"C:\src\App.sln", null)]
    [InlineData(@"\\server\share\App.sln", null)]
    public void A_wsl_plugins_default_solution_is_mapped_and_a_windows_path_from_it_refused(string setting, string? expected)
    {
        Assert.Equal(expected, EditorSession.DefaultSolutionFor(setting, EditorPathMapper.Wsl("Ubuntu"), _ => { }));
        Assert.Equal(setting, EditorSession.DefaultSolutionFor(setting, EditorPathMapper.Native, _ => { }));
    }

    [Fact]
    public async Task A_session_whose_hands_pipe_cannot_be_served_fails_to_start_and_closes_the_plugins_connection()
    {
        var (plugin, appSide) = await FakePlugin.ConnectAsync(_editor);
        _cleanup.Add(plugin.DisposeAsync);

        // A pipe name longer than Windows takes (a path of at most 32767 characters): the Hands pipe cannot be created.
        await Assert.ThrowsAnyAsync<Exception>(() => EditorSession.StartAsync(appSide, EditorPathMapper.Native, null, App, Locator, null, CancellationToken.None,
            pipeName: "WonderBuildBridge-test-" + new string('x', 40_000)));

        Assert.False(appSide.CanRead && appSide.CanWrite); // the plugin's connection was closed with it
    }

    private static async Task<int> OutlineSymbolsAsync(SymbolMap map, string path)
    {
        var result = JsonSerializer.SerializeToElement(await map.BuildAsync(50, null, null, default));
        var outline = result.GetProperty("outlines").EnumerateArray().Single(o => o.GetProperty("filePath").GetString() == path);
        return outline.GetProperty("symbols").GetArrayLength();
    }
}
