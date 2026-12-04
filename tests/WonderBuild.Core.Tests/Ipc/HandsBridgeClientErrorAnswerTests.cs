using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Tests.Logging;

namespace WonderBuild.Core.Tests.Ipc;

/// <summary>An error answer from Hands keeps the caller's fallback but is logged with the editor's message, never dropped.</summary>
/// <remarks>Swaps the process-wide <see cref="Serilog.Log.Logger"/>, so it shares a collection with every test that does.</remarks>
[Collection(GlobalSerilogLoggerCollection.Name)]
public sealed class HandsBridgeClientErrorAnswerTests
{
    private const string Refusal = "Refused: '\\\\src\\\\A.cs' is outside the open workspace folders and not open in an editor.";

    [Fact]
    public async Task A_refused_batch_read_returns_no_files_and_logs_the_editors_reason()
    {
        string pipe = $"WonderBuildTest-{Guid.NewGuid():N}";
        _ = ServeAsync(pipe, method => method == "workspace/readFilesBatch"
            ? id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32603,\"message\":\"" + Refusal + "\"}}"
            : id => "{\"jsonrpc\":\"2.0\",\"id\":\"" + id + "\",\"error\":{\"code\":-32601,\"message\":\"Method not found: " + method + "\"}}");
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

    /// <summary>A one-client Hands that answers every request with answer(method)(id).</summary>
    private static Task ServeAsync(string pipeName, Func<string, Func<string, string>> answer) => Task.Run(async () =>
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
            await writer.WriteLineAsync(answer(method)(id));
        }
    });

    /// <summary>Collects warning messages; other tests may log meanwhile, so the assertion filters by method name.</summary>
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
