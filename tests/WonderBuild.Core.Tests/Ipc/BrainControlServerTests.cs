using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>The Brain's control pipe (docs/hands-protocol.md, "Control pipe").</summary>
public sealed class BrainControlServerTests
{
    private static readonly BrainControlStatus Waiting = new(false, null, "FolderA");

    [Fact]
    public void Status_AnswersTheBrainsStatus()
    {
        var server = new BrainControlServer("unused", () => Waiting, _ => throw new InvalidOperationException("no attach"));

        using var answer = JsonDocument.Parse(server.Handle("""{"jsonrpc":"2.0","id":"7","method":"brain/status"}"""));

        Assert.Equal("7", answer.RootElement.GetProperty("id").GetString());
        var result = answer.RootElement.GetProperty("result");
        Assert.False(result.GetProperty("connected").GetBoolean());
        Assert.Equal("FolderA", result.GetProperty("workspaceName").GetString());
    }

    [Fact]
    public void Attach_PassesTheRequestOn_AndAnswersTheStatusBeforeIt()
    {
        BrainAttachRequest? received = null;
        bool connected = false;
        var server = new BrainControlServer("unused", () => new BrainControlStatus(connected, null, null), r =>
        {
            received = r;
            connected = true;
        });

        using var answer = JsonDocument.Parse(server.Handle(
            """{"jsonrpc":"2.0","id":1,"method":"brain/attach","params":{"pipeName":"WonderBuildBridge-vscode-12","workspaceRoot":"C:\\B","workspaceName":"B","reason":"command"}}"""));

        Assert.Equal(1, answer.RootElement.GetProperty("id").GetInt32());
        Assert.False(answer.RootElement.GetProperty("result").GetProperty("connected").GetBoolean());
        Assert.Equal(new BrainAttachRequest("WonderBuildBridge-vscode-12", @"C:\B", "B", BrainControlProtocol.ReasonCommand), received);
    }

    [Theory]
    [InlineData("""{"id":"1","method":"brain/attach","params":{"pipeName":"..\\evil","reason":"command"}}""", -32602)]
    [InlineData("""{"id":"1","method":"brain/attach","params":{"pipeName":"","reason":"command"}}""", -32602)]
    [InlineData("""{"id":"1","method":"brain/attach","params":{"pipeName":"WonderBuildBridge","reason":"later"}}""", -32602)]
    [InlineData("""{"id":"1","method":"brain/attach"}""", -32602)]
    [InlineData("""{"id":"1","method":"brain/unknown"}""", -32601)]
    [InlineData("""{"id":"1","method":42}""", -32602)]
    [InlineData("not json", -32700)]
    [InlineData("", -32700)]
    public void BadRequests_AreAnsweredWithAnError_AndNeverAttach(string line, int code)
    {
        bool attached = false;
        var server = new BrainControlServer("unused", () => Waiting, _ => attached = true);

        using var answer = JsonDocument.Parse(server.Handle(line));

        Assert.Equal(code, answer.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        Assert.False(attached);
    }

    [Fact]
    public void ControlPipeName_IsSharedByTheDefaultProfile_AndOwnForAnIsolatedOne()
    {
        Assert.Equal("WonderBuildBridge.control", BrainControlProtocol.ControlPipeName(null, "WonderBuildBridge"));
        // A Brain started on a window's fallback pipe is still the default profile's Brain.
        Assert.Equal("WonderBuildBridge.control", BrainControlProtocol.ControlPipeName(null, "WonderBuildBridge-vscode-4242"));
        Assert.Equal("wb-e2e.control", BrainControlProtocol.ControlPipeName(@"C:\profiles\e2e", "wb-e2e"));
    }

    [Fact]
    public async Task RealPipe_AnswersEachConnection()
    {
        string pipe = $"WonderBuildTest-control-{Guid.NewGuid():N}";
        var requests = new List<BrainAttachRequest>();
        await using var server = new BrainControlServer(pipe, () => Waiting, r => { lock (requests) requests.Add(r); });
        server.Start();

        string first = await SendAsync(pipe, """{"jsonrpc":"2.0","id":"1","method":"brain/status"}""");
        string second = await SendAsync(pipe, """{"jsonrpc":"2.0","id":"2","method":"brain/attach","params":{"pipeName":"WonderBuildBridge","reason":"startup"}}""");

        Assert.Contains("\"connected\":false", first);
        Assert.Contains("\"id\":\"2\"", second);
        lock (requests) Assert.Equal("WonderBuildBridge", Assert.Single(requests).PipeName);
    }

    [Fact]
    public async Task RealPipe_BackToBackRequests_FindAListeningInstanceAtOnce()
    {
        // Hands (Node) does not wait for a missing pipe: status then attach must both find one listening.
        string pipe = $"WonderBuildTest-control-{Guid.NewGuid():N}";
        await using var server = new BrainControlServer(pipe, () => Waiting, _ => { });
        server.Start();
        await SendAsync(pipe, """{"jsonrpc":"2.0","id":"0","method":"brain/status"}""");

        for (int i = 1; i <= 20; i++)
        {
            string answer = await SendAsync(pipe, """{"jsonrpc":"2.0","id":"x","method":"brain/status"}""", connectTimeoutMs: 0);
            Assert.Contains("\"connected\":false", answer);
        }
    }

    private static async Task<string> SendAsync(string pipe, string line, int connectTimeoutMs = 5000)
    {
        await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(connectTimeoutMs);
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await client.WriteAsync(bytes);
        await client.FlushAsync();
        using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
        using var cts = new CancellationTokenSource(5000);
        return await reader.ReadLineAsync(cts.Token) ?? throw new InvalidOperationException("no answer");
    }
}
