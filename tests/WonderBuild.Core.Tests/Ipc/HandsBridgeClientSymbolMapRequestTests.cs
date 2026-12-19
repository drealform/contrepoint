using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>workspace/getSymbolMap's parameters as a scripted Hands receives them on a real pipe.</summary>
public sealed class HandsBridgeClientSymbolMapRequestTests
{
    [Fact]
    public async Task The_fold_limit_is_sent_and_absent_when_not_set()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        var received = new List<JsonElement>();
        _ = ServeAsync(pipe, received);
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        await client.GetWorkspaceSymbolMapAsync(50, new[] { "a/**" }, null, new[] { "src/**" }, maxListedFilesPerFolder: 1_000);
        await client.GetWorkspaceSymbolMapAsync(50);
        await client.GetWorkspaceSymbolMapAsync(50, maxListedFilesPerFolder: 0);

        Assert.Equal(3, received.Count);
        var withLimit = received[0];
        Assert.Equal(1_000, withLimit.GetProperty("maxListedFilesPerFolder").GetInt32());
        Assert.Equal(50, withLimit.GetProperty("maxFiles").GetInt32());
        Assert.Equal("a/**", withLimit.GetProperty("customExcludes")[0].GetString());
        Assert.Equal("src/**", withLimit.GetProperty("scopePatterns")[0].GetString());
        // No limit (or one that is not positive): the editor keeps its own 500.
        Assert.False(HasValue(received[1], "maxListedFilesPerFolder"));
        Assert.False(HasValue(received[2], "maxListedFilesPerFolder"));
        Assert.False(HasValue(received[1], "scopePatterns"));
    }

    private static bool HasValue(JsonElement parameters, string name) =>
        parameters.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

    /// <summary>A one-client Hands that records each symbol-map request's params and answers with an empty map.</summary>
    private static Task ServeAsync(string pipeName, List<JsonElement> received)
    {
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
                if (method != "workspace/getSymbolMap")
                {
                    await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}");
                    continue;
                }
                lock (received) received.Add(request.RootElement.GetProperty("params").Clone());
                await writer.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":{\"outlines\":[]}}");
            }
        });
    }
}
