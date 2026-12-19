using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The background outline build an app's attach starts (<see cref="HandsCommands.WarmSymbolMapAsync"/>).</summary>
public sealed class SymbolMapWarmupTests : IDisposable
{
    private static readonly CoreLocator Locator = new();

    private readonly FakeEditorHost _editor = new();
    private readonly List<string> _log = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;

    public SymbolMapWarmupTests()
    {
        _hands = new HandsCommands(_editor, Locator, new HostCapabilities(true, false, true, false, false, false, true), line => { lock (_log) _log.Add(line); });
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    private string[] Logged(string prefix)
    {
        lock (_log) return _log.Where(l => l.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
    }

    private async Task<JsonElement> SymbolMapAsync()
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method = "workspace/getSymbolMap", @params = new { maxFiles = 50 } });
        var response = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    [Fact]
    public async Task The_background_build_outlines_the_workspace_so_the_first_request_is_served_from_the_cache()
    {
        string a = _editor.Write("src/A.cs", "namespace N;\npublic class A { public void Run() {} }\n");
        string b = _editor.Write("src/B.cs", "namespace N;\npublic class B {}\n");
        _editor.Write("src/obj/Debug/Gen.cs", "class Gen {}");

        await _hands.WarmSymbolMapAsync(CancellationToken.None);

        var built = Assert.Single(Logged("Symbol map:"));
        Assert.Contains("2 outlines built", built);

        var map = await SymbolMapAsync();

        Assert.Equal(new[] { a, b }, map.GetProperty("outlines").EnumerateArray().Select(o => o.GetProperty("filePath").GetString()).OrderBy(p => p));
        Assert.Contains("0 outlines built", Logged("Symbol map:")[1]);
    }

    [Fact]
    public async Task A_build_whose_session_ended_stops_without_failing_and_another_can_start()
    {
        _editor.Write("src/A.cs", "public class A {}\n");
        using var ended = new CancellationTokenSource();
        ended.Cancel();

        await _hands.WarmSymbolMapAsync(ended.Token);

        Assert.Single(Logged("Background outline build stopped"));
        Assert.Empty(Logged("Symbol map:"));

        await _hands.WarmSymbolMapAsync(CancellationToken.None);
        Assert.Single(Logged("Symbol map:"));
    }

    [Fact]
    public async Task A_window_without_a_folder_builds_nothing()
    {
        _editor.NoFolder = true;

        await _hands.WarmSymbolMapAsync(CancellationToken.None);

        Assert.Empty(Logged("Building the workspace outline"));
        Assert.Empty(Logged("Background outline build failed"));
    }
}
