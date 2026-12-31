using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Brain;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>Which Brain starts, how it is bound to its window, and the Brain-facing notifications.</summary>
public sealed class BrainLauncherTests : IDisposable
{
    private readonly FakeEditorHost _editor = new();

    public void Dispose() => _editor.Dispose();

    [Fact]
    public void A_brain_is_bound_to_its_windows_scope_by_its_command_line()
    {
        Assert.Empty(new BrainScope(PipeScope.Default, PipeNames.Default, null).Arguments);
        Assert.Equal(new[] { "--hands-pipe", "WonderBuildBridge-visualstudio-7" }, new BrainScope(PipeScope.Fallback, "WonderBuildBridge-visualstudio-7", null).Arguments);
        Assert.Equal(new[] { "--hands-pipe", "E2E", "--profile-root", @"C:\p" }, new BrainScope(PipeScope.Isolated, "E2E", @"C:\p").Arguments);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData(@"C:\plain\path", @"C:\plain\path")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\temp\my profile\", "\"C:\\temp\\my profile\\\\\"")]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("a\\\"b c", "\"a\\\\\\\"b c\"")]
    public void An_argument_is_quoted_the_way_the_command_line_parser_reads_it(string argument, string expected)
    {
        Assert.Equal(expected, BrainLauncher.Quote(argument));
    }

    private static Task AnswerAsync(HandsCommands hands, bool closing) =>
        hands.CreateRouter().AnswerAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "a", method = "window/closeAnswer", @params = new { closing } }), CancellationToken.None);

    [Fact]
    public async Task Close_Brain_waits_for_the_brains_answer_and_leaves_a_silent_brain_as_it_is()
    {
        using var hands = new HandsCommands(_editor, new CoreLocator(), new HostCapabilities(true, true, true, true, false, false, true));
        var closing = await hands.CloseRequests.AskAsync(() => _ = AnswerAsync(hands, true), () => true, TimeSpan.FromSeconds(30), CancellationToken.None);
        var cancelled = await hands.CloseRequests.AskAsync(() => _ = AnswerAsync(hands, false), () => true, TimeSpan.FromSeconds(30), CancellationToken.None);
        var silent = await hands.CloseRequests.AskAsync(() => { }, () => true, TimeSpan.FromMilliseconds(120), CancellationToken.None);
        bool connected = true;
        var olderBrain = await hands.CloseRequests.AskAsync(() => connected = false, () => connected, TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.Equal(CloseOutcome.Closing, closing);
        Assert.Equal(CloseOutcome.Cancelled, cancelled);
        Assert.Equal(CloseOutcome.NoAnswer, silent);
        Assert.Equal(CloseOutcome.Closing, olderBrain); // a Brain from before the answer just drops its connection
        await AnswerAsync(hands, false); // a late answer, nobody waiting: ignored
    }

    [Fact]
    public async Task Close_pressed_twice_asks_the_brain_once_and_both_get_its_answer()
    {
        using var hands = new HandsCommands(_editor, new CoreLocator(), new HostCapabilities(true, true, true, true, false, false, true));
        int sent = 0;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Send()
        {
            Interlocked.Increment(ref sent);
            asked.TrySetResult();
        }

        var first = hands.CloseRequests.AskAsync(Send, () => true, TimeSpan.FromSeconds(30), CancellationToken.None);
        var second = hands.CloseRequests.AskAsync(Send, () => true, TimeSpan.FromSeconds(30), CancellationToken.None);
        await asked.Task; // the Brain answers once the request is out, with both Closes waiting
        await AnswerAsync(hands, false);

        Assert.Equal(new[] { CloseOutcome.Cancelled, CloseOutcome.Cancelled }, await Task.WhenAll(first, second));
        Assert.Equal(1, sent);
        // Once answered, a later Close asks again.
        Assert.Equal(CloseOutcome.Closing, await hands.CloseRequests.AskAsync(() => { sent++; _ = AnswerAsync(hands, true); }, () => true, TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task Close_waits_for_the_brain_to_disconnect_and_gives_up_at_the_timeout()
    {
        var launcher = new BrainLauncher(() => new BrainSettings(), null, null, _ => { });

        var disconnectAt = DateTime.UtcNow.AddMilliseconds(200);
        Assert.True(await launcher.WaitForGracefulCloseAsync(() => DateTime.UtcNow < disconnectAt, TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.True(DateTime.UtcNow >= disconnectAt);

        var started = DateTime.UtcNow;
        Assert.False(await launcher.WaitForGracefulCloseAsync(() => true, TimeSpan.FromMilliseconds(200), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(150));
    }

    [Fact]
    public void The_wpf_brain_is_the_setting_else_the_installed_one_else_the_repositorys_build()
    {
        string repo = _editor.Root;
        string debug = _editor.Write("src/WonderBuild.Brain.Wpf/bin/Debug/Contrepoint.Wpf.exe", "");
        var settings = new BrainSettings();
        var launcher = new BrainLauncher(() => settings, extensionDirectory: _editor.PathOf("ext"), repositoryRoot: repo, _ => { });

        Assert.Equal(debug, launcher.Resolve()?.Executable);

        string installed = _editor.Write("ext/bin/Contrepoint.Wpf.exe", "");
        Assert.Equal(installed, launcher.Resolve()?.Executable);

        string configured = _editor.Write("custom/Brain.exe", "");
        settings = new BrainSettings(BrainExecutablePath: configured);
        Assert.Equal(configured, launcher.Resolve()?.Executable);
    }

    [Fact]
    public void The_godot_brain_runs_from_source_with_the_editor_or_from_its_export()
    {
        string repo = _editor.Root;
        string project = Path.GetDirectoryName(_editor.Write("src/WonderBuild.Brain.Godot/project.godot", ""))!;
        string godot = _editor.Write("tools/Godot.exe", "");
        var env = new Dictionary<string, string?> { ["GODOT"] = godot };
        var launcher = new BrainLauncher(() => new BrainSettings("godot"), null, repo, _ => { }, name => env.GetValueOrDefault(name));

        var fromSource = launcher.Resolve()!;
        Assert.Equal(godot, fromSource.Executable);
        Assert.Equal(new[] { "--path", project, "--", BrainLauncher.GodotBrainArg }, fromSource.Arguments);

        env.Clear();
        string export = _editor.Write("artifacts/godot/Contrepoint.Godot.exe", "");
        Assert.Equal(export, launcher.Resolve()?.Executable);
    }

    [Fact]
    public void An_install_without_the_godot_project_is_not_told_to_set_a_godot_editor()
    {
        var logs = new List<string>();
        var launcher = new BrainLauncher(() => new BrainSettings("godot"), null, null, logs.Add, _ => null, _ => "downloaded.exe");

        Assert.Equal("downloaded.exe", launcher.Resolve()?.Executable);

        Assert.DoesNotContain(logs, line => line.Contains("Godot editor"));
    }

    [Fact]
    public void The_terminal_is_the_one_beside_the_users_app_then_the_repositorys_then_the_downloaded_one()
    {
        var settings = new BrainSettings("terminal");
        var launcher = new BrainLauncher(() => settings, null, _editor.Root, _ => { }, _ => null, host => host == "terminal" ? "downloaded.exe" : null);
        Assert.Equal("terminal", launcher.Host);
        Assert.Equal("downloaded.exe", launcher.Resolve()?.Executable);

        string built = _editor.Write("src/WonderBuild.Brain.Terminal/bin/Debug/Contrepoint.Terminal.exe", "");
        Assert.Equal(built, launcher.Resolve()?.Executable);

        string beside = _editor.Write("own/Contrepoint.Terminal.exe", "");
        settings = new BrainSettings("terminal", BrainExecutablePath: _editor.PathOf("own/Contrepoint.Wpf.exe"));
        Assert.Equal(beside, launcher.Resolve()?.Executable);
    }

    [Fact]
    public async Task A_direct_apply_leaves_the_brain_where_it_is_and_window_reload_exists_only_when_offered()
    {
        string path = _editor.Write("a.ts", "let x = 1;\n");
        var notes = new List<string>();
        using var hands = new HandsCommands(_editor, new CoreLocator(), new HostCapabilities(true, true, true, true, false, false, true));
        hands.Notify = (method, _) => { lock (notes) notes.Add(method); };
        var router = hands.CreateRouter();

        await router.AnswerAsync(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = "1", method = "editor/applyMutation",
            @params = new { mutationId = "m", filePath = path, action = "ReplaceBlock", targetSymbol = "a.ts", anchor = "let x = 1;", expectedReplacement = "let x = 2;", baselineText = "let x = 1;\n" },
        }), CancellationToken.None);
        // The Brain started the apply: it is not brought to the front again (a saved paste is: EditCommandsTests).
        Assert.Equal(new[] { "editor/mutationStatusChanged" }, notes);

        string missing = (await router.AnswerAsync("""{"jsonrpc":"2.0","id":"2","method":"window/reload"}""", CancellationToken.None))!;
        Assert.Equal(-32601, JsonDocument.Parse(missing).RootElement.GetProperty("error").GetProperty("code").GetInt32());

        using var automation = new HandsCommands(_editor, new CoreLocator(), new HostCapabilities(true, true, true, true, false, true, true))
        {
            ReloadWindow = (discard, _) => Task.FromResult<object>(new { scheduled = true, discarded = discard ? new[] { "x" } : Array.Empty<string>() }),
        };
        string reload = (await automation.CreateRouter().AnswerAsync("""{"jsonrpc":"2.0","id":"3","method":"window/reload","params":{"discardUnsaved":true}}""", CancellationToken.None))!;
        Assert.True(JsonDocument.Parse(reload).RootElement.GetProperty("result").GetProperty("scheduled").GetBoolean());
    }

    [Fact]
    public void MarkConnected_tracks_whether_the_started_brain_connected_and_resets_on_end()
    {
        var launcher = new BrainLauncher(() => new BrainSettings(), null, null, _ => { });
        Assert.False(launcher.EverConnected);

        launcher.MarkConnected();
        Assert.True(launcher.EverConnected);

        launcher.EndStartedBrain();
        Assert.False(launcher.EverConnected);
    }

    [Fact]
    public void StartedBrainHasExited_is_false_when_this_window_started_no_brain()
    {
        // A Brain started by hand or by another window connected here: its exit is not ours to report.
        var launcher = new BrainLauncher(() => new BrainSettings(), null, null, _ => { });
        launcher.MarkConnected();

        Assert.False(launcher.StartedBrainHasExited);
        Assert.False(launcher.IsRunning);
    }

    [Fact]
    public async Task StartedBrainHasExited_is_true_once_the_brain_this_window_started_is_gone()
    {
        // A short-lived system program stands in for a Brain that connected and was then closed there.
        string program = Path.Combine(Environment.SystemDirectory, "where.exe");
        if (!File.Exists(program)) return;

        var launcher = new BrainLauncher(() => new BrainSettings(BrainExecutablePath: program), null, null, _ => { });
        Assert.Null(launcher.Launch(
            new BrainScope(PipeScope.Default, PipeNames.Default, null),
            new EditorIdentity("visualstudio", "Test", "1", "1", Environment.ProcessId),
            EditorWorkspace.None));
        launcher.MarkConnected();

        for (int i = 0; i < 600 && launcher.IsRunning; i++) await Task.Delay(50);

        Assert.False(launcher.IsRunning);
        Assert.True(launcher.StartedBrainHasExited);
        Assert.True(launcher.EverConnected);

        launcher.EndStartedBrain();
        Assert.False(launcher.StartedBrainHasExited);
    }
}
