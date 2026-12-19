using WonderBuild.Hands.Host.Editing;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The check of a saved paste: its time limit, and that it completes only the change it was checked for.</summary>
public sealed class MutationTrackerTests : IDisposable
{
    private const string Text = "export function total(items: number[]): number {\n  let sum = 0;\n  return sum;\n}\n";
    private static readonly CoreLocator Locator = new();
    private static readonly TextRange Highlight = new(new TextPosition(2, 2), new TextPosition(2, 13)); // "return sum;"

    private readonly FakeEditorHost _editor = new();
    private readonly List<(string Method, object? Payload)> _notes = new();
    private readonly MutationTracker _tracker;
    private readonly TimeSpan _limit = MutationTracker.SavedPasteCheckLimit;

    public MutationTrackerTests()
    {
        _tracker = new MutationTracker(_editor, Locator, (m, p) => { lock (_notes) _notes.Add((m, p)); }, _ => { });
    }

    public void Dispose()
    {
        MutationTracker.SavedPasteCheckLimit = _limit;
        _tracker.Dispose();
        _editor.Dispose();
    }

    private ArmedChange Change(string id, string path) =>
        new(id, path, MutationTraits.Of("ReplaceBlock"), "return sum * 2;", "return sum;", null, null, 0, "return sum;", 1);

    private List<string> States()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == MutationTracker.StatusChanged)
                .Select(n => (string)n.Payload!.GetType().GetProperty("state")!.GetValue(n.Payload)!).ToList();
        }
    }

    [Fact]
    public async Task A_check_that_takes_too_long_lets_the_paste_count_and_frees_the_queue()
    {
        MutationTracker.SavedPasteCheckLimit = TimeSpan.FromMilliseconds(200);
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("t1", path), Highlight, async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct); // a language server that never answers
            return null;
        });

        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserSave(path);
        var waited = _tracker.WhenIdleAsync();

        Assert.Same(waited, await Task.WhenAny(waited, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task A_save_checked_for_one_change_does_not_complete_a_change_armed_meanwhile()
    {
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        var checkStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tracker.Arm(Change("old", path), Highlight, async (_, ct) =>
        {
            checkStarted.TrySetResult();
            await release.Task.WaitAsync(ct);
            return null;
        });
        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserSave(path);
        await checkStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        _tracker.Arm(Change("new", path), Highlight); // the user armed another change while the save was checked
        release.TrySetResult();
        await _tracker.WhenIdleAsync();

        Assert.Empty(States());
        Assert.Equal("new", _tracker.Current?.MutationId);
    }

    // --- What the editor is told about the arm ---

    /// <summary>An editor that shows the armed change and watches only the target file, as the plugins do.</summary>
    private sealed class SinkEditor : FakeEditorHost, IArmedChangeSink, IDocumentWatchScope
    {
        public List<string?> Armed { get; } = new();
        public List<string[]> Watched { get; } = new();
        public Action<string?>? OnWatch { get; set; }

        public void SetArmedChange(string? filePath, TextRange? range, string? expectedText)
        {
            lock (Armed) Armed.Add(filePath);
        }

        public void WatchDocuments(IReadOnlyCollection<string> filePaths)
        {
            lock (Watched) Watched.Add(filePaths.ToArray());
            OnWatch?.Invoke(filePaths.FirstOrDefault());
        }
    }

    [Fact]
    public void A_disarm_while_the_arm_is_being_told_to_the_editor_leaves_the_editor_with_nothing_armed()
    {
        using var editor = new SinkEditor();
        using var tracker = new MutationTracker(editor, Locator, (_, _) => { }, _ => { });
        string path = editor.Write("src/total.ts", Text);
        bool disarmed = false;
        // The Brain's disarm lands between the arm's two calls to the editor.
        editor.OnWatch = file =>
        {
            if (file != null && !disarmed)
            {
                disarmed = true;
                Assert.True(tracker.Disarm());
            }
        };

        tracker.Arm(Change("t1", path), Highlight);

        Assert.Null(tracker.Current);
        Assert.Null(editor.Armed.Last());
        Assert.Empty(editor.Watched.Last());
    }

    [Fact]
    public void Arm_and_disarm_tell_the_editor_in_order()
    {
        using var editor = new SinkEditor();
        using var tracker = new MutationTracker(editor, Locator, (_, _) => { }, _ => { });
        string path = editor.Write("src/total.ts", Text);

        tracker.Arm(Change("t1", path), Highlight);
        tracker.Disarm();
        tracker.Disarm(); // nothing armed: nothing told

        Assert.Equal(new[] { path, null }, editor.Armed);
        Assert.Equal(2, editor.Watched.Count);
    }

    // --- The indentation repair ---

    private const string BoxText = "class Box\n{\n    int Old() => 0;\n}\n";
    private static readonly TextRange BoxHighlight = new(new TextPosition(2, 0), new TextPosition(2, 19));

    /// <summary>An editor that never applies the app's own edits (a busy UI thread).</summary>
    private sealed class StuckEditor : FakeEditorHost, IEditorHost
    {
        public int Asked;

        async Task<int?> IEditorHost.ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Asked);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    private static (MutationTracker Tracker, List<string> Log) PasteWithLostIndent(StuckEditor editor)
    {
        var log = new List<string>();
        var tracker = new MutationTracker(editor, Locator, (_, _) => { }, line => { lock (log) log.Add(line); });
        string path = editor.Write("src/Box.cs", BoxText);
        editor.Open(path, BoxText, dirty: false);
        tracker.Arm(new ArmedChange("m1", path, MutationTraits.Of("ReplaceBlock"), "    /// <summary>Doc.</summary>\n    int Size() => 1;",
            "int Old() => 0;", null, null, 0, "int Old() => 0;", 1), BoxHighlight);
        editor.UserEdit(path, BoxHighlight, "/// <summary>Doc.</summary>\n    int Size() => 1;");
        return (tracker, log);
    }

    [Fact]
    public async Task A_repair_the_editor_never_applies_frees_the_queue_after_the_limit()
    {
        MutationTracker.SavedPasteCheckLimit = TimeSpan.FromMilliseconds(200);
        using var editor = new StuckEditor();
        var (tracker, log) = PasteWithLostIndent(editor);
        using (tracker)
        {
            var idle = tracker.WhenIdleAsync();
            Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))));
            Assert.Equal(1, editor.Asked);
            lock (log)
            {
                Assert.Contains(log, l => l.Contains("did not apply the edit within"));
                Assert.DoesNotContain(log, l => l.Contains("Change tracking failed"));
            }
        }
    }

    [Fact]
    public async Task A_repair_stopped_by_a_disarm_is_not_logged_as_a_failure()
    {
        MutationTracker.SavedPasteCheckLimit = TimeSpan.FromSeconds(30);
        using var editor = new StuckEditor();
        var (tracker, log) = PasteWithLostIndent(editor);
        using (tracker)
        {
            for (int i = 0; i < 500 && Volatile.Read(ref editor.Asked) == 0; i++) await Task.Delay(10);
            Assert.True(tracker.Disarm());
            var idle = tracker.WhenIdleAsync();
            Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))));
            lock (log)
            {
                Assert.DoesNotContain(log, l => l.Contains("Change tracking failed"));
                Assert.DoesNotContain(log, l => l.Contains("did not apply the edit within"));
            }
        }
    }

    [Fact]
    public async Task An_undone_paste_is_not_checked_again_at_save()
    {
        var log = new List<string>();
        using var editor = new FakeEditorHost();
        using var tracker = new MutationTracker(editor, Locator, (_, _) => { }, line => { lock (log) log.Add(line); });
        string path = editor.Write("src/Box.cs", BoxText);
        editor.Open(path, BoxText, dirty: false);
        const string expected = "    /// <summary>Doc.</summary>\n    int Size() => 1;";
        tracker.Arm(new ArmedChange("m1", path, MutationTraits.Of("ReplaceBlock"), expected, "int Old() => 0;", null, null, 0, "int Old() => 0;", 1), BoxHighlight);
        editor.UserEdit(path, BoxHighlight, expected);
        await tracker.WhenIdleAsync();
        Assert.True(tracker.HasMatchedEdit);

        // Undone: the old line is back, and a line where the paste began now holds other code at another indentation.
        editor.UserEdit(path, new TextRange(new TextPosition(2, 0), new TextPosition(3, 20)), "  int Old() => 0;");
        await tracker.WhenIdleAsync();
        Assert.False(tracker.HasMatchedEdit);
        editor.UserSave(path);
        await tracker.WhenIdleAsync();

        lock (log) Assert.DoesNotContain(log, l => l.Contains("Indentation changed after the paste"));
    }

    // --- The check after a change waits for typing to pause ---

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);
    private static readonly TextRange LineStart = new(new TextPosition(0, 0), new TextPosition(0, 0));

    private List<string> Disarms()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == MutationTracker.Disarmed)
                .Select(n => (string)n.Payload!.GetType().GetProperty("reason")!.GetValue(n.Payload)!).ToList();
        }
    }

    /// <summary>A fake editor that counts how often the tracker reads a change's text (once per check it runs).</summary>
    private sealed class CountingEditor : FakeEditorHost, IEditorHost
    {
        private readonly Dictionary<Action<DocumentChange>, Action<DocumentChange>> _wrapped = new();
        public int TextReads;

        event Action<DocumentChange>? IEditorHost.DocumentChanged
        {
            add
            {
                if (value == null) return;
                Action<DocumentChange> counted = c => value(c with
                {
                    TextAfter = () =>
                    {
                        Interlocked.Increment(ref TextReads);
                        return c.TextAfter();
                    },
                });
                lock (_wrapped) _wrapped[value] = counted;
                DocumentChanged += counted;
            }
            remove
            {
                if (value == null) return;
                lock (_wrapped)
                {
                    if (_wrapped.Remove(value, out var counted)) DocumentChanged -= counted;
                }
            }
        }
    }

    [Fact]
    public async Task A_burst_of_typing_is_checked_once_on_the_latest_text()
    {
        using var editor = new CountingEditor();
        using var tracker = new MutationTracker(editor, Locator, (_, _) => { }, _ => { }) { AnchorCheckDelay = Pause };
        string path = editor.Write("src/total.ts", Text);
        editor.Open(path, Text, dirty: false);
        tracker.Arm(Change("t1", path), Highlight);

        for (int i = 0; i < 10; i++) editor.UserEdit(path, LineStart, "x");
        await tracker.WhenIdleAsync();

        Assert.Equal(1, Volatile.Read(ref editor.TextReads));
        Assert.Equal("t1", tracker.Current?.MutationId);
    }

    [Fact]
    public async Task An_anchor_lost_while_typing_disarms_after_the_pause_unless_typed_back()
    {
        _tracker.AnchorCheckDelay = Pause;
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("t1", path), Highlight);

        // The anchor goes and comes back within the pause: only the latest text counts.
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 9), new TextPosition(2, 12)), "");
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 9), new TextPosition(2, 9)), "sum");
        await _tracker.WhenIdleAsync();
        Assert.Equal("t1", _tracker.Current?.MutationId);

        _editor.UserEdit(path, new TextRange(new TextPosition(2, 9), new TextPosition(2, 12)), "");
        Assert.Equal("t1", _tracker.Current?.MutationId); // not before the pause
        await _tracker.WhenIdleAsync();

        Assert.Null(_tracker.Current);
        Assert.Equal(new[] { "AnchorLost" }, Disarms());
    }

    [Fact]
    public async Task A_paste_within_the_pause_wins_over_the_waiting_check()
    {
        _tracker.AnchorCheckDelay = Pause;
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("t1", path), Highlight);

        // The highlighted line edited by hand (its anchor gone), then the change pasted over it.
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 9), new TextPosition(2, 12)), "");
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 2), new TextPosition(2, 10)), "return sum * 2;");
        await _tracker.WhenIdleAsync();

        Assert.Equal("t1", _tracker.Current?.MutationId);
        Assert.True(_tracker.HasMatchedEdit);
        Assert.Empty(Disarms());
    }

    [Fact]
    public async Task A_new_arm_drops_the_old_arms_waiting_check()
    {
        _tracker.AnchorCheckDelay = TimeSpan.FromSeconds(30); // idle well before it: the wait was dropped
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("old", path), Highlight);
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 9), new TextPosition(2, 12)), ""); // the old anchor goes
        for (int i = 0; i < 1000 && !_tracker.HasDeferredCheck; i++) await Task.Delay(10);
        Assert.True(_tracker.HasDeferredCheck);

        var armed = new ArmedChange("new", path, MutationTraits.Of("ReplaceBlock"), "let sum = 1;", "let sum = 0;", null, null, 8, "let sum = 0;", 1);
        _tracker.Arm(armed, new TextRange(new TextPosition(1, 2), new TextPosition(1, 14)));
        Assert.False(_tracker.HasDeferredCheck);
        var idle = _tracker.WhenIdleAsync();

        Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Same(armed, _tracker.Current);
        Assert.Empty(Disarms());
    }

    [Fact]
    public async Task A_change_queued_before_the_dispose_schedules_no_check_and_tells_nothing_after_it()
    {
        _tracker.AnchorCheckDelay = Pause;
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        var checkStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The save's check holds the queue; it finds the paste broken, so the change stays armed.
        _tracker.Arm(Change("t1", path), Highlight, async (_, ct) =>
        {
            checkStarted.TrySetResult();
            await release.Task.WaitAsync(ct);
            return "a missing brace";
        });
        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserSave(path);
        await checkStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Queued behind the check: an edit that takes the anchor away, whose check would wait for typing to pause.
        _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(3, 1)), "");
        _tracker.Dispose();
        release.TrySetResult();
        var idle = _tracker.WhenIdleAsync();
        Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))));
        await Task.Delay(Pause + Pause);

        Assert.False(_tracker.HasDeferredCheck);
        Assert.Empty(Disarms());
    }

    [Fact]
    public async Task A_paste_undone_just_before_the_save_does_not_complete()
    {
        _tracker.AnchorCheckDelay = TimeSpan.FromSeconds(30); // the save, not the pause, runs the check
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("t1", path), Highlight);
        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 2), new TextPosition(2, 17)), "return sum;"); // undone

        _editor.UserSave(path);
        var idle = _tracker.WhenIdleAsync();

        Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Empty(States());
        Assert.False(_tracker.HasMatchedEdit);
        Assert.Equal("t1", _tracker.Current?.MutationId);
    }
}
