using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Core.Locator;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;
using LocateMutationPayload = WonderBuild.Hands.Host.Core.LocateMutationPayload;

namespace WonderBuild.Hands.Host.Editing;

/// <summary>
/// The edit commands (docs/hands-protocol.md: editor/locateMutation, editor/applyMutation, editor/disarmMutation,
/// editor/replaceSelection, editor/jumpAndPaste), as VS Code Hands runs them (editorCommands.ts). The core decides
/// where a change goes and checks the result; this class does the editor work around it. All of them go through one
/// queue, one at a time.
/// </summary>
public sealed class EditCommands
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IEditorHost _editor;
    private readonly CoreLocator _locator;
    private readonly WorkspaceFiles _files;
    private readonly MutationTracker _tracker;
    private readonly Action<string> _log;
    private readonly EditQueue _queue;

    public EditCommands(IEditorHost editor, CoreLocator locator, WorkspaceFiles files, MutationTracker tracker, Action<string> log, EditQueue? queue = null)
    {
        _editor = editor;
        _locator = locator;
        _files = files;
        _tracker = tracker;
        _log = log;
        _queue = queue ?? new EditQueue();
    }

    public void Register(CommandRouter router) => router
        .Register("editor/locateMutation", async (p, ct) =>
        {
            var change = Change.Read(p);
            string? replacedText = await _queue.RunAsync(async ticket => await LocateAsync(change, ticket, ct).ConfigureAwait(false), abortable: true).ConfigureAwait(false);
            return new LocateMutationResultPayload(true, replacedText);
        })
        .Register("editor/readReplacedText", async (p, ct) =>
        {
            // Read-only: nothing is shown, selected or armed, so it does not wait in the edit queue.
            var change = Change.Read(p);
            string? replacedText = await ReadReplacedTextAsync(change, ct).ConfigureAwait(false);
            return new LocateMutationResultPayload(replacedText != null, replacedText);
        })
        .Register("editor/applyMutation", async (p, ct) =>
        {
            var change = Change.Read(p);
            return await _queue.RunAsync<object?>(async ticket => await ApplyAsync(change, ticket, ct).ConfigureAwait(false), abortable: true).ConfigureAwait(false);
        })
        .Register("editor/disarmMutation", async (p, ct) =>
        {
            string? id = p.OptionalString("mutationId");
            string? token = p.OptionalString("armSessionToken");
            return await _queue.RunAsync<object?>(async _ => new { success = await DisarmAsync(id, token, ct).ConfigureAwait(false) }, abortable: false).ConfigureAwait(false);
        })
        .Register("editor/replaceSelection", async (p, ct) =>
        {
            string text = p.OptionalString("text") ?? "";
            return await _queue.RunAsync<object?>(async _ =>
            {
                if (!await _editor.ReplaceSelectionAsync(text, ct).ConfigureAwait(false)) throw new ChangeRefusedException("No active text editor.");
                return new { newText = text };
            }, abortable: false).ConfigureAwait(false);
        })
        .Register("editor/jumpAndPaste", async (p, ct) =>
        {
            string filePath = p.RequireString("filePath");
            int targetLine = p.Get("targetLine") is { ValueKind: JsonValueKind.Number } line ? line.GetInt32() : 1;
            string snippet = p.OptionalString("codeSnippet") ?? "";
            return await _queue.RunAsync<object?>(async _ => await JumpAndPasteAsync(filePath, targetLine, snippet, ct).ConfigureAwait(false), abortable: false).ConfigureAwait(false);
        });

    // --- Arm & Locate ---

    /// <summary>
    /// The code the change would replace or delete as the file is now, found as Arm &amp; Locate finds it but without
    /// showing, selecting, copying or arming anything (Inspection Focus's Before/After before the change is armed). Null
    /// when it is not found, for an insertion, or for a whole-file creation or deletion.
    /// </summary>
    private async Task<string?> ReadReplacedTextAsync(Change change, CancellationToken ct)
    {
        if (change.Traits.IsInsert || change.Traits.Action is "CreateFile" or "DeleteFile") return null;

        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        var open = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        if (open == null && !File.Exists(path)) return null;
        var document = open ?? new OpenDocument(path, File.ReadAllText(path), 0, LanguageIds.Of(path), false);

        var symbols = await SymbolMap.DocumentSymbolsAsync(_editor, path, document.Text, ct).ConfigureAwait(false);
        var plan = await PlanAsync(document, symbols, change, PlanMode.Arm, ct).ConfigureAwait(false);
        if (!plan.Ok || plan.IsDegradedSignatureOnly) return null;
        return MutationTracker.TextIn(document.Text, plan.EditRange);
    }

    /// <summary>
    /// Locates the change, selects it and arms it. Returns the code it replaces or deletes as found (Inspection Focus's
    /// Before/After); null for an insertion or a whole-file creation or deletion.
    /// </summary>
    private async Task<string?> LocateAsync(Change change, EditTicket ticket, CancellationToken ct)
    {
        _log($"=== Locate [{change.MutationId}] {change.Traits.Action} ===");
        if (change.Traits.Action is "CreateFile" or "DeleteFile" && !ticket.TryCommit()) throw TimeLimit("armed");
        if (change.Traits.Action == "CreateFile")
        {
            await ArmCreateFileAsync(change, ct).ConfigureAwait(false);
            return null;
        }
        if (change.Traits.Action == "DeleteFile")
        {
            await ArmDeleteFileAsync(change, ct).ConfigureAwait(false);
            return null;
        }

        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        // Past the time limit the next command may be running: an expired locate does not bring its file to the front.
        if (!ticket.IsLive) throw TimeLimit("armed");
        var document = await _editor.ShowDocumentAsync(path, ct).ConfigureAwait(false);
        var symbols = await SymbolMap.DocumentSymbolsAsync(_editor, path, document.Text, ct).ConfigureAwait(false);
        var plan = await PlanAsync(document, symbols, change, PlanMode.Arm, ct).ConfigureAwait(false);

        // A whole-file replacement is checked against the file on disk; the core checks every other change's lines.
        if (change.Traits.Action == "ReplaceFile")
        {
            var whole = await CheckWholeFileAsync(path, change, change.BaselineText, ct).ConfigureAwait(false);
            if (whole.Failure != null) throw new ChangeRefusedException(whole.Failure.Reason!);
            if (whole.Text == null || ChangeText.Normalize(whole.Text) != ChangeText.Normalize(document.Text))
            {
                throw new ChangeRefusedException($"Conflict: '{Path.GetFileName(path)}' has changed on disk. Reopen the file and try again.");
            }
        }

        if (!plan.Ok) throw new ChangeRefusedException(plan.Reason);

        // Nothing is selected, copied, armed or warned about once the time limit has passed: the Brain has been told it
        // was not armed. (Warnings come after the commit: a locate that ran out of time shows none.)
        if (!ticket.TryCommit()) throw TimeLimit("armed");

        // Shown as one message once the code is selected: an editor with a single place for messages (Visual Studio's
        // info bar, Neovim's message line) keeps only the last one.
        var messages = new List<string>();
        if (change.Traits.IsWholeSymbol && plan.IsDegradedSignatureOnly)
        {
            messages.Add(
                $"Contrepoint: the code does not compile, so the end of '{change.TargetSymbol}' is unknown. The cursor is on its signature " +
                $"(line {plan.EditRange.Start.Line + 1}): select the whole member yourself before pasting.");
        }
        if (change.BaselineText == null && !change.Traits.IsInsert)
        {
            messages.Add(
                $"Contrepoint: cannot check '{(string.IsNullOrEmpty(change.TargetSymbol) ? "the target" : change.TargetSymbol)}' for edits made after " +
                "this change was generated. Check the highlighted code before pasting.");
        }
        messages.AddRange(plan.Warnings);

        var kind = change.Traits.IsDelete ? HighlightKind.Delete : HighlightKind.Change;
        await _editor.SetHighlightAsync(path, plan.EditRange, kind, ct).ConfigureAwait(false);
        await _editor.SelectAsync(path, plan.EditRange, ct).ConfigureAwait(false);

        if (change.Traits.IsDelete)
        {
            // Nothing to paste, so the user's clipboard is left alone; pasting would insert whatever it holds.
            messages.Add($"Contrepoint: DELETE '{change.TargetSymbol ?? "selection"}'. Press Delete to remove the highlighted code, then save. Do not paste.");
        }
        else
        {
            await _editor.SetClipboardTextAsync(ChangeText.WithLineEndingsOf(plan.Text, document.Text), ct).ConfigureAwait(false);
        }
        await ShowWarningsAsync(change, messages, ct).ConfigureAwait(false);

        var armedAt = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        var armed = Armed(change, path, plan.Text, plan.NextBaselineText, armedAt?.Version ?? document.Version);
        if (!change.Traits.IsInsert)
        {
            // What the paste must replace, so a paste beside it (the old code left in place) is caught at the save.
            string highlighted = MutationTracker.TextIn(document.Text, plan.EditRange);
            armed = armed with { HighlightedText = highlighted, HighlightedCount = MutationTracker.CountSquashed(document.Text, highlighted) };
        }
        _tracker.Arm(armed, plan.EditRange, (saved, checkCt) => CheckSavedPasteAsync(path, plan, change, document, symbols, saved, checkCt));
        _tracker.OnApplied(change.MutationId, ClearHighlights);
        _log($"Armed [{change.MutationId}] in {path} at lines {plan.EditRange.Start.Line + 1}-{plan.EditRange.End.Line + 1} ({plan.Source}).");
        return change.Traits.IsInsert ? null : MutationTracker.TextIn(document.Text, plan.EditRange);
    }

    /// <summary>
    /// The saved file after the user's paste, checked as a direct apply is (locator/verifyEdit): null when the file keeps
    /// its structure, else why not. It catches what an editor without a language server never reports, such as the code
    /// put beside the highlighted range instead of over it.
    /// </summary>
    private async Task<string?> CheckSavedPasteAsync(string path, Plan plan, Change change, OpenDocument before,
        IReadOnlyList<DocumentSymbol>? symbolsBefore, string savedText, CancellationToken ct)
    {
        var symbolsAfter = await SymbolMap.DocumentSymbolsAsync(_editor, path, savedText, ct, waitForServer: false).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var verification = _locator.VerifyEdit(plan.Core!, change.Payload, before.LanguageId, before.Text, symbolsBefore, savedText, symbolsAfter);
        if (verification.Valid) return null;
        return verification.Reason ?? "Verification failed.";
    }

    private async Task ArmCreateFileAsync(Change change, CancellationToken ct)
    {
        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var whole = await CheckWholeFileAsync(path, change, change.BaselineText, ct).ConfigureAwait(false);
        if (whole.Failure != null) throw new ChangeRefusedException(whole.Failure.Reason!);
        if (whole.Text == null) File.WriteAllText(path, "", Utf8);

        var document = await _editor.ShowDocumentAsync(path, ct).ConfigureAwait(false);
        ChangeText.AssertUnchanged(document.Text, whole.Text ?? "", Path.GetFileName(path));
        await _editor.SelectAsync(path, TextRange.At(new TextPosition(0, 0)), ct).ConfigureAwait(false);

        string content = change.ExpectedReplacement ?? "";
        _tracker.Arm(Armed(change, path, content, null, document.Version));
        if (content.Trim().Length == 0)
        {
            // Nothing to paste: creating the empty file is the whole change, and the clipboard is left alone.
            _tracker.Complete("Empty file created");
            return;
        }
        await _editor.SetClipboardTextAsync(ChangeText.WithLineEndingsOf(content, Environment.NewLine), ct).ConfigureAwait(false);
        _tracker.OnApplied(change.MutationId, ClearHighlights);
    }

    private async Task ArmDeleteFileAsync(Change change, CancellationToken ct)
    {
        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        var whole = await CheckWholeFileAsync(path, change, change.BaselineText, ct).ConfigureAwait(false);
        if (whole.Failure != null) throw new ChangeRefusedException(whole.Failure.Reason!);

        if (whole.Text == null)
        {
            _log($"'{path}' is already gone; the change is complete.");
            _tracker.Arm(Armed(change, path, "", null, 0));
            _tracker.Complete("File already deleted");
            return;
        }

        var document = await _editor.ShowDocumentAsync(path, ct).ConfigureAwait(false);
        ChangeText.AssertUnchanged(document.Text, whole.Text, Path.GetFileName(path));
        var all = WholeDocument(document.Text);
        await _editor.SelectAsync(path, all, ct).ConfigureAwait(false);
        await _editor.SetHighlightAsync(path, all, HighlightKind.Delete, ct).ConfigureAwait(false);

        var armed = Armed(change, path, "", null, document.Version);
        _tracker.Arm(armed);
        _tracker.OnApplied(change.MutationId, ClearHighlights);

        // The user confirms the delete; the question does not hold up the command queue.
        string name = Path.GetFileName(path);
        string diskText = whole.Text;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!await _editor.ConfirmAsync($"Contrepoint: Delete '{name}'?", "Move to Recycle Bin", "Skip", CancellationToken.None).ConfigureAwait(false)) return;
                if (!ReferenceEquals(_tracker.Current, armed)) return;
                var current = await CheckWholeFileAsync(path, change, diskText, CancellationToken.None).ConfigureAwait(false);
                if (current.Failure != null) throw new ChangeRefusedException(current.Failure.Reason!);
                if (current.Text != null && !await _editor.MoveToTrashAsync(path, CancellationToken.None).ConfigureAwait(false))
                {
                    throw new ChangeRefusedException(UnsavedChanges(path).Reason!);
                }
                _log($"Moved '{path}' to the recycle bin.");
                // `only`: the check above and Complete are not one step; a change armed in between stays armed.
                _tracker.Complete("File deleted", only: armed);
            }
            catch (Exception ex)
            {
                _log($"Failed to delete '{path}': {ex.Message}");
                try
                {
                    await _editor.ShowMessageAsync($"Contrepoint: Failed to delete file: {ex.Message}", isWarning: true, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception shown)
                {
                    // Nobody awaits this task: a failure left here would surface as an unobserved task exception.
                    _log($"Could not show the delete failure: {shown.Message}");
                }
            }
        });
    }

    // --- Direct apply ---

    private async Task<object?> ApplyAsync(Change change, EditTicket ticket, CancellationToken ct)
    {
        _log($"=== Apply [{change.MutationId}] {change.Traits.Action} ===");
        // INVARIANT: past the time limit the apply changes nothing, not even the armed change: the next command (which
        // may have armed it) runs by then. Every change before the commit below checks the ticket right before it.
        if (!ticket.IsLive) return TimeLimitFailure();
        await DisarmAsync(null, null, ct).ConfigureAwait(false);

        if (change.Traits.Action is "CreateFile" or "DeleteFile" && !ticket.TryCommit()) return TimeLimitFailure();
        if (change.Traits.Action == "CreateFile") return await CreateFileAsync(change, ct).ConfigureAwait(false);
        if (change.Traits.Action == "DeleteFile") return await DeleteFileAsync(change, ct).ConfigureAwait(false);

        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        string name = Path.GetFileName(path);
        if (!ticket.IsLive) return TimeLimitFailure();
        var document = await ShowKeepingFocusAsync(path, ct).ConfigureAwait(false);

        bool reloaded = await ReloadIfStaleOnDiskAsync(path, document, ticket, ct).ConfigureAwait(false);
        if (!ticket.IsLive) return TimeLimitFailure();
        if (!reloaded)
        {
            return Failure("Persist", $"Editor buffer for '{name}' is out of sync with the file on disk and could not be reloaded.");
        }
        document = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false) ?? document;

        // Saving the verified edit would also save the user's unsaved work in this file, unasked.
        if (document.IsDirty) return UnsavedChanges(path);

        string originalText = document.Text;
        var symbolsBefore = await SymbolMap.DocumentSymbolsAsync(_editor, path, originalText, ct).ConfigureAwait(false);
        var plan = await PlanAsync(document, symbolsBefore, change, PlanMode.Direct, ct).ConfigureAwait(false);
        // The locator's warnings are shown whatever the outcome, as VS Code does (an expired apply shows nothing).
        if (plan.Ok && ticket.IsLive) await ShowWarningsAsync(change, plan.Warnings, ct).ConfigureAwait(false);
        if (!plan.Ok)
        {
            var warnings = plan.Warnings.ToList();
            // Show where the change was aimed: the core's reveal range, or for a locator refusal the lenient (arm) location.
            var reveal = plan.RevealRange;
            if (reveal == null && plan.Stage == "Locator")
            {
                var lenient = await PlanAsync(document, symbolsBefore, change, PlanMode.Arm, ct).ConfigureAwait(false);
                if (lenient.Ok) reveal = lenient.LocatedRange;
                // VS Code shows the lenient locate's warnings with its reveal (its plan's are about arming, not shown).
                warnings.AddRange(lenient.LocatorWarnings);
            }
            if (reveal != null && ticket.IsLive) await SelectKeepingFocusAsync(path, reveal.Value, ct).ConfigureAwait(false);
            if (ticket.IsLive) await ShowWarningsAsync(change, warnings, ct).ConfigureAwait(false);
            return Failure(plan.Stage, plan.Reason);
        }

        // The plan comes from originalText; the symbol lookup waited, and the buffer may have changed meanwhile.
        var beforeEdit = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        if (beforeEdit == null || beforeEdit.Version != document.Version)
        {
            return Failure("Drift", $"Conflict: '{name}' changed in the editor while the change was being located, so nothing was applied. Apply again.");
        }

        // The last point where the apply can end without a trace: past the time limit, nothing is edited.
        if (!ticket.TryCommit()) return TimeLimitFailure();

        int? appliedVersion = await _editor.ApplyEditAsync(path, plan.EditRange, ChangeText.WithLineEndingsOf(plan.Text, originalText), document.Version, ct).ConfigureAwait(false);
        if (appliedVersion == null) return Failure("EditorEdit", $"Editor rejected direct edit for [{change.MutationId}].");

        try
        {
            var applied = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
            string appliedText = applied?.Text ?? "";
            await SelectKeepingFocusAsync(path, TextRange.At(plan.EditRange.Start), ct).ConfigureAwait(false);

            var symbolsAfter = await SymbolMap.DocumentSymbolsAsync(_editor, path, appliedText, ct, waitForServer: false).ConfigureAwait(false);
            var verification = await Task.Run(() => _locator.VerifyEdit(plan.Core!, change.Payload, document.LanguageId, originalText, symbolsBefore, appliedText, symbolsAfter), ct).ConfigureAwait(false);

            if (!verification.Valid)
            {
                string stage = verification.FailureStage?.ToString() ?? "AstIntegrity";
                string reason = verification.Reason ?? "Verification failed.";
                _log($"[Apply verification failed] [{change.MutationId}] {stage}: {reason}");
                var failure = await UndoAsync(path, originalText, appliedVersion.Value, stage, reason, ct).ConfigureAwait(false);
                await SelectKeepingFocusAsync(path, plan.LocatedRange, ct).ConfigureAwait(false);
                await _editor.ShowMessageAsync(failure.WasReverted
                    ? $"Contrepoint Direct Apply Reverted: {reason}"
                    : $"Contrepoint Direct Apply: {failure.Reason}", isWarning: true, ct).ConfigureAwait(false);
                return failure;
            }

            // Only the text that was verified is saved.
            var beforeSave = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
            if (beforeSave == null || beforeSave.Version != appliedVersion)
            {
                return Failure("UnsavedChanges",
                    $"'{name}' changed in the editor while the change was being applied, so it was not saved. " +
                    "The edit is in the editor, unsaved: save it and mark the change done, or undo it and apply again.");
            }

            if (!await _editor.SaveDocumentAsync(path, appliedVersion, ct).ConfigureAwait(false))
            {
                return await UndoAsync(path, originalText, appliedVersion.Value, "Persist", $"Edit verified but '{name}' could not be saved to disk.", ct).ConfigureAwait(false);
            }

            // A save can change the file again (a format-on-save in the editor). The baseline stays the verified text:
            // the file's next change was written against it, so a Conflict there is the safe answer; the log says why.
            var afterSave = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
            if (afterSave?.Text is { } savedText && ChangeText.Normalize(savedText) != ChangeText.Normalize(appliedText))
            {
                _log($"Saving '{name}' changed the file after the verified edit (a format-on-save?). " +
                     "A later change to this file may report a Conflict: regenerate it from the current code.");
            }

            string nextBaseline = plan.NextBaselineText ?? ChangeText.Normalize(appliedText);
            _tracker.Arm(Armed(change, path, plan.Text, nextBaseline, appliedVersion.Value));
            _tracker.Complete(ApplyReasons.Applied);
            _log($"Applied [{change.MutationId}] directly: verified and saved.");
            string? replacedText = change.Traits.IsInsert ? null : MutationTracker.TextIn(originalText, plan.EditRange);
            return new ApplyMutationResultPayload(true, false, null, "Applied directly and verified AST integrity.", nextBaseline, replacedText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log($"Apply [{change.MutationId}] failed after the edit: {ex.Message}");
            return await UndoAsync(path, originalText, appliedVersion.Value, "Exception", ex.Message, ct).ConfigureAwait(false);
        }
    }

    private async Task<object?> CreateFileAsync(Change change, CancellationToken ct)
    {
        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var whole = await CheckWholeFileAsync(path, change, change.BaselineText, ct).ConfigureAwait(false);
        if (whole.Failure != null) return whole.Failure;

        string content = change.ExpectedReplacement ?? "";
        var open = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        bool closedLeftover = false;
        // INVARIANT: a leftover tab is found by its window, not only by its text: Visual Studio restores the tab of a file
        // deleted since without a text buffer, which no open-document lookup sees, and showing the new file in it then
        // failed ("opened … but not as a text document"; the 2026-12-19 e2e).
        if (!File.Exists(path)
            && _editor is IEditorCloseDocument { CanCloseDocument: true } closer
            && (open != null || await _editor.IsOpenInEditorAsync(path, ct).ConfigureAwait(false)))
        {
            // A leftover tab of a file deleted on disk (git reset it away, say) is closed, not reloaded: the editor may
            // react to the new file itself, and a stale tab saved later would write its old text over the new file.
            // The editor checks for unsaved changes in the same step as the close, so typing is never closed away.
            switch (await closer.CloseDocumentIfUnmodifiedAsync(path, ct).ConfigureAwait(false))
            {
                case CloseDocumentOutcome.Closed:
                    open = null;
                    closedLeftover = true;
                    break;
                case CloseDocumentOutcome.NotOpen:
                    open = null;
                    break;
                case CloseDocumentOutcome.Unsaved:
                    _log($"'{Path.GetFileName(path)}' was not created: its leftover tab (the file was deleted on disk) has unsaved changes.");
                    return UnsavedChanges(path);
                default:
                    _log($"The editor did not close the leftover tab of '{Path.GetFileName(path)}'; it is reloaded after the file is created.");
                    break;
            }
        }
        File.WriteAllText(path, content, Utf8);
        // Typing since the check stays in the buffer (unsaved, the editor flags the file as changed on disk).
        if (open != null && !await _editor.ReloadFromDiskAsync(path, open.Version, ct).ConfigureAwait(false))
        {
            _log($"'{Path.GetFileName(path)}' was created, but its open tab was not reloaded: the buffer changed meanwhile " +
                 "(typing, or the editor reacting to the file on disk), so it was left as it is.");
        }
        await ShowKeepingFocusAsync(path, ct).ConfigureAwait(false);
        await SelectKeepingFocusAsync(path, TextRange.At(new TextPosition(0, 0)), ct).ConfigureAwait(false);
        string nextBaseline = ChangeText.Normalize(content);
        if (closedLeftover) await WaitForEditorTextAsync(path, nextBaseline, ct).ConfigureAwait(false);

        _tracker.Arm(Armed(change, path, content, nextBaseline, 0));
        _tracker.Complete(ApplyReasons.FileCreated);
        return new ApplyMutationResultPayload(true, false, null, "File created and saved directly.", nextBaseline);
    }

    /// <summary>How long a created file's reopened tab may show its closed leftover's text before the editor reloads it.</summary>
    internal TimeSpan ReopenSettleTime { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Waits until the editor's copy of a file shows <paramref name="expected"/>: VS Code reopens a just-closed tab from its
    /// cache with the old text for a moment (~300 ms) before it reads the new file, and the next change of the same batch
    /// must not plan against that. Not settled within <see cref="ReopenSettleTime"/>: logged, and the change goes on (the
    /// file on disk is right; the tab is not dirty, so a save cannot write the old text back).
    /// </summary>
    private async Task WaitForEditorTextAsync(string path, string expected, CancellationToken ct)
    {
        // The monotonic clock: a system time change mid-wait neither ends nor stretches it.
        var until = HostClock.System.Now + ReopenSettleTime;
        while (true)
        {
            var shown = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
            if (shown == null || ChangeText.Normalize(shown.Text) == expected) return;
            if (HostClock.System.Now >= until)
            {
                _log($"'{Path.GetFileName(path)}' was created, but its reopened tab still shows the old text after {ReopenSettleTime.TotalSeconds:0.#} s.");
                return;
            }
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
    }

    private async Task<object?> DeleteFileAsync(Change change, CancellationToken ct)
    {
        string path = await _files.RequireAllowedAsync(change.FilePath, ct).ConfigureAwait(false);
        var whole = await CheckWholeFileAsync(path, change, change.BaselineText, ct).ConfigureAwait(false);
        if (whole.Failure != null) return whole.Failure;
        if (whole.Text != null && !await _editor.MoveToTrashAsync(path, ct).ConfigureAwait(false)) return UnsavedChanges(path);

        _tracker.Arm(Armed(change, path, "", null, 0));
        _tracker.Complete(ApplyReasons.FileDeleted);
        return new ApplyMutationResultPayload(true, false, null, "File deleted directly.");
    }

    /// <summary>
    /// Undoes a failed direct edit by reloading the file from disk (the apply started from a buffer equal to disk).
    /// A buffer that moved past the applied edit holds someone's typing, so it is left as it is.
    /// </summary>
    private async Task<ApplyMutationResultPayload> UndoAsync(string path, string originalText, int appliedVersion, string stage, string reason, CancellationToken ct)
    {
        var live = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        // The editor checks the version again in the same step as the reload: typing after this check is kept too.
        bool reloaded = live != null && live.Version == appliedVersion
            && await _editor.ReloadFromDiskAsync(path, appliedVersion, ct).ConfigureAwait(false);
        if (!reloaded && (await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false))?.Version != appliedVersion)
        {
            return new ApplyMutationResultPayload(false, false, "Revert",
                $"{reason} '{Path.GetFileName(path)}' changed in the editor during the apply, so the edit was left there, unsaved, with those changes; undo it or fix the file.");
        }

        bool reverted = reloaded
            && (await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false))?.Text is { } text
            && ChangeText.Normalize(text) == ChangeText.Normalize(originalText);
        return reverted
            ? new ApplyMutationResultPayload(false, true, stage, $"[Reverted] {reason}")
            : new ApplyMutationResultPayload(false, false, "Revert", $"{reason} The edit could not be reverted; check the file.");
    }

    /// <summary>
    /// Brings a buffer in line with the file on disk before an edit: a clean buffer with old text (the file was
    /// rewritten, by git say), or a dirty one whose text equals disk, holds no unsaved work and is reloaded. A dirty
    /// buffer that differs from disk is the user's work and is left alone. False when it is still out of step, or when
    /// the ticket expired before the reload (nothing is reloaded then).
    /// </summary>
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads a file from disk decoding UTF-8, UTF-16 (LE/BE BOM), or UTF-32 (BOM). Returns null when the bytes are
    /// neither BOM-marked Unicode nor valid UTF-8 (e.g. Windows-1252 or Shift-JIS), so stale-disk checks do not compare
    /// against mojibake and refuse every apply.
    /// </summary>
    internal static string? TryReadDiskText(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            return Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return new UTF32Encoding(bigEndian: true, byteOrderMark: false).GetString(bytes, 4, bytes.Length - 4);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private async Task<bool> ReloadIfStaleOnDiskAsync(string path, OpenDocument document, EditTicket ticket, CancellationToken ct)
    {
        if (!File.Exists(path)) return true;
        string? initialDisk = TryReadDiskText(path);
        if (initialDisk == null) return true;
        bool InSync(string disk, string text) => ChangeText.Normalize(disk) == ChangeText.Normalize(text);
        if (document.IsDirty ? !InSync(initialDisk, document.Text) : InSync(initialDisk, document.Text)) return true;

        _log($"Buffer for {path} is out of step with disk; reloading before the apply.");
        if (!ticket.IsLive) return false;
        await _editor.ReloadFromDiskAsync(path, document.Version, ct).ConfigureAwait(false);
        var reloaded = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        string? afterDisk = TryReadDiskText(path);
        return reloaded != null && !reloaded.IsDirty && (afterDisk == null || InSync(afterDisk, reloaded.Text));
    }

    /// <summary>The file on disk before a whole-file change, or why the change must not touch it.</summary>
    private async Task<WholeFile> CheckWholeFileAsync(string path, Change change, string? baselineText, CancellationToken ct)
    {
        string name = Path.GetFileName(path);
        var open = await _editor.GetOpenDocumentAsync(path, ct).ConfigureAwait(false);
        if (open?.IsDirty == true) return new WholeFile(null, UnsavedChanges(path));
        if (!File.Exists(path)) return new WholeFile(null, null);

        string? decoded = TryReadDiskText(path);
        string text = decoded ?? open?.Text ?? File.ReadAllText(path, Utf8);
        try
        {
            if (baselineText == null && open != null && decoded != null && ChangeText.Normalize(open.Text) != ChangeText.Normalize(decoded))
            {
                throw new ChangeRefusedException($"Conflict: '{name}' has changed on disk. Reopen the file and try again.");
            }
            ChangeText.AssertUnchanged(text, baselineText, name);
            if (change.Traits.Action == "CreateFile" && text.Length > 0)
            {
                if ((change.ExpectedReplacement ?? "").Trim().Length == 0) throw new ChangeRefusedException($"Refused: CreateFile with no content would empty '{name}'.");
                if (baselineText == null) throw new ChangeRefusedException($"Conflict: '{name}' already exists with content this change was not made from.");
            }
        }
        catch (ChangeRefusedException ex)
        {
            return new WholeFile(null, Failure("Drift", ex.Message));
        }
        return new WholeFile(text, null);
    }

    // --- Disarm, paste ---

    private async Task<bool> DisarmAsync(string? mutationId, string? token, CancellationToken ct)
    {
        bool disarmed = _tracker.Disarm(mutationId, token);
        if (!disarmed && _tracker.Current != null)
        {
            _log($"Disarm of [{mutationId ?? "all"}] refused: [{_tracker.Current.MutationId}] is armed with another id or token.");
            return false;
        }
        await _editor.ClearHighlightsAsync(ct).ConfigureAwait(false);
        return disarmed;
    }

    private async Task<object?> JumpAndPasteAsync(string filePath, int targetLine, string snippet, CancellationToken ct)
    {
        string path = await _files.RequireAllowedAsync(filePath, ct).ConfigureAwait(false);
        var document = await _editor.ShowDocumentAsync(path, ct).ConfigureAwait(false);
        int lineCount = ChangeText.Normalize(document.Text).Split('\n').Length;
        int line = Math.Min(Math.Max(0, targetLine - 1), Math.Max(0, lineCount - 1));
        var at = TextRange.At(new TextPosition(line, 0));
        int? version = await _editor.ApplyEditAsync(path, at, ChangeText.WithLineEndingsOf(snippet, document.Text), document.Version, ct).ConfigureAwait(false);
        if (version == null) throw new ChangeRefusedException($"The editor refused the paste into '{Path.GetFileName(path)}'.");
        return new { newVersion = version.Value };
    }

    // --- Helpers ---

    /// <summary>Shows a directly applied change's file; the app keeps the keyboard when it runs in the editor's terminal.</summary>
    private Task<OpenDocument> ShowKeepingFocusAsync(string path, CancellationToken ct) =>
        _editor is IEditorKeepFocus editor ? editor.ShowDocumentKeepingFocusAsync(path, ct) : _editor.ShowDocumentAsync(path, ct);

    /// <summary>Selects in a directly applied change's file, as <see cref="ShowKeepingFocusAsync"/> shows it.</summary>
    private Task SelectKeepingFocusAsync(string path, TextRange range, CancellationToken ct) =>
        _editor is IEditorKeepFocus editor ? editor.SelectKeepingFocusAsync(path, range, ct) : _editor.SelectAsync(path, range, ct);

    private async Task<Plan> PlanAsync(OpenDocument document, IReadOnlyList<DocumentSymbol>? symbols, Change change, PlanMode mode, CancellationToken ct)
    {
        var result = await Task.Run(() => _locator.LocateAndPlan(document, symbols, change.Payload, mode, symbolProviderKnown: symbols != null), ct).ConfigureAwait(false);
        return Plan.Read(result);
    }

    /// <summary>Logs a change's warnings (how it was located or adjusted) and shows them as one message, each once.</summary>
    private async Task ShowWarningsAsync(Change change, IReadOnlyList<string> warnings, CancellationToken ct)
    {
        if (warnings.Count == 0) return;
        foreach (string warning in warnings) _log($"[{change.MutationId}] {warning}");
        await _editor.ShowMessageAsync(OneMessage(warnings), isWarning: true, ct).ConfigureAwait(false);
    }

    /// <summary>The messages as one text that names Contrepoint once.</summary>
    internal static string OneMessage(IEnumerable<string> messages)
    {
        const string name = "Contrepoint: ";
        var sentences = messages.Distinct().Select(m =>
        {
            string text = (m.StartsWith(name, StringComparison.Ordinal) ? m.Substring(name.Length) : m).Trim();
            return text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
        });
        return name + string.Join(" ", sentences.Where(s => s.Length > 0));
    }

    private void ClearHighlights() => _ = EditorHighlights.ClearLoggedAsync(_editor, _log);

    private static ArmedChange Armed(Change change, string path, string expected, string? nextBaseline, int version) =>
        new(change.MutationId, path, change.Traits, expected, change.Anchor, change.ArmSessionToken, nextBaseline, version);

    private static TextRange WholeDocument(string text)
    {
        string[] lines = ChangeText.Normalize(text).Split('\n');
        return new TextRange(new TextPosition(0, 0), new TextPosition(lines.Length - 1, lines[lines.Length - 1].Length));
    }

    private static string TimeLimitReason(string what) =>
        $"The editor took longer than {EditQueue.DefaultLimit.TotalSeconds:0} s to locate the change, so it was not {what}. Try again.";

    private static ChangeRefusedException TimeLimit(string what) => new(TimeLimitReason(what));

    private static ApplyMutationResultPayload TimeLimitFailure() => Failure("TimeLimit", TimeLimitReason("applied"));

    private static ApplyMutationResultPayload UnsavedChanges(string path) =>
        Failure("UnsavedChanges", $"'{Path.GetFileName(path)}' has unsaved changes in the editor. Save or undo them, then apply again.");

    private static ApplyMutationResultPayload Failure(string stage, string reason) => new(false, false, stage, reason);

    private sealed record WholeFile(string? Text, ApplyMutationResultPayload? Failure);

    /// <summary>The Brain's LocateMutationPayload: <see cref="Payload"/> as the core reads it; the rest is read here.</summary>
    private sealed record Change(
        LocateMutationPayload Payload,
        string MutationId,
        string FilePath,
        MutationTraits Traits,
        string? TargetSymbol,
        string? Anchor,
        string? ExpectedReplacement,
        string? ArmSessionToken,
        string? BaselineText)
    {
        public static Change Read(RpcParams p)
        {
            string id = p.RequireString("mutationId");
            string filePath = p.RequireString("filePath");
            string action = p.RequireString("action");
            var traits = MutationTraits.Of(action);
            string? targetSymbol = p.OptionalString("targetSymbol");
            string? anchor = p.OptionalString("anchor");
            string? expectedReplacement = p.OptionalString("expectedReplacement");
            string? armSessionToken = p.OptionalString("armSessionToken");
            string? baselineText = p.OptionalString("baselineText");
            var payload = new LocateMutationPayload(id, filePath, action, targetSymbol, anchor, expectedReplacement, armSessionToken, baselineText);
            return new Change(payload, id, filePath, traits, targetSymbol, anchor, expectedReplacement, armSessionToken, baselineText);
        }
    }

    /// <summary>The core's plan (locateAndPlan), read for what this side needs; <see cref="Core"/> goes back to verifyEdit.</summary>
    private sealed record Plan(
        EditPlan? Core,
        bool Ok,
        string Stage,
        string Reason,
        TextRange EditRange,
        TextRange LocatedRange,
        TextRange? RevealRange,
        string Text,
        string? NextBaselineText,
        bool IsDegradedSignatureOnly,
        string Source,
        IReadOnlyList<string> LocatorWarnings,
        IReadOnlyList<string> PlanWarnings)
    {
        /// <summary>The warnings for the user: the locator's (how the target was found), then the plan's (how the edit was adjusted).</summary>
        public IReadOnlyList<string> Warnings => LocatorWarnings.Concat(PlanWarnings).ToList();

        /// <summary>Reads locateAndPlan's result: its plan, and the resolution's warnings (also there when the plan refused).</summary>
        public static Plan Read(LocateAndPlanResult result)
        {
            var located = result.Resolution ?? (result.Plan as EditPlan)?.Resolution;
            IReadOnlyList<string> locatorWarnings = located?.Warnings ?? Array.Empty<string>();
            if (result.Plan is EditPlanRefusal refusal)
            {
                return new Plan(null, false, refusal.Stage.ToString(), refusal.Reason, default, default,
                    refusal.RevealRange is { } reveal ? CoreLocator.ToTextRange(reveal) : null, "", null, false, "", locatorWarnings, Array.Empty<string>());
            }
            var plan = (EditPlan)result.Plan;
            return new Plan(
                plan, true, "", "",
                CoreLocator.ToTextRange(plan.EditRange),
                CoreLocator.ToTextRange(plan.LocatedRange),
                null,
                plan.Text,
                plan.NextBaselineText,
                plan.Resolution.IsDegradedSignatureOnly,
                plan.Resolution.Source.Name(),
                locatorWarnings,
                plan.Warnings ?? Array.Empty<string>());
        }
    }
}
