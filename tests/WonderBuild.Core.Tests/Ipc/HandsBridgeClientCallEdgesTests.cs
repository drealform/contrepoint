using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>workspace/getSymbolCallEdges against a scripted Hands on a real pipe: the budget bounds the wait.</summary>
public sealed class HandsBridgeClientCallEdgesTests
{
    private static readonly ArchCallEdgesRequest Request = new(
        new[] { new ArchCallEdgeTarget("src/A.cs", "A.Run"), new ArchCallEdgeTarget("src/B.cs", "B.Go") },
        MaxReferencesPerTarget: 20,
        BudgetMs: 200);

    [Fact]
    public async Task APartialAnswer_KeepsItsEdgesAndSkippedTargets_AndTheRequestCarriesTheBudget()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        string? sentBudget = null;
        _ = ServeAsync(pipe, (method, line) =>
        {
            if (method != "workspace/getSymbolCallEdges") return MethodNotFound(method);
            using var doc = JsonDocument.Parse(line);
            sentBudget = doc.RootElement.GetProperty("params").GetProperty("budgetMs").ToString();
            return id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":{\"edges\":[{\"callerFile\":\"src/C.cs\",\"callerSymbol\":\"C.Call\"," +
                "\"targetFile\":\"src/A.cs\",\"targetSymbol\":\"A.Run\",\"line\":3}],\"unresolvedTargets\":[],\"truncated\":true,\"skippedTargets\":[\"src/B.cs:B.Go\"]}}";
        });
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        var payload = await client.GetSymbolCallEdgesAsync(Request);

        Assert.Equal("200", sentBudget);
        Assert.True(payload.Truncated);
        Assert.Equal(new[] { "src/B.cs:B.Go" }, payload.SkippedTargets);
        Assert.Equal("A.Run", Assert.Single(payload.Edges).TargetSymbol);
    }

    [Fact]
    public async Task AnOlderHandsWithoutTheNewFields_IsComplete()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, (method, _) => method != "workspace/getSymbolCallEdges"
            ? MethodNotFound(method)
            : id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"result\":{\"edges\":[],\"unresolvedTargets\":[\"src/B.cs:B.Go\"]}}");
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        var payload = await client.GetSymbolCallEdgesAsync(Request);

        Assert.False(payload.Truncated);
        Assert.Empty(payload.SkippedTargets);
        Assert.Equal(new[] { "src/B.cs:B.Go" }, payload.UnresolvedTargets);
    }

    [Fact]
    public async Task AHandsThatNeverAnswers_IsGivenUpOnAfterTheBudgetAndMargin_WithEveryTargetSkipped()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, (method, _) => method == "workspace/getSymbolCallEdges" ? null : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe) { CallEdgesWaitMarginMs = 100 };
        await client.StartAsync(timeoutMs: 5000);

        var clock = Stopwatch.StartNew();
        var payload = await client.GetSymbolCallEdgesAsync(Request);
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"waited {clock.Elapsed}, not the generic 30 s timeout");
        Assert.True(payload.Truncated);
        Assert.Equal(new[] { "src/A.cs:A.Run", "src/B.cs:B.Go" }, payload.SkippedTargets);
        Assert.Empty(payload.Edges);
    }

    [Fact]
    public async Task ADisconnectedBridge_IsUnanswered_WithEveryTargetSkipped()
    {
        await using var client = new HandsBridgeClient($"wbt-{Guid.NewGuid():N}"[..16]);
        Assert.False(client.IsConnected);

        var payload = await client.GetSymbolCallEdgesAsync(Request);

        // Not a complete "no edges": nothing is known about any target.
        Assert.True(payload.Truncated);
        Assert.Equal(new[] { "src/A.cs:A.Run", "src/B.cs:B.Go" }, payload.SkippedTargets);
        Assert.Empty(payload.Edges);
        Assert.Empty(payload.UnresolvedTargets);
    }

    [Fact]
    public async Task NoTargets_IsCompleteAndEmpty_EvenWhenDisconnected()
    {
        await using var client = new HandsBridgeClient($"wbt-{Guid.NewGuid():N}"[..16]);

        var payload = await client.GetSymbolCallEdgesAsync(Request with { Targets = Array.Empty<ArchCallEdgeTarget>() });

        Assert.False(payload.Truncated);
        Assert.Empty(payload.SkippedTargets);
        Assert.Empty(payload.Edges);
    }

    [Fact]
    public async Task CancellingTheCaller_StopsWaitingPromptly()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, (method, _) => method == "workspace/getSymbolCallEdges" ? null : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetSymbolCallEdgesAsync(Request with { BudgetMs = 60_000 }, cts.Token));
        clock.Stop();

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"waited {clock.Elapsed} after the caller cancelled");
    }

    private static Func<string, string> MethodNotFound(string method) =>
        id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}";

    /// <summary>A one-client Hands that answers each request with answer(method, line)(id), or not at all when that is null.</summary>
    private static Task ServeAsync(string pipeName, Func<string, string, Func<string, string>?> answer)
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
                if (answer(method, line) is { } reply) await writer.WriteLineAsync(reply(id));
            }
        });
    }
}
