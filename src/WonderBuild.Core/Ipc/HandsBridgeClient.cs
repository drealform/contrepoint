using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Telemetry;

namespace WonderBuild.Core.Ipc;

[JsonRpcDispatcher]
public sealed partial class HandsBridgeClient : IEditorPeripheral, IEditorWorkspaceActions, IDiagnosticsSource, IWorkspaceProblemsSource, IAsyncDisposable
{
    private readonly NamedPipeBridgeClient _bridge;
    internal const string ActivateWindowMethod = "editor/activateWindow";

    public async Task<bool> SupportsWindowActivationAsync(CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return false;
        var response = await _bridge.SendCommandAsync<object, bool>(
            "editor/supportsWindowActivation", parameters: null, timeoutMs: 5000, ct: ct).ConfigureAwait(false);
        return response is { IsSuccess: true, Result: true };
    }

    /// <summary>How long the editor may take to bring its tab or pane forward (<c>editor/reveal</c>).</summary>
    internal const int RevealTimeoutMs = 2000;

    public async Task<bool> RevealEditorAsync(CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return false;
        var response = await _bridge.SendCommandAsync<object, bool>(
            "editor/reveal", new { deadlineMs = RevealTimeoutMs }, timeoutMs: RevealTimeoutMs + 500, ct: ct).ConfigureAwait(false);
        return response is { IsSuccess: true, Result: true };
    }

    /// <summary>
    /// How long the app waits for the editor to come forward. VS Code may raise itself with `code -r` under XWayland,
    /// which starts a process, even when the app has a token (stock VS Code takes none), so both cases wait the same.
    /// The editor is told this deadline and ends its own attempt before it: a raise after the app stepped aside would
    /// take the focus from whatever the user went to next.
    /// </summary>
    internal const int ActivateWindowTimeoutMs = 5000;

    public async Task<bool> ActivateWindowAsync(string? activationToken, CancellationToken ct = default)
    {
        if (activationToken != null) ArgumentException.ThrowIfNullOrWhiteSpace(activationToken);
        if (!_bridge.IsConnected) return false;
        const int deadlineMs = ActivateWindowTimeoutMs;
        object request = activationToken != null ? new { activationToken, deadlineMs } : new { deadlineMs };
        var response = await _bridge.SendCommandAsync<object, bool>(
            ActivateWindowMethod, request, timeoutMs: deadlineMs, ct: ct).ConfigureAwait(false);
        return response is { IsSuccess: true, Result: true };
    }

    /// <summary>
    /// How long the Brain waits for a command Hands runs in its edit queue (locate, apply, disarm, replaceSelection).
    /// INVARIANT: longer than Hands' EDIT_TIME_LIMIT_MS (30 s, editQueue.ts) plus the edit and save after it, so Hands'
    /// own answer, applied or not, arrives first; only a Hands that is stuck or gone leaves an apply unconfirmed.
    /// </summary>
    public const int DefaultEditCommandTimeoutMs = 45_000;

    /// <summary>The wait for an edit-queue command: <see cref="DefaultEditCommandTimeoutMs"/>, shorter only in tests.</summary>
    internal int EditCommandTimeoutMs { get; init; } = DefaultEditCommandTimeoutMs;

    /// <summary>
    /// How long past a call-edge request's <see cref="ArchCallEdgesRequest.BudgetMs"/> the Brain waits for Hands'
    /// answer: the host stops at its budget and answers with what it has, so only a stuck or gone Hands needs it.
    /// </summary>
    public const int DefaultCallEdgesWaitMarginMs = 4_000;

    /// <summary>The call-edge wait past the budget: <see cref="DefaultCallEdgesWaitMarginMs"/>, shorter only in tests.</summary>
    internal int CallEdgesWaitMarginMs { get; init; } = DefaultCallEdgesWaitMarginMs;
    private readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    public bool IsConnected => _bridge.IsConnected;

    public event Action<string, bool>? ConnectionStatusChanged;
    public event Action<string, int>? ActiveFileChanged;
    public event Action<MutationStatusEventPayload>? MutationStatusChanged;
    public event Action<MutationDisarmedEventPayload>? MutationDisarmed;
    public event Action? FocusRequested;
    public event Action? CloseRequested;

    /// <summary>The editor window is closing or switching folders (window/hostDetaching); its connection ends next.</summary>
    public event Action? HostDetaching;

    /// <summary>The editor pipe this client connects to (it changes when the Brain switches windows).</summary>
    public string PipeName => _bridge.PipeName;

    /// <summary>
    /// Decides during the handshake, before the connection is reported, whether this editor's workspace may be linked
    /// (the workspace info is null when the editor did not say). A refused editor is disconnected again and reported
    /// as not connected. Null: every editor is linked.
    /// </summary>
    public Func<WorkspaceInfoPayload?, bool>? AdmitWorkspace { get; set; }
    public event Action<ProblemsSummaryPayload>? ProblemsSummaryChanged;
    public event Action<LanguageIndexStatusPayload?>? LanguageIndexChanged;

    /// <inheritdoc/>
    public event Action<IReadOnlyList<string>>? DirtyFilesChanged;

    /// <summary>The editor's last project-index check; null before one arrives and after a disconnect.</summary>
    public LanguageIndexStatusPayload? LanguageIndex => _languageIndex;
    private volatile LanguageIndexStatusPayload? _languageIndex;

    /// <inheritdoc/>
    public bool UsagesOff => _usagesOff;
    private volatile bool _usagesOff;

    /// <inheritdoc/>
    public event Action<bool>? UsagesOffChanged;

    private void SetUsagesOff(bool off)
    {
        if (_usagesOff == off) return;
        _usagesOff = off;
        if (off) Serilog.Log.Warning("[USAGE EXCERPTS] Usage lookups kept running out of time: off until the editor connects again.");
        UsagesOffChanged?.Invoke(off);
    }

    public HandsBridgeClient(string pipeName = WonderBuild.Core.Configuration.BrainLaunchOptions.DefaultHandsPipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _bridge = new NamedPipeBridgeClient(pipeName);
        _bridge.NotificationReceived += HandleInboundNotification;
        _bridge.Disconnected += HandleBridgeDisconnected;
    }

    public IpcHealthSnapshot GetHealthSnapshot() => _bridge.GetHealthSnapshot();

    /// <summary>The connected editor; until one answers (or after it disconnects), the pre-WP1 VS Code assumption.</summary>
    public HostInfoPayload HostInfo { get; private set; } = HandsProtocol.LegacyVsCodeHost;

    public HostCapabilities HostCapabilities => HostInfo.Capabilities;

    /// <summary>
    /// What this app says about itself in <c>host/getInfo</c>: its version, protocol and process, so the editor can offer
    /// to reopen an app older than the extension.
    /// </summary>
    internal static HostInfoRequest DescribeApp() =>
        new(BuildInfo.GetVersion(), HandsProtocol.Version, Environment.ProcessId);

    /// <summary>
    /// Asks the editor what it is and can do. A Hands without the request (or one answering without capabilities) is
    /// the VS Code extension from before it, so the legacy assumption is kept. Only cancellation propagates.
    /// </summary>
    private async Task<HostInfoPayload> FetchHostInfoAsync(CancellationToken ct)
    {
        try
        {
            var res = await _bridge.SendCommandAsync<HostInfoRequest, HostInfoPayload>("host/getInfo", DescribeApp(), ct: ct).ConfigureAwait(false);
            if (res is { IsSuccess: true, Result: { HostKind: not null, Capabilities: not null } info })
            {
                var normalized = info with
                {
                    HostName = string.IsNullOrWhiteSpace(info.HostName) ? info.HostKind : info.HostName,
                    WorkspaceRoots = info.WorkspaceRoots ?? Array.Empty<string>()
                };
                Serilog.Log.Information(
                    "[IPC-Flow] Editor host: {HostName} {HostVersion} ({HostKind}), Hands {HandsVersion}, protocol {Protocol}, pid {Pid}, capabilities {@Capabilities}",
                    normalized.HostName, normalized.HostVersion, normalized.HostKind, normalized.HandsVersion, normalized.ProtocolVersion, normalized.Pid, normalized.Capabilities);
                if (normalized.ProtocolVersion > HandsProtocol.Version)
                {
                    Serilog.Log.Warning("[IPC-Flow] Hands speaks protocol {HandsProtocol}, newer than this Brain's {BrainProtocol}; update the Brain.",
                        normalized.ProtocolVersion, HandsProtocol.Version);
                }
                return normalized;
            }

            Serilog.Log.Information("[IPC-Flow] Hands did not describe its editor ({Reason}); assuming the VS Code extension with every feature.",
                res?.Error?.Message ?? "no host info in the answer");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[IPC-Flow] Asking Hands for its editor failed; assuming the VS Code extension with every feature.");
        }
        return HandsProtocol.LegacyVsCodeHost;
    }

    private void HandleBridgeDisconnected()
    {
        HostInfo = HandsProtocol.LegacyVsCodeHost;
        ConnectionStatusChanged?.Invoke("Peripheral host disconnected.", false);
        ProblemsSummaryChanged?.Invoke(new ProblemsSummaryPayload(0, 0));
        _languageIndex = null;
        LanguageIndexChanged?.Invoke(null);
        SetUsagesOff(false);
    }

    private void NotifyStatus(string message, bool isConnected)
    {
        ConnectionStatusChanged?.Invoke(message, isConnected);
    }

    public async Task StartAsync(int timeoutMs = 2500, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Serilog.Log.Information("[IPC-Flow] HandsBridgeClient.StartAsync entered. Timeout: {TimeoutMs}ms", timeoutMs);
        bool pipeOpened = false;

        try
        {
            NotifyStatus("Connecting to the editor...", false);

            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeCts.CancelAfter(timeoutMs);

            await _bridge.ConnectAsync(timeoutMs, handshakeCts.Token).ConfigureAwait(false);
            pipeOpened = true;

            HostInfo = await FetchHostInfoAsync(handshakeCts.Token).ConfigureAwait(false);

            if (AdmitWorkspace is { } admit)
            {
                var workspace = await GetWorkspaceInfoAsync(handshakeCts.Token).ConfigureAwait(false);
                if (!admit(workspace))
                {
                    Serilog.Log.Information("[IPC-Flow] Editor on '{Pipe}' ({Workspace}) not linked: it waits for the user to confirm the switch.",
                        _bridge.PipeName, workspace?.WorkspaceName ?? "no folder");
                    await _bridge.DisconnectAsync().ConfigureAwait(false);
                    // A window without a folder is not asked about, so no dialog waits for the user.
                    NotifyStatus(workspace is { HasWorkspace: true }
                        ? $"Not connected: waiting for you to confirm '{workspace.WorkspaceName}'."
                        : workspace == null
                            ? "Not connected: the editor did not say which folder it has open; trying again."
                            : "Not connected: the window has no folder open.", false);
                    return;
                }
            }

            var initialFile = await _bridge.SendCommandAsync<object, ActiveFileData>(
                "workspace/getActiveFile",
                parameters: null,
                ct: handshakeCts.Token).ConfigureAwait(false);

            if (initialFile is { IsSuccess: true, Result: { } initialDoc })
            {
                var fileName = Path.GetFileName(initialDoc.FilePath);
                var statusText = $"Linked to {HostInfo.HostName} | Active: {fileName} (v{initialDoc.Version})";
                ActiveFileChanged?.Invoke(initialDoc.FilePath, initialDoc.Version);
                NotifyStatus(statusText, true);
            }
            else
            {
                NotifyStatus($"Linked to {HostInfo.HostName} (no active editor).", true);
            }
        }
        catch (OperationCanceledException ex)
        {
            Serilog.Log.Warning(ex, "[IPC-Flow] Handshake timed out after {ElapsedMs}ms. Fallback to Standalone.", sw.ElapsedMilliseconds);
            await DropHalfOpenConnectionAsync().ConfigureAwait(false);
            NotifyStatus("Standalone Mode (Handshake Timeout)", false);
        }
        catch (TimeoutException ex) when (!pipeOpened)
        {
            // No editor serves the pipe yet: not an error. A timeout once the pipe opened (an editor that stopped
            // answering) is still logged as one below.
            Serilog.Log.Information("[IPC-Flow] No editor answered within {ElapsedMs}ms. Standalone until one connects.", sw.ElapsedMilliseconds);
            await DropHalfOpenConnectionAsync().ConfigureAwait(false);
            NotifyStatus($"Standalone Mode ({ex.Message})", false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[IPC-Flow] Handshake failed after {ElapsedMs}ms: {Message}. Fallback to Standalone.", sw.ElapsedMilliseconds, ex.Message);
            await DropHalfOpenConnectionAsync().ConfigureAwait(false);
            NotifyStatus($"Standalone Mode ({ex.Message})", false);
        }
    }

    /// <summary>
    /// A handshake that failed after the pipe opened leaves it open: closed here, so "Standalone" also means not
    /// connected (callers and the reconnect loop read <see cref="IsConnected"/>, and must not skip AdmitWorkspace).
    /// </summary>
    private async Task DropHalfOpenConnectionAsync()
    {
        try
        {
            await _bridge.DisconnectAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "[IPC-Flow] Closing the pipe after a failed handshake failed.");
        }
    }

    public async Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct = default)
    {
        if (!_bridge.IsConnected)
        {
            NotifyStatus("Cannot execute: Peripheral disconnected.", false);
            return false;
        }

        var res = await _bridge.SendCommandAsync<object, object>("editor/replaceSelection", new { text }, EditCommandTimeoutMs, ct).ConfigureAwait(false);
        if (res is { IsSuccess: true })
        {
            NotifyStatus($"Text replaced at {DateTime.Now:HH:mm:ss}", true);
            return true;
        }

        NotifyStatus($"Replace failed: {res?.Error?.Message ?? "Unknown error"}", true);
        return false;
    }

    internal bool DispatchNotificationForTesting(string actionOrMethod, JsonElement root)
        => DispatchInboundNotification(actionOrMethod, root, _jsonOptions);

    private void HandleInboundNotification(string actionOrMethod, JsonElement root)
    {
        if (!DispatchInboundNotification(actionOrMethod, root, _jsonOptions))
        {
            Serilog.Log.Warning("[IPC-Pipe] Unrecognized notification received: {Method}", actionOrMethod);
        }
    }

    [JsonRpcMethod("window/focusBrain", "FOCUS_BRAIN")]
    private void HandleFocusBrain() => FocusRequested?.Invoke();

    [JsonRpcMethod("window/closeBrain", "CLOSE_BRAIN")]
    private void HandleCloseBrain() => CloseRequested?.Invoke();

    internal const string CloseAnswerMethod = "window/closeAnswer";

    /// <inheritdoc/>
    public async Task AnswerCloseAsync(bool closing, CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return;
        try
        {
            // Hands may have stopped waiting (10 s) and gone; the answer is then lost, and the Brain does as the user chose.
            await _bridge.SendCommandAsync<object, bool>(CloseAnswerMethod, new { closing }, timeoutMs: 2000, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Warning(ex, "[IPC-Flow] The answer to the editor's close request was not delivered.");
        }
    }

    [JsonRpcMethod("window/hostDetaching")]
    private void HandleHostDetaching() => HostDetaching?.Invoke();

    /// <summary>Disconnects from the current editor (if any) and points the client at another window's pipe.</summary>
    public Task SwitchPipeAsync(string pipeName) => _bridge.RetargetAsync(pipeName);

    [JsonRpcMethod("workspace/activeFileChanged", "ACTIVE_FILE_CHANGED")]
    private void HandleActiveFileChanged(ActiveFileChangedPayload data)
    {
        if (data.FilePath != null)
        {
            ActiveFileChanged?.Invoke(data.FilePath, data.Version);
        }
    }

    [JsonRpcMethod("editor/mutationStatusChanged", "MUTATION_STATUS_CHANGED")]
    private void HandleMutationStatusChanged(MutationStatusEventPayload statusData)
    {
        MutationStatusChanged?.Invoke(statusData);
    }

    [JsonRpcMethod("editor/mutationDisarmed", "MUTATION_DISARMED")]
    private void HandleMutationDisarmed(MutationDisarmedEventPayload disarmEvent)
    {
        SystemHealthTelemetryStore.Instance.RecordMutationDisarmed(disarmEvent.MutationId, disarmEvent.Reason);
        MutationDisarmed?.Invoke(disarmEvent);
    }

    [JsonRpcMethod("workspace/problemsChanged")]
    private void HandleProblemsChanged(ProblemsSummaryPayload summary) => ProblemsSummaryChanged?.Invoke(summary);

    [JsonRpcMethod("workspace/dirtyFilesChanged")]
    private void HandleDirtyFilesChanged(DirtyFilesPayload payload) =>
        DirtyFilesChanged?.Invoke(payload?.Files ?? Array.Empty<string>());

    [JsonRpcMethod("workspace/languageIndexChanged")]
    private void HandleLanguageIndexChanged(LanguageIndexStatusPayload status)
    {
        _languageIndex = status;
        if (status.UnloadedProjects is { Count: > 0 } unloaded)
        {
            Serilog.Log.Warning("[LANGUAGE INDEX] {Unloaded} of {Total} {Language} projects are not loaded in the editor: {Projects}",
                unloaded.Count, status.ProjectCount, status.Language, unloaded);
        }
        LanguageIndexChanged?.Invoke(status);
    }

    /// <summary>The editor's reply to editor/navigateAndSelect (older editors may send none: then the request counts).</summary>
    private sealed record NavigateAndSelectReply(
        [property: System.Text.Json.Serialization.JsonPropertyName("success")] bool? Success,
        [property: System.Text.Json.Serialization.JsonPropertyName("navigatedLine")] int? NavigatedLine,
        [property: System.Text.Json.Serialization.JsonPropertyName("reason")] string? Reason);

    public async Task<bool> NavigateAndSelectAsync(
        string filePath,
        string searchAnchor,
        string? targetSymbol = null,
        bool isFullSymbol = false,
        string? action = "ReplaceBlock",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (!_bridge.IsConnected)
        {
            NotifyStatus("Cannot navigate: no editor is connected.", false);
            return false;
        }

        var payload = new NavigateAndSelectPayload(filePath, searchAnchor, targetSymbol, isFullSymbol, action);
        try
        {
            var res = await _bridge.SendCommandAsync<NavigateAndSelectPayload, NavigateAndSelectReply>("editor/navigateAndSelect", payload, ct).ConfigureAwait(false);
            // The editor answers { success, navigatedLine, reason }: a delivered request whose target was not found is a miss.
            if (res is { IsSuccess: true, Result.Success: false })
            {
                NotifyStatus(res.Result.Reason ?? $"Opened {Path.GetFileName(filePath)} but did not find the target.", true);
                return false;
            }
            if (res is { IsSuccess: true })
            {
                NotifyStatus(res.Result?.NavigatedLine is { } line
                    ? $"Navigated to {Path.GetFileName(filePath)}:{line}"
                    : $"Navigated to {Path.GetFileName(filePath)}", true);
                return true;
            }

            var errMsg = res?.Error?.Message ?? "Target not found";
            NotifyStatus($"Navigation failed: {errMsg}", true);
            return false;
        }
        catch (Exception ex)
        {
            NotifyStatus($"Navigation exception: {ex.Message}", false);
            return false;
        }
    }

    public async Task<bool> LocateMutationAsync(LocateMutationPayload payload, CancellationToken ct = default) =>
        (await LocateMutationWithTextAsync(payload, ct).ConfigureAwait(false)).Success;

    /// <summary>How long a read of the replaced code may take: the language server may still be starting.</summary>
    private const int ReadReplacedTextTimeoutMs = 10_000;

    public async Task<string?> ReadReplacedTextAsync(LocateMutationPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (!_bridge.IsConnected) return null;

        try
        {
            var res = await _bridge.SendCommandAsync<LocateMutationPayload, LocateMutationResultPayload>("editor/readReplacedText", payload, ReadReplacedTextTimeoutMs, ct).ConfigureAwait(false);
            if (res is { IsSuccess: true, Result: { Success: true } found }) return found.ReplacedText;
            // Not found, or an editor from before this command: Before/After waits for Arm & Locate.
            Serilog.Log.Debug("[IPC-Mutation] No replaced code read for '{MutationId}': {Reason}", payload.MutationId, res?.Error?.Message ?? "not found");
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Serilog.Log.Debug(ex, "[IPC-Mutation] Reading the replaced code of '{MutationId}' failed", payload.MutationId);
            return null;
        }
    }

    public async Task<LocateMutationResultPayload> LocateMutationWithTextAsync(LocateMutationPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (!_bridge.IsConnected)
        {
            NotifyStatus("Cannot locate mutation: Peripheral disconnected.", false);
            return new LocateMutationResultPayload(false, Reason: "The editor is not connected.");
        }

        try
        {
            var res = await _bridge.SendCommandAsync<LocateMutationPayload, LocateMutationResultPayload>("editor/locateMutation", payload, EditCommandTimeoutMs, ct).ConfigureAwait(false);
            if (MutationConflictException.IsConflict(res?.Error?.Message)) throw new MutationConflictException(res!.Error!.Message);
            // An editor from before the replaced text answers { success: true } alone: located, without it.
            if (res?.IsSuccess == true) return new LocateMutationResultPayload(true, res.Result?.ReplacedText);
            LogUnusableAnswer("editor/locateMutation", res?.Error?.Message);
            // The editor's reason (e.g. the anchor is no longer in the target symbol) goes to the user with the failure.
            return new LocateMutationResultPayload(false, Reason: string.IsNullOrWhiteSpace(res?.Error?.Message) ? "The editor gave no answer." : res!.Error!.Message);
        }
        catch (Exception ex) when (ex is not MutationConflictException)
        {
            Serilog.Log.Error(ex, "[IPC-Mutation] Exception locating mutation '{MutationId}'", payload.MutationId);
            return new LocateMutationResultPayload(false, Reason: ex is OperationCanceledException or TimeoutException
                ? "The editor did not answer in time."
                : ex.Message);
        }
    }

    public async Task<ApplyMutationResultPayload> ApplyMutationAsync(LocateMutationPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (!_bridge.IsConnected)
        {
            NotifyStatus("Cannot apply mutation: Peripheral disconnected.", false);
            return new ApplyMutationResultPayload(
                Success: false,
                WasReverted: false,
                FailureStage: "Connection",
                Reason: "IDE peripheral is disconnected.");
        }

        try
        {
            var res = await _bridge.SendCommandAsync<LocateMutationPayload, ApplyMutationResultPayload>("editor/applyMutation", payload, EditCommandTimeoutMs, ct).ConfigureAwait(false);
            if (res is { IsSuccess: true, Result: { } resultPayload })
            {
                return resultPayload;
            }

            if (res is { IsSuccess: true })
            {
                // An answer without a result says nothing about the edit; it is never reported as applied.
                return new ApplyMutationResultPayload(
                    Success: false,
                    WasReverted: false,
                    FailureStage: "RpcError",
                    Reason: "The IDE returned no apply result, so whether the edit was applied is unknown.");
            }

            return new ApplyMutationResultPayload(
                Success: false,
                WasReverted: false,
                FailureStage: "RpcError",
                Reason: res?.Error?.Message ?? "Direct apply RPC command failed.");
        }
        catch (TimeoutException ex)
        {
            // Hands may still finish the edit: the change keeps its arm token, so Hands' late status event can settle it.
            Serilog.Log.Warning(ex, "[IPC-Mutation] Hands did not answer the apply of '{MutationId}' in time", payload.MutationId);
            return new ApplyMutationResultPayload(
                Success: false,
                WasReverted: false,
                FailureStage: ApplyFailureStages.Unconfirmed,
                Reason: "Not confirmed by the editor: it did not answer in time. If it applied the change, the change shows as applied once the editor reports it; otherwise check the file before applying again.");
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[IPC-Mutation] Exception applying mutation '{MutationId}'", payload.MutationId);
            return new ApplyMutationResultPayload(
                Success: false,
                WasReverted: false,
                FailureStage: "Exception",
                Reason: ex.Message);
        }
    }

    public async Task<bool> DisarmMutationAsync(DisarmMutationPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (!_bridge.IsConnected)
        {
            return false;
        }

        try
        {
            var res = await _bridge.SendCommandAsync<DisarmMutationPayload, object>("editor/disarmMutation", payload, EditCommandTimeoutMs, ct).ConfigureAwait(false);
            if (res?.IsSuccess == true) return true;
            LogUnusableAnswer("editor/disarmMutation", res?.Error?.Message);
            return false;
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[IPC-Mutation] Exception disarming mutation '{MutationId}'", payload.MutationId);
            return false;
        }
    }

    /// <summary>
    /// INVARIANT: an editor answer the Brain cannot use (an error, or no result) is never dropped silently. Callers
    /// still fall back to empty or false, but the log says why (a refused path, an unknown method, a failed read).
    /// </summary>
    private static void LogUnusableAnswer(string method, string? editorError) =>
        Serilog.Log.Warning("[IPC] {Method}: the editor answered without a usable result: {Error}", method, editorError ?? "no result");

    private const int SymbolMapTimeoutMs = 120_000;

    public async Task<WorkspaceSymbolMapPayload?> GetWorkspaceSymbolMapAsync(int maxFiles = WorkspaceOutlineLimits.MaxFiles, IReadOnlyList<string>? customExcludes = null, IReadOnlyList<string>? activeReferenceRuleIds = null, IReadOnlyList<string>? scopePatterns = null, int? maxListedFilesPerFolder = null, CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return null;

        try
        {
            // A cold language server (a window just opened or reloaded) can take well over 30s to outline a large
            // workspace; a disconnect still fails the request at once, and the caller can cancel.
            // A Hands without scope ordering ignores scopePatterns and keeps plain path order; one without the fold
            // setting ignores maxListedFilesPerFolder and folds at 500.
            var res = await _bridge.SendCommandAsync<WorkspaceSymbolMapRequest, WorkspaceSymbolMapPayload>(
                "workspace/getSymbolMap",
                BuildSymbolMapRequest(maxFiles, customExcludes, activeReferenceRuleIds, scopePatterns, maxListedFilesPerFolder),
                SymbolMapTimeoutMs,
                ct).ConfigureAwait(false);

            if (res is not { IsSuccess: true, Result: { } map })
            {
                LogUnusableAnswer("workspace/getSymbolMap", res?.Error?.Message);
                return null;
            }
            if (WorkspaceOutlineLimits.CutNotice(map, maxFiles, scopePatterns) is { } cut) Serilog.Log.Warning("[IPC] {Notice}", cut);
            return map;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Error(ex, "[IPC] Failed to query workspace symbols via LSP.");
            throw;
        }
    }

    /// <summary>
    /// The <c>workspace/getSymbolMap</c> request: no scopes and no fold limit (or one that is not positive) are sent
    /// as absent, so the editor keeps plain path order and its own limit.
    /// </summary>
    private static WorkspaceSymbolMapRequest BuildSymbolMapRequest(
        int maxFiles, IReadOnlyList<string>? customExcludes, IReadOnlyList<string>? activeReferenceRuleIds,
        IReadOnlyList<string>? scopePatterns, int? maxListedFilesPerFolder) =>
        new(maxFiles, customExcludes, activeReferenceRuleIds,
            scopePatterns is { Count: > 0 } ? scopePatterns : null,
            maxListedFilesPerFolder is > 0 ? maxListedFilesPerFolder : null);

    public async Task<IReadOnlyList<(string FilePath, string Content)>> ReadFilesBatchAsync(
        IEnumerable<string> filePaths,
        CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return Array.Empty<(string, string)>();

        try
        {
            var res = await _bridge.SendCommandAsync<object, JsonElement>(
                "workspace/readFilesBatch",
                new { filePaths },
                ct).ConfigureAwait(false);

            if (res is { IsSuccess: true, Result: { ValueKind: JsonValueKind.Object } resultElem } &&
                resultElem.TryGetProperty("files", out var filesProp) &&
                filesProp.ValueKind == JsonValueKind.Array)
            {
                var list = new List<(string, string)>();
                foreach (var item in filesProp.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object &&
                        item.TryGetProperty("filePath", out var pathProp) &&
                        item.TryGetProperty("content", out var contentProp))
                    {
                        var path = pathProp.GetString();
                        var content = contentProp.GetString();
                        if (!string.IsNullOrEmpty(path) && content != null)
                        {
                            list.Add((path!, content!));
                        }
                    }
                }
                return list;
            }

            LogUnusableAnswer("workspace/readFilesBatch", res?.Error?.Message);
            return Array.Empty<(string, string)>();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Error(ex, "[IPC] Failed to read files in batch.");
            throw;
        }
    }

    public async Task<IReadOnlyList<WorkspaceKnowledgeFile>> GetWorkspaceKnowledgeAsync(CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return Array.Empty<WorkspaceKnowledgeFile>();

        try
        {
            var res = await _bridge.SendCommandAsync<object, WorkspaceKnowledgePayload>(
                "workspace/getKnowledge",
                parameters: null,
                ct: ct).ConfigureAwait(false);

            if (res is { IsSuccess: true, Result: { Files: { } files } }) return files;
            LogUnusableAnswer("workspace/getKnowledge", res?.Error?.Message);
            return Array.Empty<WorkspaceKnowledgeFile>();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[IPC] Failed to query workspace knowledge from Hands peripheral.");
            return Array.Empty<WorkspaceKnowledgeFile>();
        }
    }

    /// <summary>
    /// Throws when Hands is disconnected or reports an error, so the caller decides how an enrichment failure is surfaced.
    /// </summary>
    public async Task<ReferenceExcerptsPayload> GetReferenceExcerptsAsync(ReferenceExcerptsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_bridge.IsConnected) throw new InvalidOperationException("Hands peripheral is not connected.");

        var res = await _bridge.SendCommandAsync<ReferenceExcerptsRequest, ReferenceExcerptsPayload>("workspace/findReferenceExcerpts", request, ct).ConfigureAwait(false);
        // A peripheral without the method (an older Hands, the simulator) can answer with an object that has no lists.
        if (res is { IsSuccess: true, Result: { } payload })
        {
            SetUsagesOff(payload.UsagesOff);
            return new ReferenceExcerptsPayload(
                payload.Excerpts ?? Array.Empty<ReferenceExcerpt>(),
                payload.UnresolvedSymbols ?? Array.Empty<string>(),
                payload.SkippedFiles ?? Array.Empty<string>(),
                payload.LanguageIndex,
                payload.NotCheckedSymbols,
                payload.MoreUsages,
                payload.UsagesOff);
        }

        // An editor without the request (an older Hands) looks nothing up: not a failure the user could retry.
        if (res?.Error?.Code == -32601) throw new NotSupportedException("The editor does not look up usages (workspace/findReferenceExcerpts).");
        throw new InvalidOperationException($"Hands could not resolve references: {res?.Error?.Message ?? "empty response"}.");
    }

    /// <summary>
    /// Hands' call edges for the request's targets. The wait is the request's budget plus
    /// <see cref="CallEdgesWaitMarginMs"/>, not the generic IPC timeout, and <paramref name="ct"/> ends it at once.
    /// The bridge protocol has no message that cancels a request in flight: after a cancelled or timed-out wait Hands
    /// keeps working only until the request's own budget is spent, and its late answer is dropped. A budget Hands runs
    /// out of, a wait that times out, an error answer and a disconnected bridge all come back <see cref="ArchCallEdgesPayload.Truncated"/>,
    /// with the targets not resolved in <see cref="ArchCallEdgesPayload.SkippedTargets"/>.
    /// </summary>
    public async Task<ArchCallEdgesPayload> GetSymbolCallEdgesAsync(ArchCallEdgesRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Targets.Count == 0)
        {
            return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
        }
        if (!_bridge.IsConnected)
        {
            // Not "no edges": nobody was asked, so nothing is known about any target.
            return Unanswered(request);
        }

        int budgetMs = request.BudgetMs > 0 ? request.BudgetMs : ArchCallEdgesRequest.DefaultBudgetMs;
        var sent = request.BudgetMs == budgetMs ? request : request with { BudgetMs = budgetMs };

        try
        {
            var res = await _bridge.SendCommandAsync<ArchCallEdgesRequest, ArchCallEdgesPayload>(
                "workspace/getSymbolCallEdges",
                sent,
                budgetMs + CallEdgesWaitMarginMs,
                ct).ConfigureAwait(false);

            if (res is { IsSuccess: true, Result: { } payload })
            {
                return new ArchCallEdgesPayload(
                    payload.Edges ?? Array.Empty<ArchCallEdge>(),
                    payload.UnresolvedTargets ?? Array.Empty<string>())
                {
                    Truncated = payload.Truncated,
                    SkippedTargets = payload.SkippedTargets ?? Array.Empty<string>()
                };
            }

            if (res?.Error?.Code == -32601)
            {
                Serilog.Log.Debug("[IPC] Connected Hands predates workspace/getSymbolCallEdges; falling back to L1-Lite.");
                return new ArchCallEdgesPayload(Array.Empty<ArchCallEdge>(), Array.Empty<string>());
            }

            Serilog.Log.Warning("[IPC] workspace/getSymbolCallEdges returned error: {Error}", res?.Error?.Message ?? "empty response");
            return Unanswered(request);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Warning(ex, "[IPC] Failed to query symbol call edges from Hands; falling back to L1-Lite.");
            return Unanswered(request);
        }
    }

    /// <summary>No edges and every target skipped: Hands did not answer, so nothing is known about any target.</summary>
    private static ArchCallEdgesPayload Unanswered(ArchCallEdgesRequest request) =>
        new(Array.Empty<ArchCallEdge>(), Array.Empty<string>())
        {
            Truncated = true,
            SkippedTargets = request.Targets.Select(t => $"{t.FilePath}:{t.SymbolPath}").ToList()
        };

    public async Task<DiagnosticsPayload> GetDiagnosticsAsync(DiagnosticsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_bridge.IsConnected) throw new InvalidOperationException("Hands peripheral is not connected.");

        var res = await _bridge.SendCommandAsync<DiagnosticsRequest, DiagnosticsPayload>("workspace/getDiagnostics", request, ct).ConfigureAwait(false);
        if (res is { IsSuccess: true, Result: { } payload }) return new DiagnosticsPayload(payload.Errors ?? Array.Empty<WorkspaceDiagnostic>());

        throw new InvalidOperationException($"Hands could not report diagnostics: {res?.Error?.Message ?? "empty response"}.");
    }

    public async Task<ProblemsPayload> GetProblemsAsync(ProblemsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_bridge.IsConnected) throw new InvalidOperationException("Hands peripheral is not connected.");

        var res = await _bridge.SendCommandAsync<ProblemsRequest, ProblemsPayload>("workspace/getProblems", request, ct).ConfigureAwait(false);
        if (res is { IsSuccess: true, Result: { } payload }) return new ProblemsPayload(payload.Problems ?? Array.Empty<WorkspaceProblem>());

        throw new InvalidOperationException($"Hands could not report problems: {res?.Error?.Message ?? "empty response"}.");
    }

    public async Task<bool> RestartLanguageServerAsync(CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return false;
        var res = await _bridge.SendCommandAsync<object, bool>("workspace/restartLanguageServer", parameters: null, ct: ct).ConfigureAwait(false);
        return res is { IsSuccess: true, Result: true };
    }

    public async Task<IReadOnlyList<string>> ListDirtyFilesAsync(CancellationToken ct = default)
    {
        var res = await SendWorkspaceActionAsync<object, DirtyFilesPayload>("workspace/listDirtyFiles", null, ct).ConfigureAwait(false);
        return res.Files ?? Array.Empty<string>();
    }

    public async Task<IReadOnlyList<string>> SaveAllAsync(CancellationToken ct = default)
    {
        var res = await SendWorkspaceActionAsync<object, SaveAllResultPayload>("workspace/saveAll", null, ct).ConfigureAwait(false);
        return res.RemainingDirty ?? Array.Empty<string>();
    }

    public async Task ShowCommitChangesAsync(ShowCommitChangesPayload payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        await SendWorkspaceActionAsync<ShowCommitChangesPayload, object>("scm/showCommitChanges", payload, ct).ConfigureAwait(false);
    }

    private async Task<TResult> SendWorkspaceActionAsync<TParams, TResult>(string method, TParams? payload, CancellationToken ct)
        where TResult : class
    {
        if (!_bridge.IsConnected) throw new InvalidOperationException("The editor is not connected.");

        var res = await _bridge.SendCommandAsync<TParams, TResult>(method, payload, ct).ConfigureAwait(false);
        if (res is not { IsSuccess: true })
        {
            throw new InvalidOperationException($"The editor could not run {method}: {res?.Error?.Message ?? "no answer"}");
        }

        return res.Result ?? throw new InvalidOperationException($"The editor returned no result for {method}.");
    }

    public async Task<WorkspaceInfoPayload?> GetWorkspaceInfoAsync(CancellationToken ct = default)
    {
        if (!_bridge.IsConnected) return null;

        try
        {
            var res = await _bridge.SendCommandAsync<object, WorkspaceInfoPayload>(
                "workspace/getWorkspaceInfo",
                parameters: null,
                ct: ct).ConfigureAwait(false);

            if (res is { IsSuccess: true, Result: { } info }) return info;
            LogUnusableAnswer("workspace/getWorkspaceInfo", res?.Error?.Message);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Error(ex, "[IPC] Unexpected exception in GetWorkspaceInfoAsync");
            return null;
        }
    }

    public async Task<ActiveFileData?> GetActiveEditorContextAsync(CancellationToken ct = default)
    {
        if (!_bridge.IsConnected)
        {
            Serilog.Log.Debug("[IPC] GetActiveEditorContextAsync skipped: peripheral is not connected.");
            return null;
        }

        try
        {
            var res = await _bridge.SendCommandAsync<object, ActiveFileData>("workspace/getActiveFile", parameters: null, ct: ct).ConfigureAwait(false);
            if (res is { IsSuccess: true, Result: { } activeDoc })
            {
                return activeDoc;
            }

            Serilog.Log.Warning("[IPC] workspace/getActiveFile returned unsuccessful response: {Error}", res?.Error?.Message ?? "Empty payload");
            return null;
        }
        catch (InvalidOperationException ex)
        {
            Serilog.Log.Debug("[IPC] Peripheral disconnected during active file query: {Message}", ex.Message);
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Serilog.Log.Error(ex, "[IPC] Unexpected exception in GetActiveEditorContextAsync");
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _bridge.NotificationReceived -= HandleInboundNotification;
        _bridge.Disconnected -= HandleBridgeDisconnected;
        await _bridge.DisposeAsync().ConfigureAwait(false);
    }
}
