using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>host/getInfo on connect, against a scripted Hands on a real pipe.</summary>
public sealed class HandsBridgeClientHostInfoTests
{
    private const string CursorHostInfo = """
        {"hostKind":"cursor","hostName":"Cursor","hostVersion":"1.2.3","handsVersion":"0.6.0","protocolVersion":1,"pid":4242,
         "workspaceName":"WonderBuild","workspaceRoots":["C:\\Dev\\WonderBuild"],
         "capabilities":{"decorations":true,"diffView":false,"reliableSaveSignal":true,"problemsPush":true,
                         "diagnosticsForUnopenedFiles":true,"windowReload":false,"clipboardPaste":true}}
        """;

    [Fact]
    public async Task Connect_ReadsTheEditorAndItsCapabilities()
    {
        string pipe = NewPipeName();
        _ = ServeAsync(pipe, method => method == "host/getInfo" ? Result(CursorHostInfo) : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);
        string? status = null;
        client.ConnectionStatusChanged += (text, _) => status = text;

        await client.StartAsync(timeoutMs: 30_000);

        Assert.Equal("cursor", client.HostInfo.HostKind);
        Assert.Equal(4242, client.HostInfo.Pid);
        Assert.Equal(new[] { @"C:\Dev\WonderBuild" }, client.HostInfo.WorkspaceRoots);
        Assert.False(client.HostCapabilities.DiffView);
        Assert.True(((IEditorWorkspaceActions)client).HostCapabilities.ClipboardPaste);
        Assert.Equal("Linked to Cursor (no active editor).", status);
    }

    [Theory]
    [InlineData("\"p\"")]
    [InlineData("[1,2]")]
    [InlineData("{\"paste\":{\"nested\":true},\"save\":5}")]
    public async Task Connect_KeysOfTheWrongKind_AreDroppedAndTheRestOfTheHostInfoKept(string keysJson)
    {
        string pipe = NewPipeName();
        string info = CursorHostInfo.TrimEnd()[..^1] + ",\"keys\":" + keysJson + "}";
        _ = ServeAsync(pipe, method => method == "host/getInfo" ? Result(info) : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);

        await client.StartAsync(timeoutMs: 30_000);

        Assert.Equal("cursor", client.HostInfo.HostKind);
        Assert.Null(client.HostInfo.Keys);
    }

    [Fact]
    public async Task Connect_ReadsTheEditorsKeys()
    {
        string pipe = NewPipeName();
        string info = CursorHostInfo.TrimEnd()[..^1] + ",\"keys\":{\"paste\":\"p\",\"save\":\":w\",\"delete\":\"d\"}}";
        _ = ServeAsync(pipe, method => method == "host/getInfo" ? Result(info) : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);

        await client.StartAsync(timeoutMs: 30_000);

        Assert.Equal(new EditorKeys("p", ":w", "d"), client.HostInfo.Keys);
    }

    [Fact]
    public async Task Connect_TellsTheEditorTheAppsVersionProtocolAndProcess()
    {
        string pipe = NewPipeName();
        JsonElement? sent = null;
        _ = ServeAsync(pipe, method => method == "host/getInfo" ? Result(CursorHostInfo) : MethodNotFound(method),
            (method, @params) => { if (method == "host/getInfo") sent = @params.Clone(); });
        await using var client = new HandsBridgeClient(pipe);

        await client.StartAsync(timeoutMs: 30_000);

        Assert.NotNull(sent);
        Assert.Equal(BuildInfo.GetVersion(), sent.Value.GetProperty("appVersion").GetString());
        Assert.Equal(HandsProtocol.Version, sent.Value.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(Environment.ProcessId, sent.Value.GetProperty("appPid").GetInt32());
    }

    [Fact]
    public async Task Connect_ToAHandsWithoutTheRequest_AssumesTheLegacyVsCodeExtension()
    {
        string pipe = NewPipeName();
        _ = ServeAsync(pipe, MethodNotFound);
        await using var client = new HandsBridgeClient(pipe);

        await client.StartAsync(timeoutMs: 30_000);

        Assert.True(client.IsConnected);
        Assert.Same(HandsProtocol.LegacyVsCodeHost, client.HostInfo);
        Assert.True(client.HostCapabilities.DiffView);
    }

    [Fact]
    public async Task Connect_ToAHandsAnsweringWithoutCapabilities_AssumesTheLegacyVsCodeExtension()
    {
        string pipe = NewPipeName();
        _ = ServeAsync(pipe, method => method == "host/getInfo" ? Result("""{"success":true}""") : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);

        await client.StartAsync(timeoutMs: 30_000);

        Assert.Same(HandsProtocol.LegacyVsCodeHost, client.HostInfo);
    }

    private static string NewPipeName() => TestPipeNames.New();

    private static Func<string, string> Result(string resultJson) =>
        id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":" + resultJson.ReplaceLineEndings(" ") + "}";

    private static Func<string, string> MethodNotFound(string method) =>
        id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}";

    /// <summary>A one-client Hands that answers each request with answer(method)(id) until the client leaves.</summary>
    private static Task ServeAsync(string pipeName, Func<string, Func<string, string>> answer, Action<string, JsonElement>? received = null)
    {
        // Listening before the client starts, so its connect never races this fake Hands' start.
        var created = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        return Task.Run(async () =>
        {
            await using var server = created;
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, new UTF8Encoding(false));
            await using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
            while (await reader.ReadLineAsync() is { } line)
            {
                using var request = JsonDocument.Parse(line);
                string id = request.RootElement.GetProperty("id").GetString()!;
                string method = request.RootElement.GetProperty("method").GetString()!;
                received?.Invoke(method, request.RootElement.TryGetProperty("params", out var p) ? p : default);
                await writer.WriteLineAsync(answer(method)(id));
            }
        });
    }
}
