using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>workspace/findReferenceExcerpts against a scripted Hands on a real pipe.</summary>
public sealed class HandsBridgeClientReferenceExcerptsTests
{
    private static readonly ReferenceExcerptsRequest Request = new(new[] { "A.Run" }, ContextLines: 6, MaxPerSymbol: 8);

    [Fact]
    public async Task AnEditorWithoutTheRequest_IsNotSupported_NotAFailure()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, (method, id) =>
            "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}");
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        await Assert.ThrowsAsync<NotSupportedException>(() => client.GetReferenceExcerptsAsync(Request));
    }

    [Fact]
    public async Task AnErrorAnswer_IsAFailure()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, (_, id) =>
            "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32603,\"message\":\"reference provider crashed\"}}");
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetReferenceExcerptsAsync(Request));
        Assert.Contains("reference provider crashed", ex.Message);
    }

    /// <summary>A one-client Hands that answers every request with answer(method, id).</summary>
    private static Task ServeAsync(string pipeName, Func<string, string, string> answer)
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
                await writer.WriteLineAsync(answer(method, id));
            }
        });
    }
}
