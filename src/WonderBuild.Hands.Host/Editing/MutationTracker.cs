using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Core;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Editing;

/// <summary>
/// A change armed by Arm & Locate (or applied directly, armed and completed at once). <see cref="HighlightedText"/> is
/// the code the change replaces, as highlighted, and <see cref="HighlightedCount"/> how often it occurs in the file
/// then (whitespace aside): a paste that leaves it all in place went beside it.
/// </summary>
public sealed record ArmedChange(
    string MutationId,
    string FilePath,
    MutationTraits Traits,
    string ExpectedPayload,
    string? Anchor,
    string? ArmSessionToken,
    string? NextBaselineText,
    int ArmedVersion,
    string? HighlightedText = null,
    int HighlightedCount = 0);

/// <summary>
/// Follows the armed change until the user has made it. The change counts as made once its edit is seen in the target file (the expected code
/// pasted over the highlighted range, or for a delete, the highlighted code edited) and the file is then saved (a save
/// that advances: <see cref="AdvanceOnSave"/>); the
/// Brain gets <c>editor/mutationStatusChanged</c> (Applied). The arm ends on its own, with
/// <c>editor/mutationDisarmed</c>, when the target file closes or the change's anchor disappears. Editor events are
/// handled in order on a background queue, so the locator never runs on the editor's UI thread.
/// </summary>
public sealed class MutationTracker : IDisposable
{
    public const string StatusChanged = "editor/mutationStatusChanged";
    public const string Disarmed = "editor/mutationDisarmed";
    public const string FocusBrain = "window/focusBrain";

    private readonly IEditorHost _editor;
    private readonly CoreLocator _locator;
    private readonly Action<string, object?> _notify;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, Action> _appliedListeners = new(StringComparer.Ordinal);
    private Task _events = Task.CompletedTask;

    private ArmedChange? _target;
    private bool _matchedEdit;
    private TextRange? _armedRange;
    private TextRange? _pastedRange;
    private bool _pastedBeside;
    private Func<string, CancellationToken, Task<string?>>? _checkSaved;
    // Where the armed change was pasted, so its indentation is checked again at save; one warning per change.
    private PasteCheck? _pasteCheck;
    // Ends with the arm: a check of a save still running then stops.
    private CancellationTokenSource? _armCts;
    // Each arm and each end of one, in order (under _gate); what the editor is told follows it (SendArmState).
    private long _armGeneration;
    private readonly object _sendGate = new();
    private long _queuedGeneration;
    private (ArmedChange? Change, TextRange? Range)? _pendingSend;
    private bool _sending;

    // The check of the target file after a change that was not the paste, waiting for typing to pause (under _gate).
    private DeferredCheck? _deferredCheck;
    // Set by Dispose (under _gate): an editor event queued before it schedules no check, and nothing is told after it.
    private bool _disposed;

    /// <summary>How long the check of a saved paste may take (it asks the editor for symbols); past it the paste counts.</summary>
    internal static TimeSpan SavedPasteCheckLimit { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long after the target file's last change the tracker checks it (was the paste undone, is the anchor still
    /// there), once, on the latest text: typing does not run the locator on every keystroke. Zero checks each change.
    /// </summary>
    public TimeSpan AnchorCheckDelay { get; set; } = TimeSpan.FromMilliseconds(400);

    /// <summary>True while a check waits for typing to pause (for tests).</summary>
    internal bool HasDeferredCheck
    {
        get
        {
            lock (_gate) return _deferredCheck != null;
        }
    }
    private FileSystemWatcher? _deleteWatcher;

    public MutationTracker(IEditorHost editor, CoreLocator locator, Action<string, object?> notify, Action<string> log)
    {
        _editor = editor;
        _locator = locator;
        _notify = notify;
        _log = log;
        _editor.DocumentChanged += OnDocumentChanged;
        // An editor that says whether a save asked to advance is heard there instead (it raises both).
        if (_editor is IDocumentSaveDetails details) details.DocumentSavedWithDetails += OnDocumentSavedWithDetails;
        else _editor.DocumentSaved += OnDocumentSaved;
        _editor.DocumentClosed += OnDocumentClosed;
    }

    /// <summary>
    /// Whether a plain save of the target file marks the armed change applied: the editor's advance-on-save setting
    /// (VS Code Hands' wb.advanceOnSave). A save the user made with the explicit "save and advance" command always
    /// does. Null (an editor with no such setting) means every save does.
    /// </summary>
    public Func<bool>? AdvanceOnSave { get; set; }

    /// <summary>
    /// Whether the editor formats a paste in files of this language (VS Code's <c>editor.formatOnPaste</c>): then its
    /// formatter has set the indentation, and the armed indentation is not put back over it. Null: no editor does.
    /// </summary>
    public Func<string, bool>? FormatsOnPaste { get; set; }

    public ArmedChange? Current
    {
        get
        {
            lock (_gate) return _target;
        }
    }

    /// <summary>True once the armed change's edit was seen (it then completes on save).</summary>
    public bool HasMatchedEdit
    {
        get
        {
            lock (_gate) return _matchedEdit;
        }
    }

    /// <summary>
    /// Arms a change; <paramref name="targetRange"/> is the code it replaces (only an edit touching it is the change).
    /// <paramref name="checkSaved"/>, when given, checks the saved file before the paste counts as applied: null when
    /// it holds, else why not (the change then stays armed and the Brain hears Conflict).
    /// </summary>
    public void Arm(ArmedChange change, TextRange? targetRange = null, Func<string, CancellationToken, Task<string?>>? checkSaved = null)
    {
        long generation;
        lock (_gate)
        {
            StopWatchingDelete();
            CancelDeferredCheckLocked();
            _armCts?.Cancel();
            _armCts = new CancellationTokenSource();
            _target = change;
            _matchedEdit = false;
            _armedRange = targetRange;
            _pastedRange = null;
            _pastedBeside = false;
            _pasteCheck = null;
            _checkSaved = checkSaved;
            if (change.Traits.Action == "DeleteFile") WatchForDelete(change);
            generation = ++_armGeneration;
        }
        SendArmState(generation, change, targetRange);
    }

    /// <summary>
    /// Tells the editor the arm state of <paramref name="generation"/> (a change, or none), outside <see cref="_gate"/>.
    /// INVARIANT: the editor ends on the latest state: sends go one at a time, a state older than one already queued is
    /// dropped, and a state queued while another is being sent goes right after it (an Arm racing a Disarm never leaves
    /// the editor armed with nothing armed here).
    /// </summary>
    private void SendArmState(long generation, ArmedChange? change, TextRange? range)
    {
        lock (_sendGate)
        {
            if (generation <= _queuedGeneration) return;
            _queuedGeneration = generation;
            _pendingSend = (change, range);
            if (_sending) return;
            _sending = true;
        }
        while (true)
        {
            (ArmedChange? Change, TextRange? Range) next;
            lock (_sendGate)
            {
                if (_pendingSend is not { } pending)
                {
                    _sending = false;
                    return;
                }
                next = pending;
                _pendingSend = null;
            }
            WatchTargetChanges(next.Change?.FilePath);
            TellArmedChange(next.Change?.FilePath, next.Change == null ? null : next.Range, next.Change?.ExpectedPayload);
        }
    }

    /// <summary>
    /// An editor that shows the armed change itself (or offers its text to a paste, as VS Code Hands' paste provider
    /// does) hears it on arm, and nulls once it ends.
    /// </summary>
    private void TellArmedChange(string? filePath, TextRange? range, string? expectedText)
    {
        if (_editor is not IArmedChangeSink sink) return;
        try
        {
            sink.SetArmedChange(filePath, range, expectedText);
        }
        catch (Exception ex)
        {
            _log($"Telling the editor about the armed change failed: {ex.Message}");
        }
    }

    /// <summary>An editor that reports changes only for watched files is told to watch the target (or nothing).</summary>
    private void WatchTargetChanges(string? filePath)
    {
        if (_editor is not IDocumentWatchScope scope) return;
        try
        {
            scope.WatchDocuments(filePath == null ? Array.Empty<string>() : new[] { filePath });
        }
        catch (Exception ex)
        {
            _log($"Telling the editor which file to watch failed: {ex.Message}");
        }
    }

    /// <summary>Runs once when the change completes (not when it is disarmed).</summary>
    public void OnApplied(string mutationId, Action callback)
    {
        lock (_gate) _appliedListeners[mutationId] = callback;
    }

    /// <summary>
    /// Releases the armed change. A disarm that names a change id or an arm token releases it only when they are its
    /// own: ids recur across tasks and sessions, and a stale disarm must not drop another change's arm.
    /// </summary>
    public bool Disarm(string? mutationId = null, string? armSessionToken = null)
    {
        long? cleared;
        lock (_gate)
        {
            var target = _target;
            if (target == null) return false;
            if (!string.IsNullOrEmpty(mutationId) && target.MutationId != mutationId) return false;
            if (IsToken(armSessionToken) && IsToken(target.ArmSessionToken)
                && !string.Equals(armSessionToken, target.ArmSessionToken, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _appliedListeners.Remove(target.MutationId);
            cleared = ClearLocked();
        }
        if (cleared is { } generation) SendArmState(generation, null, null);
        return true;
    }

    /// <summary>
    /// Marks the armed change applied and tells the Brain. <paramref name="liveText"/> is the file's text now: the next
    /// baseline when the change carries none.
    /// </summary>
    public void Complete(string reason, string? liveText = null, ArmedChange? only = null)
    {
        ArmedChange completed;
        Action? listener;
        long? cleared;
        lock (_gate)
        {
            // With `only`, the change a save was checked for: one armed since then is not completed by that old save.
            if (_target == null || (only != null && !ReferenceEquals(_target, only))) return;
            completed = _target;
            cleared = ClearLocked();
            _appliedListeners.TryGetValue(completed.MutationId, out listener);
            _appliedListeners.Remove(completed.MutationId);
        }
        if (cleared is { } generation) SendArmState(generation, null, null);

        try
        {
            listener?.Invoke();
        }
        catch (Exception ex)
        {
            _log($"Applied callback for [{completed.MutationId}] failed: {ex.Message}");
        }

        _log($"Change [{completed.MutationId}] applied: {reason}");
        _notify(StatusChanged, new
        {
            mutationId = completed.MutationId,
            state = "Applied",
            filePath = completed.FilePath,
            reason,
            armSessionToken = completed.ArmSessionToken,
            nextBaselineText = completed.NextBaselineText ?? (liveText == null ? null : ChangeText.Normalize(liveText)),
        });

        // As VS Code Hands does: a paste the user saved here sends them back to the Brain for the next step; a direct
        // apply was started there and moves nothing.
        if (!ApplyReasons.IsDirectApplyReason(reason)) _notify(FocusBrain, new { });
    }

    public void Dispose()
    {
        _editor.DocumentChanged -= OnDocumentChanged;
        if (_editor is IDocumentSaveDetails details) details.DocumentSavedWithDetails -= OnDocumentSavedWithDetails;
        else _editor.DocumentSaved -= OnDocumentSaved;
        _editor.DocumentClosed -= OnDocumentClosed;
        lock (_gate)
        {
            _disposed = true;
            StopWatchingDelete();
            CancelDeferredCheckLocked();
            _armCts?.Cancel();
            _armCts = null;
        }
    }

    /// <summary>Waits until the editor events received so far have been handled, a check waiting for typing to pause included (for tests).</summary>
    public async Task WhenIdleAsync()
    {
        // Work queued by the work itself (an indent repair after a paste, a deferred check) counts too.
        while (true)
        {
            Task? due;
            lock (_gate) due = _deferredCheck?.Due;
            // Its wait ends by queueing the check (or by being cancelled), so the queue is read after it.
            if (due != null) await due.ConfigureAwait(false);
            Task events;
            lock (_gate) events = _events;
            await events.ConfigureAwait(false);
            lock (_gate)
            {
                if (ReferenceEquals(events, _events) && _deferredCheck == null) return;
            }
        }
    }

    private void Enqueue(Action work)
    {
        lock (_gate)
        {
            _events = _events.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    _log($"Change tracking failed: {ex.Message}");
                }
            }, TaskScheduler.Default);
        }
    }

    private void OnDocumentChanged(DocumentChange change) => Enqueue(() => HandleChange(change));

    private void OnDocumentSaved(string filePath, string text) => OnSaved(filePath, text, advance: false);

    private void OnDocumentSavedWithDetails(DocumentSave save) => OnSaved(save.FilePath, save.Text, save.Advance);

    private void OnSaved(string filePath, string text, bool advance) => Enqueue(() =>
    {
        // A check still waiting for typing to pause runs now: a paste undone just before the save must not complete.
        RunDeferredCheckNow(filePath);
        CheckSavedIndent(filePath, text);
        if (!advance && !AdvancesOnSave()) return;
        ArmedChange target;
        Func<string, CancellationToken, Task<string?>>? check;
        bool beside;
        CancellationToken armEnded;
        lock (_gate)
        {
            if (_target == null || !_matchedEdit || !IsTarget(filePath)) return;
            target = _target;
            check = _checkSaved;
            beside = _pastedBeside;
            armEnded = _armCts?.Token ?? CancellationToken.None;
        }

        // Pasted at the highlight's edge, not over it: when the highlighted code is still all there, the new code sits
        // beside the old. A hand fix since removed the old code.
        if (beside && OldCodeStillThere(target, text))
        {
            ReportBrokenPaste(target, "The code went beside the highlighted code, not over it: the old code is still there.");
            return;
        }

        // The edit was found, but a paste beside the highlighted code instead of over it (or a delete of more than it)
        // can leave a broken file, which an editor with no language server never reports. The check runs as a direct
        // apply's does, within a time limit: this queue holds the editor's later events meanwhile.
        string? broken = null;
        if (check != null)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(armEnded);
            limit.CancelAfter(SavedPasteCheckLimit);
            try
            {
                broken = check(text, limit.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (armEnded.IsCancellationRequested)
            {
                return; // the arm ended meanwhile: nothing to complete
            }
            catch (OperationCanceledException)
            {
                _log($"Checking the save of [{target.MutationId}] took longer than {SavedPasteCheckLimit.TotalSeconds:0} s, so it counts as applied.");
            }
            catch (Exception ex)
            {
                _log($"Checking the save of [{target.MutationId}] failed, so it counts as applied: {ex.Message}");
            }
        }
        if (broken != null)
        {
            string what = target.Traits.IsDelete ? "The delete" : "The paste";
            ReportBrokenPaste(target, $"{what} broke the file's structure: {broken}");
            return;
        }
        Complete("Saved", text, target);
    });

    private bool AdvancesOnSave()
    {
        try
        {
            return AdvanceOnSave?.Invoke() ?? true;
        }
        catch (Exception ex)
        {
            _log($"Reading the advance-on-save setting failed, so the save advances: {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// A saved paste that went wrong (it broke the file, or sits beside the old code): the Brain hears Conflict, and the
    /// change stays armed, so undoing the paste and pasting over the highlighted code (or fixing the file) then saving
    /// completes it.
    /// </summary>
    private void ReportBrokenPaste(ArmedChange target, string what)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
        }
        string message = target.Traits.IsDelete
            ? $"{what} Undo it and delete only the highlighted code, then save."
            : $"{what} Undo it and paste over the highlighted code, then save.";
        _log($"Change [{target.MutationId}] not applied: {message}");
        _notify(StatusChanged, new
        {
            mutationId = target.MutationId,
            state = "Conflict",
            filePath = target.FilePath,
            reason = message,
            armSessionToken = target.ArmSessionToken,
        });
        _ = ShowLoggedAsync("Contrepoint: " + message);
    }

    private async Task ShowLoggedAsync(string message)
    {
        try
        {
            await _editor.ShowMessageAsync(message, isWarning: true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log($"Could not show '{message}' in the editor: {ex.Message}");
        }
    }

    private void OnDocumentClosed(string filePath) => Enqueue(() =>
    {
        ArmedChange? target;
        lock (_gate)
        {
            target = _target;
            if (target == null || !IsTarget(filePath)) return;
        }
        if (Disarm(target.MutationId)) NotifyDisarmed(target, "DocumentClosed");
    });

    private void HandleChange(DocumentChange change)
    {
        ArmedChange target;
        TextRange? armedRange;
        lock (_gate)
        {
            if (_target == null || !IsTarget(change.FilePath) || change.VersionAfter <= _target.ArmedVersion) return;
            target = _target;
            armedRange = _armedRange;
            _armedRange = Shift(_armedRange, change.Edits);
        }

        bool TouchesTarget(TextEdit edit) => armedRange == null || Touches(edit.Range, armedRange.Value);

        // A delete is any edit of the highlighted code.
        if (target.Traits.IsDelete)
        {
            if (change.Edits.Any(TouchesTarget)) MarkMatched(target, null);
            return;
        }
        if (target.Traits.Action == "DeleteFile") return;

        // The expected code pasted over the highlighted range is the change; a paste elsewhere is not.
        foreach (var edit in change.Edits)
        {
            if (!TouchesTarget(edit) || !ChangeText.IsSemanticMatch(edit.Text, target.ExpectedPayload)) continue;
            // Only touching the highlight's edge (the caret at it): for a change that replaces code, the save then
            // checks the old code is gone. An insertion's highlight is where the code goes, so touching it is the paste.
            bool beside = !target.Traits.IsInsert && armedRange is { } highlighted && !Overlaps(edit.Range, highlighted);
            MarkMatched(target, PastedRange(edit), beside);
            CheckPastedIndent(target, change, edit);
            return;
        }

        // Any other change: checked once typing pauses, on the latest text (the locator costs milliseconds a file).
        TimeSpan delay = AnchorCheckDelay;
        if (delay > TimeSpan.Zero) DeferCheck(target, change, delay);
        else CheckStillArmed(target, change);
    }

    /// <summary>
    /// Runs <see cref="CheckStillArmed"/> <paramref name="delay"/> after this change, on the queue, unless another change
    /// of the file comes first (it restarts the wait), or the arm, a paste or a save ends the wait.
    /// </summary>
    private void DeferCheck(ArmedChange target, DocumentChange change, TimeSpan delay)
    {
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_target, target)) return;
            CancelDeferredCheckLocked();
            var timer = new CancellationTokenSource();
            var check = new DeferredCheck(target, change, timer);
            check.Due = Task.Delay(delay, timer.Token).ContinueWith(waited =>
            {
                if (!waited.IsCanceled) Enqueue(() => RunDeferredCheck(check));
            }, TaskScheduler.Default);
            _deferredCheck = check;
        }
    }

    private void RunDeferredCheck(DeferredCheck check)
    {
        lock (_gate)
        {
            // Replaced by a later change's, or ended (an arm, a disarm, a paste, a save, the tracker's dispose): its
            // timer was disposed then.
            if (!ReferenceEquals(_deferredCheck, check)) return;
            _deferredCheck = null;
            check.Timer.Dispose();
            if (_disposed) return;
        }
        CheckStillArmed(check.Target, check.Change);
    }

    /// <summary>The check still waiting for typing to pause, run now (on the queue) for a save of the target file.</summary>
    private void RunDeferredCheckNow(string filePath)
    {
        DeferredCheck? check;
        lock (_gate)
        {
            check = _deferredCheck;
            if (check == null || !IsTarget(filePath)) return;
            CancelDeferredCheckLocked();
        }
        CheckStillArmed(check.Target, check.Change);
    }

    /// <summary>
    /// Drops the check waiting for typing to pause (under <see cref="_gate"/>). Its timer is cancelled and disposed here,
    /// as one that ran out is by <see cref="RunDeferredCheck"/>: only the code that takes a check from
    /// <see cref="_deferredCheck"/> disposes its timer, so it is disposed once and never cancelled after.
    /// </summary>
    private void CancelDeferredCheckLocked()
    {
        if (_deferredCheck is not { } check) return;
        _deferredCheck = null;
        check.Timer.Cancel();
        check.Timer.Dispose();
    }

    /// <summary>
    /// After a change of the target file that was not the paste: a paste seen before was undone or overwritten when it
    /// is gone, and the arm ends once its anchor is no longer in the file. Only while <paramref name="target"/> is armed.
    /// </summary>
    private void CheckStillArmed(ArmedChange target, DocumentChange change)
    {
        bool matched;
        TextRange? pasted;
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            matched = _matchedEdit;
            pasted = _pastedRange;
        }
        string text = change.TextAfter();

        if (matched)
        {
            // Pasted already: was it undone or overwritten (Ctrl+Z)?
            bool stillThere = pasted != null && ChangeText.IsSemanticMatch(TextIn(text, pasted.Value), target.ExpectedPayload);
            if (!stillThere && target.ExpectedPayload.Trim().Length > 0)
            {
                stillThere = Find(change.FilePath, text, target.ExpectedPayload);
            }
            if (stillThere) return;

            lock (_gate)
            {
                if (!ReferenceEquals(_target, target)) return;
                _pastedRange = null;
                _matchedEdit = false;
                _pastedBeside = false;
                // The paste is gone: its lines are not checked again at save.
                _pasteCheck = null;
            }
        }

        // Not (or no longer) pasted: the arm holds only while its anchor is still in the file.
        if (!string.IsNullOrWhiteSpace(target.Anchor) && !Find(change.FilePath, text, target.Anchor!))
        {
            // Only this change's arm: one armed while the file was read stays.
            long? cleared;
            lock (_gate)
            {
                if (!ReferenceEquals(_target, target)) return;
                _appliedListeners.Remove(target.MutationId);
                cleared = ClearLocked();
            }
            if (cleared is { } generation) SendArmState(generation, null, null);
            NotifyDisarmed(target, "AnchorLost");
        }
    }

    /// <summary>The check of the target file waiting for typing to pause: the latest change, and the wait.</summary>
    private sealed class DeferredCheck(ArmedChange target, DocumentChange change, CancellationTokenSource timer)
    {
        public ArmedChange Target { get; } = target;
        public DocumentChange Change { get; } = change;
        public CancellationTokenSource Timer { get; } = timer;
        public Task Due { get; set; } = Task.CompletedTask;
    }

    private void MarkMatched(ArmedChange target, TextRange? pastedRange, bool beside = false)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            // The paste wins over a check still waiting for typing to pause.
            CancelDeferredCheckLocked();
            _matchedEdit = true;
            _pastedBeside = beside;
            if (pastedRange != null) _pastedRange = pastedRange;
        }
    }

    /// <summary>
    /// The paste matched the armed text with whitespace ignored; this compares its indentation, which that match cannot
    /// see (VS Code Hands: checkPastedIndent). A paste starting a line whose code is exactly the armed code but whose
    /// indentation differs gets the armed indentation back, as its own edit right after the paste, while the buffer is
    /// still as pasted. Never when the code differs (the user's edit). A diagnostic: a failure only logs.
    /// </summary>
    private void CheckPastedIndent(ArmedChange target, DocumentChange change, TextEdit edit)
    {
        var start = edit.Range.Start;
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            // A paste starting mid-line cannot be read back line by line at save.
            _pasteCheck = new PasteCheck(target.MutationId, start.Character == 0 ? start.Line : null);
        }
        try
        {
            var result = _locator.CheckPastedIndentation(edit.Text, target.ExpectedPayload);
            if (result.Mismatch is not { } mismatch) return;
            ReportIndentMismatch(target.MutationId, mismatch, start.Line + result.FirstLine, "in the paste itself");
            lock (_gate)
            {
                if (_pasteCheck != null && _pasteCheck.MutationId == target.MutationId) _pasteCheck.Warned = true;
            }

            if (start.Character != 0 || result.Repairs is not { Count: > 0 } lines) return;
            if (FormatsOnPaste?.Invoke(LanguageIds.Of(target.FilePath)) == true)
            {
                _log($"[{target.MutationId}] The editor formats pastes in this file's language; its indentation is left as formatted.");
                return;
            }
            // Its own step on the queue, so the editor's answer is not awaited inside this change's handling.
            Enqueue(() => RestoreIndent(target, change, start.Line, edit.Text, lines));
        }
        catch (Exception ex)
        {
            _log($"Checking the indentation of the paste of [{target.MutationId}] failed: {ex.Message}");
        }
    }

    private void RestoreIndent(ArmedChange target, DocumentChange change, int startLine, string pasted, IReadOnlyList<IndentRepair> repairs)
    {
        CancellationToken armEnded;
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            armEnded = _armCts?.Token ?? CancellationToken.None;
        }
        var (range, text) = IndentRepairEdit(startLine, pasted, repairs);
        // Only while the buffer is as pasted (its version then): anything typed since is the user's. Within a time limit,
        // as the check of a save: this queue holds the editor's later events meanwhile.
        int? applied;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(armEnded))
        {
            limit.CancelAfter(SavedPasteCheckLimit);
            try
            {
                applied = _editor.ApplyEditAsync(change.FilePath, range, ChangeText.WithLineEndingsOf(text, change.TextAfter()), change.VersionAfter, limit.Token)
                    .GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (armEnded.IsCancellationRequested)
            {
                return; // the arm ended meanwhile: its paste is no longer followed
            }
            catch (OperationCanceledException)
            {
                _log($"[{target.MutationId}] Indentation not restored: the editor did not apply the edit within {SavedPasteCheckLimit.TotalSeconds:0} s.");
                return;
            }
        }
        _log(applied != null
            ? $"[{target.MutationId}] Restored the armed indentation of {repairs.Count} pasted line(s)."
            : $"[{target.MutationId}] Indentation not restored: the pasted lines changed meanwhile.");
    }

    /// <summary>
    /// One edit re-indenting the pasted lines <paramref name="repairs"/> names: from the first of them to the end of the
    /// last (only its pasted part), every line between kept as pasted.
    /// </summary>
    internal static (TextRange Range, string Text) IndentRepairEdit(int startLine, string pasted, IReadOnlyList<IndentRepair> repairs)
    {
        // Lines at even indexes, the line breaks between them at odd ones.
        string[] parts = Regex.Split(pasted, "(\r\n|\n|\r)");
        var byLine = repairs.ToDictionary(r => r.PastedLine);
        int first = repairs.Min(r => r.PastedLine), last = repairs.Max(r => r.PastedLine);
        var text = new StringBuilder();
        for (int line = first; line <= last; line++)
        {
            string current = parts[2 * line];
            text.Append(byLine.TryGetValue(line, out var r) ? r.ExpectedIndent + current.Substring(Math.Min(r.ActualIndentLength, current.Length)) : current);
            if (line < last) text.Append(parts[2 * line + 1]);
        }
        return (new TextRange(new TextPosition(startLine + first, 0), new TextPosition(startLine + last, parts[2 * last].Length)), text.ToString());
    }

    /// <summary>At save: the pasted lines again, which shows an indent lost after the paste (a formatter, a plugin). Logged only.</summary>
    private void CheckSavedIndent(string filePath, string text)
    {
        ArmedChange? target;
        PasteCheck? check;
        lock (_gate)
        {
            target = _target;
            check = _pasteCheck;
            if (target == null || check == null || check.Warned || check.StartLine == null || check.MutationId != target.MutationId || !IsTarget(filePath)) return;
        }
        try
        {
            var result = _locator.CheckSavedIndentation(text, check.StartLine.Value, target.ExpectedPayload);
            if (result.Mismatch is not { } mismatch) return;
            ReportIndentMismatch(target.MutationId, mismatch, result.FirstLine, "after the paste, before the save");
            lock (_gate) check.Warned = true;
        }
        catch (Exception ex)
        {
            // A diagnostic only: it must never stand in the save's way.
            _log($"Indentation check at save failed: {ex.Message}");
        }
    }

    /// <summary>Logged only: the paste is repaired (above) or the user sees the lines; the log keeps when and how for a report.</summary>
    private void ReportIndentMismatch(string mutationId, IndentMismatch m, int firstLine, string when)
    {
        int fileLine = firstLine + m.Line + 1;
        _log($"[{mutationId}] Indentation changed {when}: line {fileLine} has {m.ActualWidth} leading columns, " +
            $"the change has {m.ExpectedWidth}. Expected {JsonSerializer.Serialize(m.ExpectedLine)}, " +
            $"found {JsonSerializer.Serialize(m.ActualLine)}.");
    }

    /// <summary>Where the armed change was pasted: its first line, null when the paste started mid-line.</summary>
    private sealed class PasteCheck(string mutationId, int? startLine)
    {
        public string MutationId { get; } = mutationId;
        public int? StartLine { get; } = startLine;
        public bool Warned { get; set; }
    }

    /// <summary>
    /// True when the highlighted code still occurs in <paramref name="savedText"/> as often as it did when the change was
    /// armed (whitespace aside): nothing replaced it. A highlight of a few characters (a lone brace) says nothing.
    /// </summary>
    internal static bool OldCodeStillThere(ArmedChange target, string savedText)
    {
        string old = Squash(target.HighlightedText ?? "");
        if (old.Length < 4 || target.HighlightedCount <= 0) return false;
        return CountOf(Squash(savedText), old) >= target.HighlightedCount;
    }

    /// <summary>How often <paramref name="code"/> occurs in <paramref name="text"/>, whitespace aside.</summary>
    internal static int CountSquashed(string text, string code)
    {
        string squashed = Squash(code);
        return squashed.Length == 0 ? 0 : CountOf(Squash(text), squashed);
    }

    private static string Squash(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c)) builder.Append(c);
        }
        return builder.ToString();
    }

    private static int CountOf(string text, string part)
    {
        int count = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private bool Find(string filePath, string text, string anchor) =>
        _locator.HasAnchor(new OpenDocument(filePath, text, 0, LanguageIds.Of(filePath), false), anchor);

    private void NotifyDisarmed(ArmedChange target, string reason)
    {
        lock (_gate)
        {
            // Disposed meanwhile (the session ended): its editor and the Brain are no longer this tracker's to tell.
            if (_disposed) return;
        }
        _log($"Change [{target.MutationId}] disarmed: {reason}");
        // INVARIANT: a change the editor releases on its own keeps no highlight: the Brain is only told about the
        // release and sends no clear for it.
        _ = EditorHighlights.ClearLoggedAsync(_editor, _log);
        _notify(Disarmed, new { mutationId = target.MutationId, armSessionToken = target.ArmSessionToken, reason });
    }

    /// <summary>
    /// The target file itself, by full path (case and separators aside). Never by bare file name: another
    /// Program.cs, or a temp copy of the file, is not the target.
    /// </summary>
    private bool IsTarget(string filePath)
    {
        var target = _target;
        return target != null && WorkspaceFiles.SamePath(filePath, target.FilePath);
    }

    /// <summary>
    /// Ends the arm (under <see cref="_gate"/>). The generation whose "nothing armed" the caller sends to the editor once
    /// out of the lock (<see cref="SendArmState"/>); null when nothing was armed.
    /// </summary>
    private long? ClearLocked()
    {
        StopWatchingDelete();
        CancelDeferredCheckLocked();
        long? cleared = _target != null ? ++_armGeneration : null;
        _target = null;
        _matchedEdit = false;
        _armedRange = null;
        _pastedRange = null;
        _pastedBeside = false;
        _pasteCheck = null;
        _checkSaved = null;
        _armCts?.Cancel();
        _armCts = null;
        return cleared;
    }

    /// <summary>A DeleteFile change is made when the file goes, by whatever means (the user deletes it in the editor or Explorer).</summary>
    private void WatchForDelete(ArmedChange change)
    {
        string? folder = Path.GetDirectoryName(change.FilePath);
        if (folder == null || !Directory.Exists(folder)) return;
        try
        {
            var watcher = new FileSystemWatcher(folder, Path.GetFileName(change.FilePath)) { IncludeSubdirectories = false };
            void Gone(object _, FileSystemEventArgs __) => Enqueue(() =>
            {
                if (ReferenceEquals(Current, change) && !File.Exists(change.FilePath)) Complete("File deleted", only: change);
            });
            watcher.Deleted += Gone;
            watcher.Renamed += (s, e) => Gone(s, e);
            watcher.EnableRaisingEvents = true;
            _deleteWatcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _log($"Cannot watch '{change.FilePath}' for its deletion: {ex.Message}");
        }
    }

    private void StopWatchingDelete()
    {
        _deleteWatcher?.Dispose();
        _deleteWatcher = null;
    }

    private static bool IsToken(string? token) => !string.IsNullOrEmpty(token) && token != "00000000-0000-0000-0000-000000000000";

    /// <summary>True when the ranges overlap or meet (a paste at the caret right at the edge counts).</summary>
    private static bool Touches(TextRange a, TextRange b) => !IsBefore(a.End, b.Start) && !IsBefore(b.End, a.Start);

    /// <summary>True when the ranges share text, not only an edge.</summary>
    private static bool Overlaps(TextRange a, TextRange b) => IsBefore(a.Start, b.End) && IsBefore(b.Start, a.End);

    private static bool IsBefore(TextPosition a, TextPosition b) => a.Line < b.Line || (a.Line == b.Line && a.Character < b.Character);

    /// <summary>Moves the armed range with edits above it and grows or shrinks it with edits inside it.</summary>
    internal static TextRange? Shift(TextRange? armed, IReadOnlyList<TextEdit> edits)
    {
        if (armed == null) return null;
        var range = armed.Value;
        // INVARIANT: bottom-up: every edit's range is in the text before the event, so an edit further down has to be
        // judged before one above it moves the range. VS Code sends them so, Visual Studio top-down.
        foreach (var edit in edits.OrderByDescending(e => e.Range.Start.Line).ThenByDescending(e => e.Range.Start.Character))
        {
            int delta = edit.Text.Split('\n').Length - 1 - (edit.Range.End.Line - edit.Range.Start.Line);
            if (delta == 0) continue;
            if (edit.Range.End.Line < range.Start.Line)
            {
                range = new TextRange(new TextPosition(range.Start.Line + delta, range.Start.Character), new TextPosition(range.End.Line + delta, range.End.Character));
            }
            else if (edit.Range.Start.Line <= range.End.Line)
            {
                range = new TextRange(range.Start, new TextPosition(Math.Max(range.Start.Line, range.End.Line + delta), range.End.Character));
            }
        }
        return range;
    }

    private static TextRange PastedRange(TextEdit edit)
    {
        var start = edit.Range.Start;
        string[] lines = edit.Text.Split('\n');
        int endLine = start.Line + lines.Length - 1;
        int endCharacter = lines.Length == 1 ? start.Character + edit.Text.Length : lines[lines.Length - 1].Length;
        return new TextRange(start, new TextPosition(endLine, endCharacter));
    }

    /// <summary>The text of <paramref name="range"/> in <paramref name="text"/>, line endings normalized.</summary>
    internal static string TextIn(string text, TextRange range)
    {
        string[] lines = ChangeText.Normalize(text).Split('\n');
        if (range.Start.Line >= lines.Length) return "";
        int endLine = Math.Min(range.End.Line, lines.Length - 1);
        var parts = new List<string>();
        for (int line = range.Start.Line; line <= endLine; line++)
        {
            string current = lines[line];
            int from = line == range.Start.Line ? Math.Min(range.Start.Character, current.Length) : 0;
            int to = line == endLine ? Math.Min(range.End.Character, current.Length) : current.Length;
            parts.Add(to > from ? current.Substring(from, to - from) : "");
        }
        return string.Join("\n", parts);
    }
}
