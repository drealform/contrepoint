using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace WonderBuild.Core.Ipc;

public sealed class SimulatedHandsServer : IAsyncDisposable
{
    private readonly string _pipeName;
    private NamedPipeServerStream? _pipeServer;
    private readonly TaskCompletionSource _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? _serverCts;

    public SimulatedHandsServer(string pipeName = WonderBuild.Core.Configuration.BrainLaunchOptions.DefaultHandsPipeName)
    {
        _pipeName = pipeName;
    }

    public async Task StartAsync()
    {
        _serverCts = new CancellationTokenSource();
        _ = Task.Run(() => ServerLoopAsync(_serverCts.Token));
        await _readyTcs.Task.ConfigureAwait(false);
    }

    private static string ResolveSampleFilePath()
    {
        var currentDir = new DirectoryInfo(AppContext.BaseDirectory);
        while (currentDir != null)
        {
            var candidate = Path.Combine(currentDir.FullName, "src", "WonderBuild.Core", "Sample", "OrderProcessingService.cs");
            if (File.Exists(candidate)) return candidate;

            var directCandidate = Path.Combine(currentDir.FullName, "WonderBuild.Core", "Sample", "OrderProcessingService.cs");
            if (File.Exists(directCandidate)) return directCandidate;

            currentDir = currentDir.Parent;
        }

        throw new FileNotFoundException("SimulatedHandsServer could not locate OrderProcessingService.cs in the repository tree.");
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        try
        {
            Serilog.Log.Information("[SimulatedHands] Pre-resolving sample file before opening pipe...");
            var samplePath = ResolveSampleFilePath();
            var content = File.Exists(samplePath) ? await File.ReadAllTextAsync(samplePath, ct).ConfigureAwait(false) : "// Sample file missing";
            var lines = content.Split('\n');
            Serilog.Log.Information("[SimulatedHands] Pre-resolved '{Path}' ({Count} lines).", samplePath, lines.Length);

            _pipeServer = new NamedPipeServerStream(
                _pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            _readyTcs.TrySetResult();

            Serilog.Log.Information("[SimulatedHands] Waiting for client pipe connection...");
            await _pipeServer.WaitForConnectionAsync(ct).ConfigureAwait(false);
            Serilog.Log.Information("[SimulatedHands] Brain connected to SimulatedHands pipe.");

            using var reader = new StreamReader(_pipeServer, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(_pipeServer, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };

            // Emitting initial active file as JSON-RPC 2.0 notification
            var initialNotification = new JsonRpcNotification<object>(
                "workspace/activeFileChanged",
                new { filePath = samplePath, version = 1 });

            var notifJson = JsonSerializer.Serialize(initialNotification);
            Serilog.Log.Information("[SimulatedHands] Sending initial notification: {Payload}", notifJson);
            await writer.WriteLineAsync(notifJson).ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested && _pipeServer.IsConnected)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null)
                {
                    Serilog.Log.Information("[SimulatedHands] Pipe reached EOF. Client disconnected.");
                    break;
                }

                if (string.IsNullOrWhiteSpace(line)) continue;

                string id = string.Empty;
                string? method = null;

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    id = root.TryGetProperty("id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
                    method = root.TryGetProperty("method", out var methodProp) ? methodProp.GetString() : null;

                    object responseObj = method switch
                    {
                        "workspace/getActiveFile" or "GET_ACTIVE_FILE" => new JsonRpcResponse<ActiveFileData>(
                            JsonRpc: "2.0",
                            Id: id,
                            Result: new ActiveFileData(
                                FilePath: samplePath,
                                Version: 1,
                                CursorLine: Math.Min(18, lines.Length - 1),
                                CursorCharacter: 12,
                                SelectedText: string.Empty,
                                TotalLines: lines.Length,
                                Content: content
                            )
                        ),

                        "workspace/readFile" or "READ_FILE" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new { filePath = samplePath, version = 1, content }),

                        "workspace/readFilesBatch" or "READ_FILES_BATCH" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new
                            {
                                files = new[]
                                {
                                    new { filePath = samplePath, content }
                                }
                            }),

                        // AST outlines retain true Language Server ground-truth line spans
                        "workspace/getSymbolMap" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new
                            {
                                outlines = new[]
                                {
                                    new
                                    {
                                        filePath = samplePath,
                                        symbols = new[]
                                        {
                                            new
                                            {
                                                name = "OrderProcessingService",
                                                kind = "class",
                                                startLine = 9,
                                                endLine = 48,
                                                children = new[]
                                                {
                                                    new { name = "ExecuteOrderBatchAsync", kind = "method", startLine = 15, endLine = 43 },
                                                    new { name = "DispatchToPaymentGatewayAsync", kind = "method", startLine = 45, endLine = 48 }
                                                }
                                            }
                                        }
                                    }
                                }
                            }),

                        // 1. Anchor & Symbol-scoped navigation
                        "editor/navigateAndSelect" => HandleNavigateAndSelect(root, id),

                        // 2. Locate mutation with exact anchors and simulated auto-advance flow
                        "editor/locateMutation" => HandleLocateMutation(root, id, samplePath, writer, ct),
                        "editor/applyMutation" or "APPLY_MUTATION" => HandleLocateMutation(root, id, samplePath, writer, ct),

                        "editor/replaceSelection" or "REPLACE_SELECTION" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new { newText = "Replaced" }),

                        // The sample workspace has no language server: no usages and no errors, in the shapes Hands sends.
                        "workspace/findReferenceExcerpts" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new { excerpts = Array.Empty<object>(), unresolvedSymbols = Array.Empty<string>() }),
                        "workspace/getSymbolCallEdges" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new { edges = Array.Empty<object>(), unresolvedTargets = Array.Empty<string>(), truncated = false, skippedTargets = Array.Empty<string>() }),
                        "workspace/getDiagnostics" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new { errors = Array.Empty<object>() }),

                        // The simulator has no editor window: nothing to highlight, no diff view, no problems list.
                        "host/getInfo" => new JsonRpcResponse<object>(
                            "2.0", id, Result: HandsProtocol.LegacyVsCodeHost with
                            {
                                HostKind = "simulator",
                                HostName = "Simulated Hands",
                                ProtocolVersion = HandsProtocol.Version,
                                Pid = Environment.ProcessId,
                                WorkspaceName = "WonderBuild.SampleWorkspace",
                                WorkspaceRoots = new[] { Path.GetDirectoryName(samplePath) ?? AppContext.BaseDirectory },
                                Capabilities = new HostCapabilities(
                                    Decorations: false,
                                    DiffView: false,
                                    ReliableSaveSignal: true,
                                    ProblemsPush: false,
                                    DiagnosticsForUnopenedFiles: true,
                                    WindowReload: false,
                                    ClipboardPaste: false)
                            }),

                        "workspace/getWorkspaceInfo" => new JsonRpcResponse<object>(
                            "2.0", id, Result: new
                            {
                                hasWorkspace = true,
                                rootPath = Path.GetDirectoryName(samplePath) ?? AppContext.BaseDirectory,
                                workspaceName = "WonderBuild.SampleWorkspace"
                            }),

                        _ => new JsonRpcResponse<object>("2.0", id, Result: new { success = true })
                    };

                    var responseJson = JsonSerializer.Serialize(responseObj);
                    await writer.WriteLineAsync(responseJson).ConfigureAwait(false);
                    await writer.FlushAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "[SimulatedHands] Error handling method '{Method}'.", method);
                    var errResponse = JsonSerializer.Serialize(new JsonRpcResponse<object>(
                        "2.0", id, Error: new JsonRpcError(-32603, ex.Message)));
                    await writer.WriteLineAsync(errResponse).ConfigureAwait(false);
                    await writer.FlushAsync(ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            Serilog.Log.Information("[SimulatedHands] Server loop canceled.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[SimulatedHands] Fatal exception in ServerLoopAsync.");
            _readyTcs.TrySetException(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _serverCts?.Cancel();
        _serverCts?.Dispose();
        if (_pipeServer != null) await _pipeServer.DisposeAsync().ConfigureAwait(false);
    }

    private static JsonRpcResponse<object> HandleNavigateAndSelect(JsonElement root, string id)
    {
        var paramsProp = root.TryGetProperty("params", out var p) ? p : default;
        var file = paramsProp.TryGetProperty("filePath", out var fp) ? fp.GetString() : "unknown";
        var symbol = paramsProp.TryGetProperty("targetSymbol", out var ts) ? ts.GetString() : "(none)";
        var anchor = paramsProp.TryGetProperty("searchAnchor", out var sa) ? sa.GetString() : "";
        var action = paramsProp.TryGetProperty("action", out var act) ? act.GetString() : "ReplaceBlock";

        Serilog.Log.Information(
            "[SimulatedHands] -> 'editor/navigateAndSelect' received: File='{File}', Action={Action}, Symbol={Symbol}, Anchor='{Anchor}'",
            Path.GetFileName(file), action, symbol, anchor);

        return new JsonRpcResponse<object>("2.0", id, Result: new { success = true });
    }

    private static JsonRpcResponse<object> HandleLocateMutation(
        JsonElement root,
        string id,
        string defaultFile,
        StreamWriter writer,
        CancellationToken ct)
    {
        var paramsProp = root.TryGetProperty("params", out var p) ? p : default;
        var mutationId = paramsProp.TryGetProperty("mutationId", out var mid) ? mid.GetString() : "unknown";
        var action = paramsProp.TryGetProperty("action", out var act) ? act.GetString() : "ReplaceBlock";
        var symbol = paramsProp.TryGetProperty("targetSymbol", out var ts) ? ts.GetString() : "(none)";
        var isFullSymbol = paramsProp.TryGetProperty("isFullSymbol", out var ifs) && ifs.GetBoolean();
        var anchor = paramsProp.TryGetProperty("anchor", out var anc) ? anc.GetString() : "";
        var endAnchor = paramsProp.TryGetProperty("endAnchor", out var ea) ? ea.GetString() : "";

        Serilog.Log.Information(
            "[SimulatedHands] -> 'editor/locateMutation' received: ID='{Id}', Action={Action}, Symbol={Symbol}, IsFull={IsFull}, Anchor='{Anchor}', EndAnchor='{EndAnchor}'",
            mutationId, action, symbol, isFullSymbol, anchor, endAnchor);

        // Simulate developer paste and 4-second auto-advance cycle
        _ = Task.Run(async () =>
        {
            await Task.Delay(4000, ct).ConfigureAwait(false);

            var statusEvent = new JsonRpcNotification<object>(
                "editor/mutationStatusChanged",
                new MutationStatusEventPayload(
                    MutationId: mutationId ?? string.Empty,
                    State: WonderBuild.Core.Models.MutationState.Applied,
                    FilePath: defaultFile,
                    Reason: "Simulated 4s auto-advance"
                ));

            var eventJson = JsonSerializer.Serialize(statusEvent);
            Serilog.Log.Information("[SimulatedHands] <- Firing notification 'editor/mutationStatusChanged' (Applied) for '{Id}'", mutationId);

            try
            {
                await writer.WriteLineAsync(eventJson).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Ignore disconnects during simulation
            }
        }, ct);

        return new JsonRpcResponse<object>("2.0", id, Result: new { success = true });
    }
}