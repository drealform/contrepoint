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
/// A change armed by Arm & Locate (or applied directly, armed and completed at once). <see cref="TextBefore"/> is the
/// file as it was armed: the change counts as made once its place no longer reads so.
/// </summary>
public sealed record ArmedChange(
    string MutationId,
    string FilePath,
    MutationTraits Traits,
    string ExpectedPayload,
    string? ArmSessionToken,
    string? NextBaselineText,
    int ArmedVersion,
    string? TextBefore = null);

/// <summary>
/// Follows the armed change until the user has made it: its place was edited and the file is then saved (a save that
/// advances: <see cref="AdvanceOnSave"/>). The Brain gets <c>editor/mutationStatusChanged</c> (Applied).
/// INVARIANT: what the user wrote there is never judged, neither against the generated code nor for being valid: the
/// developer decides, and the editor or the build says what is broken. Only an untouched or undone place is not the change.
/// The arm ends on its own, with <c>editor/mutationDisarmed</c>, when the target file closes. Editor events are handled in
/// order on a background queue.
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
    private bool _placeEdited;
    // The change's place: as armed (in TextBefore), and as the edits since moved and resized it.
    private TextRange? _armedAt;
    private TextRange? _armedRange;
    // Where the armed change was pasted, so its indentation is checked again at save; one warning per change.
    private PasteCheck? _pasteCheck;
    // Ends with the arm: an indentation repair still running then stops.
    private CancellationTokenSource? _armCts;
    // Each arm and each end of one, in order (under _gate); what the editor is told follows it (SendArmState).
    private long _armGeneration;
    private readonly object _sendGate = new();
    private long _queuedGeneration;
    private (ArmedChange? Change, TextRange? Range)? _pendingSend;
    private bool _sending;

    // Set by Dispose (under _gate): nothing is told after it.
    private bool _disposed;

    /// <summary>How long putting a paste's indentation back may hold the event queue.</summary>
    internal static TimeSpan IndentRepairLimit { get; set; } = TimeSpan.FromSeconds(5);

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

    /// <summary>True once the armed change's place was edited (a save then completes it, unless the edit was undone).</summary>
    public bool IsPlaceEdited
    {
        get
        {
            lock (_gate) return _placeEdited;
        }
    }

    /// <summary>
    /// Arms a change; <paramref name="targetRange"/> is its place: the code it replaces, or where an insertion goes (null:
    /// the whole file). Only an edit touching it is the change.
    /// </summary>
    public void Arm(ArmedChange change, TextRange? targetRange = null)
    {
        long generation;
        lock (_gate)
        {
            StopWatchingDelete();
            _armCts?.Cancel();
            _armCts = new CancellationTokenSource();
            _target = change;
            _placeEdited = false;
            _armedAt = targetRange;
            _armedRange = targetRange;
            _pasteCheck = null;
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
            Task events;
            lock (_gate) events = _events;
            await events.ConfigureAwait(false);
            lock (_gate)
            {
                if (ReferenceEquals(events, _events)) return;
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

    private void OnDocumentSaved(string filePath, string text) => OnSaved(new DocumentSave(filePath, text, Advance: false));

    private void OnDocumentSavedWithDetails(DocumentSave save) => OnSaved(save);

    private void OnSaved(DocumentSave save) => Enqueue(() =>
    {
        // The editor's auto-save says nothing about the user being done: the change stays armed until they save themselves.
        if (save.Automatic && !save.Advance) return;
        var (filePath, text) = (save.FilePath, save.Text);
        ArmedChange target;
        lock (_gate)
        {
            if (_target == null || !_placeEdited || !IsTarget(filePath) || IsPlaceAsArmed(_target, text)) return;
            target = _target;
        }
        CheckSavedIndent(filePath, text);
        if (save.Advance || AdvancesOnSave()) Complete("Saved", text, target);
    });

    /// <summary>
    /// The place reads as it did when the change was armed, whitespace aside: its edit was undone, or only reformatted it
    /// (under <see cref="_gate"/>). Never for a change that only alters whitespace: there an edit of the place is the change.
    /// </summary>
    private bool IsPlaceAsArmed(ArmedChange target, string text)
    {
        if (target.TextBefore is not { } before) return false;
        string now = Squash(text), then = Squash(before);
        bool asArmed = now == then
            || (_armedAt is { } armedAt && _armedRange is { } range && Squash(LinesOf(text, range)) == Squash(LinesOf(before, armedAt)));
        return asArmed && Squash(_armedAt is { } at ? TextIn(before, at) : before) != Squash(target.ExpectedPayload);
    }

    /// <summary>
    /// Where the untouched place is after an edit around it, or null when that edit changed it: its lines still follow each
    /// other in <paramref name="text"/>, as often as when it was armed (blank lines and indentation aside). An insertion's
    /// place is between two lines, so both are looked for. The armed code in <paramref name="edit"/> is the change being made.
    /// </summary>
    private TextRange? MovedPlace(ArmedChange target, string text, string edit)
    {
        if (target.TextBefore is not { } before || _armedAt is not { } at) return null;
        string payload = Squash(target.ExpectedPayload);
        if (payload.Length > 0 && Squash(edit).Contains(payload) && !Squash(before).Contains(payload)) return null;

        var old = CodeLines(before);
        bool atLineStart = at.Start.Character == 0;
        int first, count, above = 0;
        if (target.Traits.IsInsert)
        {
            above = old.Count(l => l.Line < at.Start.Line || (l.Line == at.Start.Line && !atLineStart));
            first = Math.Max(0, above - 1);
            count = Math.Min(old.Count, above + 1) - first;
        }
        else
        {
            int last = at.End.Character == 0 && at.End.Line > at.Start.Line ? at.End.Line - 1 : at.End.Line;
            first = old.Count(l => l.Line < at.Start.Line);
            count = old.Count(l => l.Line >= at.Start.Line && l.Line <= last);
        }
        if (count == 0) return null;

        var code = old.Skip(first).Take(count).Select(l => l.Code).ToList();
        var now = CodeLines(text);
        var then = Occurrences(old, code);
        var found = Occurrences(now, code);
        if (found.Count < then.Count) return null;
        int start = found[then.IndexOf(first)];
        string[] lines = ChangeText.Normalize(text).Split('\n');
        if (target.Traits.IsInsert)
        {
            bool afterLine = above > first && (!atLineStart || count == 1);
            int line = now[start + (above > first && !afterLine ? 1 : 0)].Line;
            return TextRange.At(new TextPosition(line, afterLine ? lines[line].Length : 0));
        }
        int end = now[start + count - 1].Line;
        return new TextRange(new TextPosition(now[start].Line, 0), new TextPosition(end, lines[end].Length));
    }

    /// <summary>The lines with code, each with its number and its text without whitespace.</summary>
    private static List<(int Line, string Code)> CodeLines(string text) =>
        ChangeText.Normalize(text).Split('\n').Select((l, i) => (Line: i, Code: Squash(l))).Where(l => l.Code.Length > 0).ToList();

    private static List<int> Occurrences(List<(int Line, string Code)> lines, List<string> code) =>
        Enumerable.Range(0, Math.Max(0, lines.Count - code.Count + 1))
            .Where(i => code.Select((c, k) => lines[i + k].Code == c).All(same => same)).ToList();

    /// <summary>The whole lines <paramref name="range"/> touches: an insertion's place is a point, which has no text itself.</summary>
    private static string LinesOf(string text, TextRange range) =>
        TextIn(text, new TextRange(new TextPosition(range.Start.Line, 0), new TextPosition(range.End.Line, int.MaxValue)));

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

        if (target.Traits.Action == "DeleteFile") return;

        var edits = change.Edits.Where(edit => armedRange == null || Touches(edit.Range, armedRange.Value)).ToList();
        if (edits.Count == 0) return;
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            // One edit around the place (a formatter, a reload from disk, Neovim's changes of one moment) that left the
            // place itself alone only moved it.
            if (!_placeEdited && armedRange is { } place && edits.Count == 1 && Surrounds(change, edits[0], place)
                && MovedPlace(target, change.TextAfter(), edits[0].Text) is { } moved)
            {
                _armedRange = moved;
                return;
            }
            _placeEdited = true;
        }

        // The armed code as it was pasted: an indentation the paste lost is put back. Anything else is the user's own.
        if (!target.Traits.IsDelete && edits.FirstOrDefault(edit => ChangeText.IsSemanticMatch(edit.Text, target.ExpectedPayload)) is { Text: not null } paste)
        {
            CheckPastedIndent(target, change, paste);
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
            limit.CancelAfter(IndentRepairLimit);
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
                _log($"[{target.MutationId}] Indentation not restored: the editor did not apply the edit within {IndentRepairLimit.TotalSeconds:0} s.");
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

    private static string Squash(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (!char.IsWhiteSpace(c)) builder.Append(c);
        }
        return builder.ToString();
    }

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
        long? cleared = _target != null ? ++_armGeneration : null;
        _target = null;
        _placeEdited = false;
        _armedAt = null;
        _armedRange = null;
        _pasteCheck = null;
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

    /// <summary>
    /// The edit reaches past the place on both sides, or up to the file's own start or end where the place is there: a
    /// reload or a formatter can replace the whole text. Anywhere else an edit from the place's very edge is the user's
    /// own code beside it. An edit of exactly the place never surrounds it.
    /// </summary>
    private static bool Surrounds(DocumentChange change, TextEdit edit, TextRange place)
    {
        if (edit.Range == place) return false;
        bool fromAbove = IsBefore(edit.Range.Start, place.Start) || (edit.Range.Start == place.Start && place.Start == new TextPosition(0, 0));
        bool toBelow = IsBefore(place.End, edit.Range.End) || (edit.Range.End == place.End && ReachesTheEnd(change, edit));
        return fromAbove && toBelow;
    }

    private static bool ReachesTheEnd(DocumentChange change, TextEdit edit)
    {
        if (change.Edits.Count != 1) return false;
        string[] lines = ChangeText.Normalize(change.TextAfter()).Split('\n');
        return PastedRange(edit).End == new TextPosition(lines.Length - 1, lines[^1].Length);
    }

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
