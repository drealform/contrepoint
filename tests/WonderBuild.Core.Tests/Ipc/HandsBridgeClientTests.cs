using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Models;
using WonderBuild.Core.Tests.Logging;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>Disconnected fallbacks and unconfirmed apply timeout against a scripted Hands on a real pipe.</summary>
public sealed class HandsBridgeClientTests
{
    [Fact]
    public async Task DisconnectedOperations_DoNotThrowAndReturnSafeFallbacks()
    {
        string? lastStatus = null;
        await using var controller = new HandsBridgeClient("wbt-none-" + Guid.NewGuid().ToString("N")[..12]);
        controller.ConnectionStatusChanged += (msg, _) => lastStatus = msg;

        Assert.False(controller.IsConnected);
        Assert.Null(await controller.GetActiveEditorContextAsync(CancellationToken.None));
        Assert.False(await controller.ReplaceSelectionAsync("text", CancellationToken.None));
        Assert.NotNull(lastStatus);
        Assert.False(await controller.NavigateAndSelectAsync("test.cs", "anchor", ct: CancellationToken.None));
    }

    [Fact]
    public async Task AnApplyHandsDoesNotAnswerInTime_IsUnconfirmed_NotAFailedApply()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, method => method is "host/getInfo" or "workspace/getActiveFile" ? MethodNotFound(method) : null);
        await using var client = new HandsBridgeClient(pipe) { EditCommandTimeoutMs = 150 };
        await client.StartAsync(timeoutMs: 5000);

        var result = await client.ApplyMutationAsync(new LocateMutationPayload("m1", @"C:\Work\A.cs", MutationAction.ReplaceBlock));

        Assert.False(result.Success);
        Assert.Equal(ApplyFailureStages.Unconfirmed, result.FailureStage);
        Assert.False(result.WasReverted);
    }

    [Fact]
    public async Task ALocateTheEditorCannotDo_CarriesTheEditorsReason()
    {
        const string Reason = "Surgical anchor not found inside target symbol 'X' (lines 7-644).";
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = ServeAsync(pipe, method => method == "editor/locateMutation"
            ? id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32603,\"message\":\"" + Reason + "\"}}"
            : MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        var result = await client.LocateMutationWithTextAsync(new LocateMutationPayload("m1", @"C:\Work\A.cs", MutationAction.ReplaceBlock));

        Assert.False(result.Success);
        Assert.Equal(Reason, result.Reason);
    }

    [Fact]
    public async Task ALocateWhileDisconnected_SaysTheEditorIsNotConnected()
    {
        await using var client = new HandsBridgeClient("wbt-none-" + Guid.NewGuid().ToString("N")[..12]);

        var result = await client.LocateMutationWithTextAsync(new LocateMutationPayload("m1", @"C:\Work\A.cs", MutationAction.ReplaceBlock));

        Assert.False(result.Success);
        Assert.Equal("The editor is not connected.", result.Reason);
    }

    internal static Func<string, string> MethodNotFound(string method) =>
        id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}";

    internal static Task ServeAsync(string pipeName, Func<string, Func<string, string>?> answer)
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
                if (answer(method) is { } reply) await writer.WriteLineAsync(reply(id));
            }
        });
    }
}

/// <summary>An error answer from Hands keeps the caller's fallback but is logged with the editor's message, never dropped.</summary>
/// <remarks>Swaps the process-wide <see cref="Serilog.Log.Logger"/>, so it shares a collection with every test that does.</remarks>
[Collection(GlobalSerilogLoggerCollection.Name)]
public sealed class HandsBridgeClientErrorAnswerTests
{
    private const string Refusal = "Refused: '\\\\src\\\\A.cs' is outside the open workspace folders and not open in an editor.";

    [Fact]
    public async Task A_refused_batch_read_returns_no_files_and_logs_the_editors_reason()
    {
        string pipe = $"wbt-{Guid.NewGuid():N}"[..16];
        _ = HandsBridgeClientTests.ServeAsync(pipe, method => method == "workspace/readFilesBatch"
            ? id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32603,\"message\":\"" + Refusal + "\"}}"
            : HandsBridgeClientTests.MethodNotFound(method));
        await using var client = new HandsBridgeClient(pipe);
        await client.StartAsync(timeoutMs: 5000);

        var warnings = new WarningCollector();
        var previousLogger = Serilog.Log.Logger;
        Serilog.Log.Logger = new Serilog.LoggerConfiguration().WriteTo.Sink(warnings).CreateLogger();
        IReadOnlyList<(string FilePath, string Content)> files;
        try
        {
            files = await client.ReadFilesBatchAsync(new[] { "src/A.cs" });
        }
        finally
        {
            Serilog.Log.Logger = previousLogger;
        }

        Assert.Empty(files);
        Assert.Contains(warnings.Messages, m => m.Contains("workspace/readFilesBatch", StringComparison.Ordinal)
            && m.Contains("outside the open workspace folders", StringComparison.Ordinal));
    }

    private sealed class WarningCollector : Serilog.Core.ILogEventSink
    {
        private readonly List<string> _messages = new();

        public IReadOnlyList<string> Messages
        {
            get { lock (_messages) return _messages.ToList(); }
        }

        public void Emit(Serilog.Events.LogEvent logEvent)
        {
            if (logEvent.Level < Serilog.Events.LogEventLevel.Warning) return;
            lock (_messages) _messages.Add(logEvent.RenderMessage());
        }
    }
}
