using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>editor/applyMutation against a scripted Hands on a real pipe.</summary>
public sealed class HandsBridgeClientApplyTests
{
    [Fact]
    public async Task AnApplyHandsDoesNotAnswerInTime_IsUnconfirmed_NotAFailedApply()
    {
        string pipe = $"WonderBuildTest-{Guid.NewGuid():N}";
        _ = ServeAsync(pipe, method => method == "host/getInfo" ? MethodNotFound(method) : null);
        await using var client = new HandsBridgeClient(pipe) { EditCommandTimeoutMs = 300 };
        await client.StartAsync(timeoutMs: 5000);

        var result = await client.ApplyMutationAsync(new LocateMutationPayload("m1", @"C:\Work\A.cs", MutationAction.ReplaceBlock));

        Assert.False(result.Success);
        Assert.Equal(ApplyFailureStages.Unconfirmed, result.FailureStage);
        Assert.False(result.WasReverted);
    }

    private static Func<string, string> MethodNotFound(string method) =>
        id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}";

    /// <summary>A one-client Hands that answers each request with answer(method)(id), or not at all when that is null.</summary>
    private static Task ServeAsync(string pipeName, Func<string, Func<string, string>?> answer) => Task.Run(async () =>
    {
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await server.WaitForConnectionAsync();
        using var reader = new StreamReader(server, new UTF8Encoding(false));
        await using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
        while (await reader.ReadLineAsync() is { } line)
        {
            using var request = JsonDocument.Parse(line);
            string id = request.RootElement.GetProperty("id").GetString()!;
            string method = request.RootElement.GetProperty("method").GetString()!;
            if (answer(method) is { } reply) await writer.WriteLineAsync(reply(id));
        }
    });
}
