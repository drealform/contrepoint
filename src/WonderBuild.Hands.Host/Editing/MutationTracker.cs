using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
/// Follows the armed change until the user has made it (VS Code Hands: mutationStateMachine.ts and
/// editorDocumentBridge.ts). The change counts as made once its edit is seen in the target file (the expected code
/// pasted over the highlighted range, or for a delete, the highlighted code edited) and the file is then saved; the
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
    // Ends with the arm: a check of a save still running then stops.
    private CancellationTokenSource? _armCts;

    /// <summary>How long the check of a saved paste may take (it asks the editor for symbols); past it the paste counts.</summary>
    internal static TimeSpan SavedPasteCheckLimit { get; set; } = TimeSpan.FromSeconds(5);
    private FileSystemWatcher? _deleteWatcher;

    public MutationTracker(IEditorHost editor, CoreLocator locator, Action<string, object?> notify, Action<string> log)
    {
        _editor = editor;
        _locator = locator;
        _notify = notify;
        _log = log;
        _editor.DocumentChanged += OnDocumentChanged;
        _editor.DocumentSaved += OnDocumentSaved;
        _editor.DocumentClosed += OnDocumentClosed;
    }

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
        lock (_gate)
        {
            StopWatchingDelete();
            _armCts?.Cancel();
            _armCts = new CancellationTokenSource();
            _target = change;
            _matchedEdit = false;
            _armedRange = targetRange;
            _pastedRange = null;
            _pastedBeside = false;
            _checkSaved = checkSaved;
            if (change.Traits.Action == "DeleteFile") WatchForDelete(change);
        }
        WatchTargetChanges(change.FilePath);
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
            ClearLocked();
            return true;
        }
    }

    /// <summary>
    /// Marks the armed change applied and tells the Brain. <paramref name="liveText"/> is the file's text now: the next
    /// baseline when the change carries none.
    /// </summary>
    public void Complete(string reason, string? liveText = null, ArmedChange? only = null)
    {
        ArmedChange completed;
        Action? listener;
        lock (_gate)
        {
            // With `only`, the change a save was checked for: one armed since then is not completed by that old save.
            if (_target == null || (only != null && !ReferenceEquals(_target, only))) return;
            completed = _target;
            ClearLocked();
            _appliedListeners.TryGetValue(completed.MutationId, out listener);
            _appliedListeners.Remove(completed.MutationId);
        }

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
        if (!DirectApplyReasons.IsDirect(reason)) _notify(FocusBrain, new { });
    }

    public void Dispose()
    {
        _editor.DocumentChanged -= OnDocumentChanged;
        _editor.DocumentSaved -= OnDocumentSaved;
        _editor.DocumentClosed -= OnDocumentClosed;
        lock (_gate)
        {
            StopWatchingDelete();
            _armCts?.Cancel();
            _armCts = null;
        }
    }

    /// <summary>Waits until the editor events received so far have been handled (for tests).</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate) return _events;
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

    private void OnDocumentSaved(string filePath, string text) => Enqueue(() =>
    {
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
            return;
        }

        string text = change.TextAfter();
        bool matched;
        TextRange? pasted;
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            matched = _matchedEdit;
            pasted = _pastedRange;
        }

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
            }
        }

        // Not (or no longer) pasted: the arm holds only while its anchor is still in the file.
        if (!string.IsNullOrWhiteSpace(target.Anchor) && !Find(change.FilePath, text, target.Anchor!))
        {
            if (Disarm(target.MutationId)) NotifyDisarmed(target, "AnchorLost");
        }
    }

    private void MarkMatched(ArmedChange target, TextRange? pastedRange, bool beside = false)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            _matchedEdit = true;
            _pastedBeside = beside;
            if (pastedRange != null) _pastedRange = pastedRange;
        }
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
        _locator.FindAnchor(new OpenDocument(filePath, text, 0, LanguageIds.Of(filePath), false), anchor) != null;

    private void NotifyDisarmed(ArmedChange target, string reason)
    {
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

    private void ClearLocked()
    {
        StopWatchingDelete();
        if (_target != null) WatchTargetChanges(null);
        _target = null;
        _matchedEdit = false;
        _armedRange = null;
        _pastedRange = null;
        _pastedBeside = false;
        _checkSaved = null;
        _armCts?.Cancel();
        _armCts = null;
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
                if (ReferenceEquals(Current, change) && !File.Exists(change.FilePath)) Complete("File deleted");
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
    private static TextRange? Shift(TextRange? armed, IReadOnlyList<TextEdit> edits)
    {
        if (armed == null) return null;
        var range = armed.Value;
        foreach (var edit in edits)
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
