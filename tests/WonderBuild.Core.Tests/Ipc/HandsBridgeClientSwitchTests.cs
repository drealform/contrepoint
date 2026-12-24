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

        await client.StartAsync(timeoutMs: 30_000);

        Assert.Equal(@"C:\Dev\FolderB", seen?.RootPath);
        Assert.False(client.IsConnected);
        Assert.DoesNotContain(statuses, s => s.Connected);
        Assert.Contains("FolderB", statuses[^1].Text);
        await hands.WaitAsync(TimeSpan.FromSeconds(30)); // the scripted Hands saw the Brain leave
    }

    /// <summary>
    /// The pipe opened but Hands never answered the handshake: the client reports Standalone and is not connected, so
    /// the coordinator (which reads IsConnected) neither treats it as linked nor skips the workspace admission.
    /// </summary>
    [Fact]
    public async Task HandshakeTimeout_AfterThePipeOpened_LeavesTheClientNotConnected()
    {
        string pipe = NewPipeName();
        // Buffered, so the request is written and the handshake waits (and times out) on the answer.
        await using var silent = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096);
        var accepted = silent.WaitForConnectionAsync();
        await using var client = new HandsBridgeClient(pipe);
        client.AdmitWorkspace = _ => true;
        var statuses = new List<(string Text, bool Connected)>();
        client.ConnectionStatusChanged += (text, connected) => statuses.Add((text, connected));

        // The limit covers opening the pipe too, which a busy machine may not do in time: again with a longer one then.
        for (int timeoutMs = 400; !accepted.IsCompleted && timeoutMs < 30_000; timeoutMs *= 2)
        {
            await client.StartAsync(timeoutMs).WaitAsync(TimeSpan.FromSeconds(60));
            await Task.WhenAny(accepted, Task.Delay(500));
        }
        Assert.True(accepted.IsCompletedSuccessfully, "The pipe was never opened, so this test shows nothing.");

        Assert.False(client.IsConnected);
        Assert.DoesNotContain(statuses, s => s.Connected);
        Assert.StartsWith("Standalone Mode", statuses[^1].Text);
    }

    [Fact]
    public async Task SwitchPipe_LeavesTheOldWindow_AndTheNextStartConnectsToTheNewOne()
    {
        string pipeA = NewPipeName();
        string pipeB = NewPipeName();
        var handsA = ServeAsync(pipeA, @"C:\Dev\FolderA");
        _ = ServeAsync(pipeB, @"C:\Dev\FolderB");
        await using var client = new HandsBridgeClient(pipeA);
        await client.StartAsync(timeoutMs: 30_000);
        Assert.True(client.IsConnected);
        int disconnects = 0;
        client.ConnectionStatusChanged += (_, connected) => { if (!connected) disconnects++; };

        await client.SwitchPipeAsync(pipeB);
        await handsA.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(client.IsConnected);
        Assert.Equal(1, disconnects);

        await client.StartAsync(timeoutMs: 30_000);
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

    private static string NewPipeName() => TestPipeNames.New();

    /// <summary>A one-client Hands with a workspace at <paramref name="root"/>; ends when the client leaves.</summary>
    internal static Task ServeAsync(string pipeName, string root)
    {
        // Listening before the client starts, so its connect never races this fake Hands' start.
        var created = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        return Task.Run(async () =>
        {
            await using var server = created;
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
}
