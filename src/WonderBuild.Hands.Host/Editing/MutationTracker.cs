using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Editing;

/// <summary>A change armed by Arm & Locate (or applied directly, armed and completed at once).</summary>
public sealed record ArmedChange(
    string MutationId,
    string FilePath,
    MutationTraits Traits,
    string ExpectedPayload,
    string? Anchor,
    string? ArmSessionToken,
    string? NextBaselineText,
    int ArmedVersion);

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

    /// <summary>Arms a change; <paramref name="targetRange"/> is the code it replaces (only an edit touching it is the change).</summary>
    public void Arm(ArmedChange change, TextRange? targetRange = null)
    {
        lock (_gate)
        {
            StopWatchingDelete();
            _target = change;
            _matchedEdit = false;
            _armedRange = targetRange;
            _pastedRange = null;
            if (change.Traits.Action == "DeleteFile") WatchForDelete(change);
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
    public void Complete(string reason, string? liveText = null)
    {
        ArmedChange completed;
        Action? listener;
        lock (_gate)
        {
            if (_target == null) return;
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
    }

    public void Dispose()
    {
        _editor.DocumentChanged -= OnDocumentChanged;
        _editor.DocumentSaved -= OnDocumentSaved;
        _editor.DocumentClosed -= OnDocumentClosed;
        lock (_gate) StopWatchingDelete();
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
        lock (_gate)
        {
            if (_target == null || !_matchedEdit || !IsTarget(filePath)) return;
        }
        Complete("Saved", text);
    });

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
            MarkMatched(target, PastedRange(edit));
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
            }
        }

        // Not (or no longer) pasted: the arm holds only while its anchor is still in the file.
        if (!string.IsNullOrWhiteSpace(target.Anchor) && !Find(change.FilePath, text, target.Anchor!))
        {
            if (Disarm(target.MutationId)) NotifyDisarmed(target, "AnchorLost");
        }
    }

    private void MarkMatched(ArmedChange target, TextRange? pastedRange)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_target, target)) return;
            _matchedEdit = true;
            if (pastedRange != null) _pastedRange = pastedRange;
        }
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
        _target = null;
        _matchedEdit = false;
        _armedRange = null;
        _pastedRange = null;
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
