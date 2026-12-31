using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Brain;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The app's version in host/getInfo (the stale-app warning) and the pushed set of unsaved files.</summary>
public sealed class StaleAppAndDirtyFilesTests : IDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly HostCapabilities Capabilities = new(false, false, true, false, false, false, false);

    private readonly FakeEditorHost _editor = new();
    private readonly List<(string Method, object? Params)> _notes = new();
    private readonly HandsCommands _hands;

    public StaleAppAndDirtyFilesTests()
    {
        _hands = new HandsCommands(_editor, Locator, Capabilities, dirtyFilesDebounce: TimeSpan.FromMilliseconds(20));
        _hands.Notify = (method, payload) => { lock (_notes) _notes.Add((method, payload)); };
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    private Task CallAsync(string method, object? @params) =>
        _hands.CreateRouter().AnswerAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params }), CancellationToken.None);

    [Fact]
    public async Task Host_info_hands_what_the_app_says_about_itself_to_the_editor_and_null_from_an_older_app()
    {
        var heard = new List<HostInfoRequest?>();
        _hands.AppDescribed = heard.Add;

        await CallAsync("host/getInfo", new { appVersion = "0.9.1", protocolVersion = 1, appPid = 42 });
        await CallAsync("host/getInfo", null);

        Assert.Equal(new HostInfoRequest?[] { new("0.9.1", 1, 42), null }, heard);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.0.0")]
    [InlineData("0.0.0.0")]
    [InlineData("1.0.0-dev")]
    public void Development_versions_are_never_compared(string? version)
    {
        Assert.True(StaleAppCheck.IsDevVersion(version));
        Assert.Null(StaleAppCheck.Warning(version, 1, null));
        Assert.Null(StaleAppCheck.Warning("0.9.2", 1, new HostInfoRequest(version ?? "", 2, null)));
    }

    [Fact]
    public void An_app_set_by_path_is_warned_about_only_when_its_protocol_differs()
    {
        Assert.Null(UserSetAppCheck.Warning(1, new HostInfoRequest("0.9.0", 1, 7)));
        Assert.Null(UserSetAppCheck.Warning(1, null));
        Assert.Contains("protocol 1, this extension 2", UserSetAppCheck.Warning(2, new HostInfoRequest("1.0.1", 1, 7)));
    }

    [Fact]
    public void A_newer_app_is_left_alone_unless_its_protocol_differs()
    {
        // Reopening would start this extension's older app: a downgrade.
        Assert.Null(StaleAppCheck.Warning("1.0.1", 1, new HostInfoRequest("1.0.2", 1, 7)));
        Assert.Contains("some features may not work", StaleAppCheck.Warning("1.0.1", 1, new HostInfoRequest("1.0.2", 2, 7)));
        Assert.NotNull(StaleAppCheck.Warning("1.0.1", 1, new HostInfoRequest("1.0.1-rc.1", 1, 7)));
    }

    [Fact]
    public void The_warning_names_both_versions_an_older_app_and_a_protocol_change()
    {
        Assert.Null(StaleAppCheck.Warning("0.9.1", 1, new HostInfoRequest("0.9.1", 1, 7)));
        Assert.Equal(
            "Contrepoint 0.9.2 is installed, but the running app is 0.9.1. Close the app and open it again (Ctrl+Alt+D) to use 0.9.2.",
            StaleAppCheck.Warning("0.9.2", 1, new HostInfoRequest("0.9.1", 1, 7)));
        Assert.Equal(
            "Contrepoint 0.9.2 is installed, but the running app is an older version. Close the app and open it again (Ctrl+Alt+D) to use 0.9.2.",
            StaleAppCheck.Warning("0.9.2", 1, null));
        Assert.Contains("running app is 0.9.1, and some features may not work until you reopen it.",
            StaleAppCheck.Warning("0.9.2", 2, new HostInfoRequest("0.9.1", 1, null)));
    }

    [Fact]
    public void The_warning_shows_once_per_connection()
    {
        var shown = new List<(string Message, HostInfoRequest? App)>();
        var notice = new StaleAppNotice("0.9.2", 1, (message, app) => shown.Add((message, app)));

        notice.Connected();
        notice.AppDescribed(new HostInfoRequest("0.9.1", 1, 4242));
        notice.AppDescribed(new HostInfoRequest("0.9.1", 1, 4242));
        Assert.Single(shown);
        Assert.Equal(4242, shown[0].App?.AppPid);

        notice.Connected();
        notice.AppDescribed(new HostInfoRequest("0.9.2", 1, 5000));
        Assert.Single(shown);

        notice.Connected();
        notice.AppDescribed(null);
        Assert.Equal(2, shown.Count);
    }

    [Fact]
    public async Task Waiting_for_an_app_to_exit_returns_once_it_is_gone_or_after_the_timeout()
    {
        Assert.True(await BrainLauncher.WaitForProcessExitAsync(null, TimeSpan.FromSeconds(1), CancellationToken.None, _ => true));
        int checks = 0;
        Assert.True(await BrainLauncher.WaitForProcessExitAsync(1234, TimeSpan.FromSeconds(30), CancellationToken.None, _ => ++checks < 3));
        Assert.Equal(3, checks);
        Assert.False(await BrainLauncher.WaitForProcessExitAsync(1234, TimeSpan.FromMilliseconds(60), CancellationToken.None, _ => true));
    }

    [Fact]
    public async Task Waiting_for_an_older_app_without_a_process_id_watches_the_app_processes()
    {
        int checks = 0;
        Assert.True(await BrainLauncher.WaitForAppProcessesExitAsync(TimeSpan.FromSeconds(30), CancellationToken.None, () => ++checks < 3));
        Assert.Equal(3, checks);
        Assert.False(await BrainLauncher.WaitForAppProcessesExitAsync(TimeSpan.FromMilliseconds(60), CancellationToken.None, () => true));
    }

    [Fact]
    public async Task A_disposed_watch_sends_nothing()
    {
        var sent = new List<string>();
        var watch = new DirtyFilesWatch(_editor, (method, _) => { lock (sent) sent.Add(method); }, TimeSpan.FromMilliseconds(20));
        string c = _editor.Write("src/C.cs", "class C { }");
        _editor.Open(c, "class C { }", dirty: false);
        _editor.UserEdit(c, TextRange.At(new TextPosition(0, 0)), "// ");
        watch.Dispose();
        watch.Dispose(); // twice is harmless
        _editor.UserEdit(c, TextRange.At(new TextPosition(0, 0)), "// ");
        await Task.Delay(150);
        lock (sent) Assert.Empty(sent);
    }

    [Fact]
    public async Task The_unsaved_files_are_pushed_when_their_set_changes_and_only_then()
    {
        string a = _editor.Write("src/A.cs", "class A { }");
        string b = _editor.Write("src/B.cs", "class B { }");
        _editor.Open(a, "class A { int x; }", dirty: true);
        _editor.Open(b, "class B { }", dirty: false);
        await _hands.OnBrainConnectedAsync(CancellationToken.None); // the Brain reads the set itself

        _editor.UserEdit(b, TextRange.At(new TextPosition(0, 0)), "// ");
        Assert.Equal(new[] { a, b }.OrderBy(f => f, StringComparer.OrdinalIgnoreCase), await NextPushAsync(1));

        _editor.UserEdit(b, TextRange.At(new TextPosition(0, 0)), "// "); // still the same set
        _editor.UserClose(a); // closed without saving
        Assert.Equal(new[] { b }, await NextPushAsync(2));

        _editor.UserSave(b);
        Assert.Empty(await NextPushAsync(3));

        await Task.Delay(100);
        Assert.Equal(3, Pushes().Count);
    }

    private List<IReadOnlyList<string>> Pushes()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == DirtyFilesWatch.ChangedNotification)
                .Select(n => ((DirtyFilesPayload)n.Params!).Files)
                .ToList();
        }
    }

    private async Task<IReadOnlyList<string>> NextPushAsync(int count)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (Pushes().Count < count)
        {
            Assert.True(DateTime.UtcNow < deadline, $"push {count} never came");
            await Task.Delay(10);
        }
        return Pushes()[count - 1];
    }
}
