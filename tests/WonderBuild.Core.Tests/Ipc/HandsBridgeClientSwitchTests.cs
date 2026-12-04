using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>Moving the Brain between editor windows: workspace admission, switching pipes, the editor leaving.</summary>
public sealed class HandsBridgeClientSwitchTests
{
    [Fact]
    public async Task RefusedWorkspace_IsDisconnectedAgain_AndReportedAsNotConnected()
    {
        string pipe = NewPipeName();
        var hands = ServeAsync(pipe, @"C:\Dev\FolderB");
        await using var client = new HandsBridgeClient(pipe);
        WorkspaceInfoPayload? seen = null;
        client.AdmitWorkspace = info => { seen = info; return false; };
        var statuses = new List<(string Text, bool Connected)>();
        client.ConnectionStatusChanged += (text, connected) => statuses.Add((text, connected));

        await client.StartAsync(timeoutMs: 5000);

        Assert.Equal(@"C:\Dev\FolderB", seen?.RootPath);
        Assert.False(client.IsConnected);
        Assert.DoesNotContain(statuses, s => s.Connected);
        Assert.Contains("FolderB", statuses[^1].Text);
        await hands.WaitAsync(TimeSpan.FromSeconds(5)); // the scripted Hands saw the Brain leave
    }

    [Fact]
    public async Task SwitchPipe_LeavesTheOldWindow_AndTheNextStartConnectsToTheNewOne()
    {
        string pipeA = NewPipeName();
        string pipeB = NewPipeName();
        var handsA = ServeAsync(pipeA, @"C:\Dev\FolderA");
        _ = ServeAsync(pipeB, @"C:\Dev\FolderB");
        await using var client = new HandsBridgeClient(pipeA);
        await client.StartAsync(timeoutMs: 5000);
        Assert.True(client.IsConnected);
        int disconnects = 0;
        client.ConnectionStatusChanged += (_, connected) => { if (!connected) disconnects++; };

        await client.SwitchPipeAsync(pipeB);
        await handsA.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(client.IsConnected);
        Assert.Equal(1, disconnects);

        await client.StartAsync(timeoutMs: 5000);
        Assert.True(client.IsConnected);
        Assert.Equal(pipeB, client.PipeName);
        Assert.Equal(@"C:\Dev\FolderB", (await client.GetWorkspaceInfoAsync())?.RootPath);
    }

    [Fact]
    public void HostDetaching_IsRaised()
    {
        var client = new HandsBridgeClient(NewPipeName());
        bool detaching = false;
        client.HostDetaching += () => detaching = true;

        using var doc = JsonDocument.Parse("{}");
        Assert.True(client.DispatchNotificationForTesting("window/hostDetaching", doc.RootElement));
        Assert.True(detaching);
    }

    private static string NewPipeName() => $"WonderBuildTest-{Guid.NewGuid():N}";

    /// <summary>A one-client Hands with a workspace at <paramref name="root"/>; ends when the client leaves.</summary>
    internal static Task ServeAsync(string pipeName, string root) => Task.Run(async () =>
    {
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await server.WaitForConnectionAsync();
        try
        {
            // Inside the try: disposing the writer flushes, which fails the same way once the client has left.
            using var reader = new StreamReader(server, new UTF8Encoding(false));
            await using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
            while (await reader.ReadLineAsync() is { } line)
            {
                using var request = JsonDocument.Parse(line);
                string id = request.RootElement.GetProperty("id").GetString()!;
                string method = request.RootElement.GetProperty("method").GetString()!;
                string answer = method == "workspace/getWorkspaceInfo"
                    ? "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":" + JsonSerializer.Serialize(new
                    {
                        hasWorkspace = true,
                        rootPath = root,
                        workspaceName = Path.GetFileName(root)
                    }) + "}"
                    : "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}";
                await writer.WriteLineAsync(answer);
            }
        }
        catch (IOException)
        {
            // The client left while an answer was being written or flushed.
        }
    });
}
