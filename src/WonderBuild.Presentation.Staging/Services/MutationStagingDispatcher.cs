using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Ipc.Contracts;
using WonderBuild.Core.Models;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Staging.Services;

public interface IMutationStagingDispatcher
{
    /// <param name="baselines">The task's change baselines: the item's copy goes with it to the editor.</param>
    /// <exception cref="MutationConflictException">The editor refused: the code the change replaces was edited since.</exception>
    /// <param name="bringEditorForward">False leaves the editor behind the app (the Arm Chain arms the next change while the user reads it).</param>
    /// <returns>Whether it was located, with the code it replaces as the editor found it when the editor sends it.</returns>
    Task<LocateMutationResultPayload> StageAndLocateAsync(MutationItemState item, Guid armSessionToken, FileBaselineStore? baselines = null, CancellationToken ct = default, bool bringEditorForward = true);

    /// <param name="baselines">The task's change baselines: the item's copy goes with it to the editor.</param>
    Task<ApplyMutationResultPayload> DirectApplyAsync(MutationItemState item, Guid armSessionToken, FileBaselineStore? baselines = null, CancellationToken ct = default);
    Task<bool> DisarmPeripheralAsync(string mutationId, Guid armSessionToken, CancellationToken ct = default);

    /// <summary>
    /// The code the change would replace or delete as the file is now, read from the editor without showing, selecting
    /// or arming anything (Inspection Focus's Before/After before the change is armed); null when it cannot be read.
    /// </summary>
    Task<string?> ReadReplacedTextAsync(MutationItemState item, CancellationToken ct = default);

    /// <summary>Opens the target file in the editor and highlights the anchor/symbol without arming or modifying the clipboard.</summary>
    Task<bool> PeekInEditorAsync(
        string filePath,
        string? searchAnchor,
        string? targetSymbol,
        MutationAction action,
        CancellationToken ct = default);

    /// <summary>
    /// Brings the editor forward on a change that was applied: the applied code selected, else where the change went
    /// (its anchor or symbol), a whole file at its top. False when there is nothing to show (a deleted file) or the file
    /// is not found.
    /// </summary>
    Task<bool> ShowAppliedInEditorAsync(
        string filePath,
        string? appliedCode,
        string? searchAnchor,
        string? targetSymbol,
        MutationAction action,
        CancellationToken ct = default);
}

public sealed class MutationStagingDispatcher : IMutationStagingDispatcher
{
    private readonly IEditorPeripheral _peripheral;
    private readonly IClipboardService _clipboardService;
    private readonly IHostDockingService? _dockingService;
    private readonly IDiagnosticsLogSink? _logSink;
    private readonly IWorkspaceExclusionRepository? _exclusionRepo;

    // INVARIANT: one editor operation at a time, app-wide (this dispatcher is shared by every session's engine). The
    // editor runs the requests it receives concurrently, and an apply waits on the language server in the middle, so
    // a second apply, arm or disarm sent meanwhile would act on the same buffer, clipboard and armed change.
    // Waiting happens here, before a request is sent, so it does not count against the request's timeout.
    private readonly SemaphoreSlim _editorGate = new(1, 1);

    private async Task<T> OneAtATimeAsync<T>(Func<Task<T>> editorOperation, CancellationToken ct)
    {
        await _editorGate.WaitAsync(ct);
        try
        {
            return await editorOperation();
        }
        finally
        {
            _editorGate.Release();
        }
    }

    public MutationStagingDispatcher(
        IEditorPeripheral peripheral,
        IClipboardService clipboardService,
        IHostDockingService? dockingService = null,
        IDiagnosticsLogSink? logSink = null,
        IWorkspaceExclusionRepository? exclusionRepo = null)
    {
        _exclusionRepo = exclusionRepo;
        _peripheral = peripheral ?? throw new ArgumentNullException(nameof(peripheral));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _dockingService = dockingService;
        _logSink = logSink;
    }

    public async Task<LocateMutationResultPayload> StageAndLocateAsync(MutationItemState item, Guid armSessionToken, FileBaselineStore? baselines = null, CancellationToken ct = default, bool bringEditorForward = true)
    {
        ArgumentNullException.ThrowIfNull(item);

        var dispatchAction = item.Action.EnsureDispatchable(item.ReplacementCode);
        ct.ThrowIfCancellationRequested();
        string? activationToken = bringEditorForward ? _dockingService?.PrepareHostActivation() : null;
        bool tokenHandedOver = false;
        bool isCreateFile = dispatchAction == MutationAction.CreateFile;
        bool isDeleteAction = dispatchAction.IsDeletion();

        try
        {
            string? resolvedPath;
            try
            {
                resolvedPath = await WorkspaceFileResolver.ResolveAsync(item.FilePath, _peripheral, isCreateFile, FileResolutionMode.AllowNameGuess, ct, _exclusionRepo);
            }
            catch (WorkspaceUnavailableException ex)
            {
                _logSink?.AppendLog($"[Dispatcher] Path resolution failed for '{item.FilePath}': {ex.Message}");
                return new LocateMutationResultPayload(false, Reason: ex.Message);
            }

            if (resolvedPath == null)
            {
                _logSink?.AppendLog($"[Dispatcher] Path resolution failed for '{item.FilePath}': not found in the workspace.");
                return new LocateMutationResultPayload(false, Reason: $"'{item.FilePath}' was not found in the workspace.");
            }

            string formattedSnippet = isDeleteAction
                ? string.Empty
                : (item.ReplacementCode ?? string.Empty).Replace("\r\n", "\n");

            var actionPayload = dispatchAction;
            string expectedReplacement = isDeleteAction ? string.Empty : (item.ReplacementCode ?? string.Empty);

            // The clipboard and the locate go together: what is pasted must be the change that is armed.
            var located = await OneAtATimeAsync(async () =>
            {
                // A delete or an empty new file has nothing to paste, so the clipboard is left alone. The editor copies
                // the change too, indented for its place; on Wayland its copy can fail, and this one is what a paste gets
                // then: the editor's paste handler inserts the indented change for it.
                if (!isDeleteAction && !(isCreateFile && string.IsNullOrWhiteSpace(formattedSnippet)))
                {
                    try
                    {
                        await _clipboardService.SetTextAsync(formattedSnippet);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[Dispatcher] Clipboard copy failed for '{TargetId}'", item.Id);
                    }
                }

                var payload = IpcPayloadMapper.ToLocatePayload(
                    item,
                    resolvedPath,
                    actionPayload,
                    SanitizeAnchor(item.Anchor),
                    expectedReplacement,
                    armSessionToken,
                    baselines?.SelectForSend(item.Id, item.FilePath, resolvedPath)?.Text);

                return await _peripheral.LocateMutationWithTextAsync(payload, ct);
            }, ct);
            if (located.Success && bringEditorForward && _dockingService != null)
            {
                tokenHandedOver = true;
                await _dockingService.FocusHostOrStepAsideAsync(activationToken, forPaste: true, ct);
            }

            return located;
        }
        finally
        {
            // A token the editor never gets keeps the desktop's busy cursor until its timeout.
            if (!tokenHandedOver && activationToken != null) _dockingService?.CancelHostActivation(activationToken);
        }
    }

    public async Task<ApplyMutationResultPayload> DirectApplyAsync(MutationItemState item, Guid armSessionToken, FileBaselineStore? baselines = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var dispatchAction = item.Action.EnsureDispatchable(item.ReplacementCode);
        bool isCreateFile = dispatchAction == MutationAction.CreateFile;
        bool isDeleteAction = dispatchAction.IsDeletion();

        // Direct apply edits without review, so the file is never guessed by name.
        string? resolvedPath;
        try
        {
            resolvedPath = await WorkspaceFileResolver.ResolveAsync(item.FilePath, _peripheral, isCreateFile, FileResolutionMode.Exact, ct);
        }
        catch (WorkspaceUnavailableException ex)
        {
            _logSink?.AppendLog($"[Dispatcher] Path resolution failed for '{item.FilePath}': {ex.Message}");
            return new ApplyMutationResultPayload(
                Success: false,
                WasReverted: false,
                FailureStage: "Connection",
                Reason: ex.Message);
        }

        if (resolvedPath == null)
        {
            string reason = $"Target file '{item.FilePath}' is not in the workspace (direct apply does not guess files by name; use Arm & Locate).";
            _logSink?.AppendLog($"[Dispatcher] {reason}");
            return new ApplyMutationResultPayload(
                Success: false,
                WasReverted: false,
                FailureStage: "PathResolution",
                Reason: reason);
        }

        var actionPayload = dispatchAction;
        string expectedReplacement = isDeleteAction ? string.Empty : (item.ReplacementCode ?? string.Empty);

        // The baseline is selected once the editor is free: an apply ahead of this one may still replace it.
        var result = await OneAtATimeAsync(() => _peripheral.ApplyMutationAsync(
            IpcPayloadMapper.ToLocatePayload(
                item,
                resolvedPath,
                actionPayload,
                SanitizeAnchor(item.Anchor),
                expectedReplacement,
                armSessionToken,
                baselines?.SelectForSend(item.Id, item.FilePath, resolvedPath)?.Text),
            ct), ct);

        // A direct apply is for a change the user need not watch land, so it leaves them in the app (Show last applied
        // brings the editor forward on demand). Only a failure that touched the file brings the editor forward: an edit
        // undone, which the editor explains with a warning, or one it could not undo, which only the user can fix there.
        // Any other failure wrote nothing, and its reason shows in the app.
        if (!result.Success && (result.WasReverted || result.FailureStage == ApplyFailureStages.Revert))
        {
            _dockingService?.FocusHost();
        }

        return result;
    }

    public async Task<string?> ReadReplacedTextAsync(MutationItemState item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Action is MutationAction.InsertBefore or MutationAction.CreateFile or MutationAction.DeleteFile) return null;

        string? resolvedPath;
        try
        {
            resolvedPath = await WorkspaceFileResolver.ResolveAsync(item.FilePath, _peripheral, isCreateFile: false, FileResolutionMode.AllowNameGuess, ct, _exclusionRepo);
        }
        catch (WorkspaceUnavailableException)
        {
            return null;
        }
        if (resolvedPath == null) return null;

        // No baseline: this reads the code as it is now, whatever was edited since the change was made. Read-only, so it
        // does not wait for the editor gate.
        bool isDelete = item.Action.IsDeletion();
        var payload = IpcPayloadMapper.ToLocatePayload(
            item, resolvedPath, item.Action, SanitizeAnchor(item.Anchor), isDelete ? string.Empty : item.ReplacementCode ?? string.Empty, Guid.Empty);
        return await _peripheral.ReadReplacedTextAsync(payload, ct);
    }

    public async Task<bool> DisarmPeripheralAsync(string mutationId, Guid armSessionToken, CancellationToken ct = default)
    {
        var payload = new DisarmMutationPayload(mutationId, armSessionToken);
        return await OneAtATimeAsync(() => _peripheral.DisarmMutationAsync(payload, ct), ct);
    }

    public Task<bool> PeekInEditorAsync(
        string filePath,
        string? searchAnchor,
        string? targetSymbol,
        MutationAction action,
        CancellationToken ct = default) =>
        NavigateAndFocusAsync(filePath, "Peek", ct, (path, token) => NavigateToChangeAsync(path, searchAnchor, targetSymbol, action, token));

    public Task<bool> ShowAppliedInEditorAsync(
        string filePath,
        string? appliedCode,
        string? searchAnchor,
        string? targetSymbol,
        MutationAction action,
        CancellationToken ct = default)
    {
        if (action == MutationAction.DeleteFile) return Task.FromResult(false);

        return NavigateAndFocusAsync(filePath, "Show applied", ct, async (path, token) =>
        {
            if (action is MutationAction.CreateFile or MutationAction.ReplaceFile)
            {
                return await _peripheral.NavigateAndSelectAsync(path, string.Empty, targetSymbol, isFullSymbol: false, nameof(MutationAction.ReplaceFile), token);
            }

            // No action: the editor selects the anchor's text wherever it is, ignoring indentation and line breaks, so
            // the applied code is found as it landed. A deletion left no code, and code the editor reshaped on the way
            // in may not be found: then the change's own anchor or symbol shows where it went.
            if (!action.IsDeletion() && !string.IsNullOrWhiteSpace(appliedCode)
                && await _peripheral.NavigateAndSelectAsync(path, SanitizeAnchor(appliedCode), targetSymbol, isFullSymbol: false, action: null, token))
            {
                return true;
            }

            return await NavigateToChangeAsync(path, searchAnchor, targetSymbol, action, token);
        });
    }

    private Task<bool> NavigateToChangeAsync(string resolvedPath, string? searchAnchor, string? targetSymbol, MutationAction action, CancellationToken ct) =>
        _peripheral.NavigateAndSelectAsync(resolvedPath, SanitizeAnchor(searchAnchor), targetSymbol, action.IsWholeSymbol(), action.ToString(), ct);

    /// <summary>Resolves the file, runs <paramref name="navigate"/> on it, and brings the editor forward when it navigated.</summary>
    private async Task<bool> NavigateAndFocusAsync(
        string filePath,
        string purpose,
        CancellationToken ct,
        Func<string, CancellationToken, Task<bool>> navigate)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        ct.ThrowIfCancellationRequested();
        string? activationToken = _dockingService?.PrepareHostActivation();
        bool tokenHandedOver = false;

        try
        {
            string? resolvedPath;
            try
            {
                resolvedPath = await WorkspaceFileResolver.ResolveAsync(filePath, _peripheral, isCreateFile: false, FileResolutionMode.AllowNameGuess, ct, _exclusionRepo);
            }
            catch (WorkspaceUnavailableException ex)
            {
                _logSink?.AppendLog($"[Dispatcher] {purpose} path resolution failed for '{filePath}': {ex.Message}");
                return false;
            }

            if (resolvedPath == null)
            {
                _logSink?.AppendLog($"[Dispatcher] {purpose} path resolution failed for '{filePath}': not found in the workspace.");
                return false;
            }

            bool navigated = await navigate(resolvedPath, ct);

            if (navigated && _dockingService != null)
            {
                tokenHandedOver = true;
                await _dockingService.FocusHostAsync(activationToken, ct);
            }

            return navigated;
        }
        finally
        {
            // A token the editor never gets keeps the desktop's busy cursor until its timeout.
            if (!tokenHandedOver) _dockingService?.CancelHostActivation(activationToken);
        }
    }

    private static string SanitizeAnchor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return raw.Replace('\u00A0', ' ')
                  .Replace("\r\n", "\n")
                  .Replace('\r', '\n')
                  .Trim();
    }

    private static string AlignSnippetToTargetIndentation(string code, string targetIndent = "        ")
    {
        if (string.IsNullOrWhiteSpace(code)) return string.Empty;

        var lines = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int minIndent = int.MaxValue;
        bool hasNonEmpty = false;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            hasNonEmpty = true;
            int count = line.TakeWhile(char.IsWhiteSpace).Count();
            if (count < minIndent)
            {
                minIndent = count;
            }
        }

        if (!hasNonEmpty) return code;
        int baseIndent = minIndent == int.MaxValue ? 0 : minIndent;

        var sb = new StringBuilder(code.Length + (lines.Length * targetIndent.Length));
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                sb.AppendLine();
                continue;
            }

            int count = line.TakeWhile(char.IsWhiteSpace).Count();
            int relativeShift = Math.Max(0, count - baseIndent);
            string trimmedContent = line.TrimStart();

            sb.Append(targetIndent)
              .Append(' ', relativeShift)
              .AppendLine(trimmedContent);
        }

        return sb.ToString().TrimEnd();
    }
}
