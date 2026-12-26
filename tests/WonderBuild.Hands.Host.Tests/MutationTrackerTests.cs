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
    private readonly TimeSpan _limit = MutationTracker.IndentRepairLimit;

    public MutationTrackerTests()
    {
        _tracker = new MutationTracker(_editor, Locator, (m, p) => { lock (_notes) _notes.Add((m, p)); }, _ => { });
    }

    public void Dispose()
    {
        MutationTracker.IndentRepairLimit = _limit;
        _tracker.Dispose();
        _editor.Dispose();
    }

    private ArmedChange Change(string id, string path) =>
        new(id, path, MutationTraits.Of("ReplaceBlock"), "return sum * 2;", null, null, 0, Text);

    private List<string> States()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == MutationTracker.StatusChanged)
                .Select(n => (string)n.Payload!.GetType().GetProperty("state")!.GetValue(n.Payload)!).ToList();
        }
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
            null, null, 0, BoxText), BoxHighlight);
        editor.UserEdit(path, BoxHighlight, "/// <summary>Doc.</summary>\n    int Size() => 1;");
        return (tracker, log);
    }

    [Fact]
    public async Task A_repair_the_editor_never_applies_frees_the_queue_after_the_limit()
    {
        MutationTracker.IndentRepairLimit = TimeSpan.FromMilliseconds(200);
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
        MutationTracker.IndentRepairLimit = TimeSpan.FromSeconds(30);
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
        tracker.Arm(new ArmedChange("m1", path, MutationTraits.Of("ReplaceBlock"), expected, null, null, 0, BoxText), BoxHighlight);
        editor.UserEdit(path, BoxHighlight, expected);
        await tracker.WhenIdleAsync();
        Assert.True(tracker.IsPlaceEdited);

        // Undone: the old line is back, and a line where the paste began now holds other code at another indentation.
        editor.UserEdit(path, new TextRange(new TextPosition(2, 0), new TextPosition(3, 20)), "  int Old() => 0;");
        await tracker.WhenIdleAsync();
        editor.UserSave(path);
        await tracker.WhenIdleAsync();

        lock (log) Assert.DoesNotContain(log, l => l.Contains("Indentation changed after the paste"));
    }

    [Fact]
    public async Task A_paste_undone_just_before_the_save_does_not_complete()
    {
        string path = _editor.Write("src/total.ts", Text);
        _editor.Open(path, Text, dirty: false);
        _tracker.Arm(Change("t1", path), Highlight);
        _editor.UserEdit(path, Highlight, "return sum * 2;");
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 2), new TextPosition(2, 17)), "return sum;"); // undone

        _editor.UserSave(path);
        var idle = _tracker.WhenIdleAsync();

        Assert.Same(idle, await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))));
        Assert.Empty(States());
        Assert.Equal("t1", _tracker.Current?.MutationId);
    }

    // --- The user edits the code freely: what they saved at the highlighted place is the change ---

    private const string OverlayText = "class Socket\n{\n    void Show(bool on)\n    {\n        if (_overlay == null) _overlay = new Overlay();\n        AddChild(_overlay);\n    }\n}\n";
    private const string OverlayOld = "    void Show(bool on)\n    {\n        if (_overlay == null) _overlay = new Overlay();\n        AddChild(_overlay);\n    }";
    private const string OverlayNew = "    void Show(bool on)\n    {\n        if (_overlay == null) { Log(\"Warden: overlay is not assigned\"); return; }\n        _overlay.Visible = on;\n    }";
    private static readonly TextRange OverlayHighlight = new(new TextPosition(2, 0), new TextPosition(6, 5));

    private string ArmOverlay()
    {
        string path = _editor.Write("src/Socket.cs", OverlayText);
        _editor.Open(path, OverlayText, dirty: false);
        _tracker.Arm(new ArmedChange("c2", path, MutationTraits.Of("ReplaceSymbol"), OverlayNew, null, null, 0, OverlayText), OverlayHighlight);
        return path;
    }

    private async Task SavedAsync(string path)
    {
        _editor.UserSave(path);
        await _tracker.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>Found by the user (2026-12-26): one word changed in the pasted method, then saved; the change stayed armed and its next apply was a conflict.</summary>
    [Fact]
    public async Task A_paste_with_a_word_changed_before_the_save_is_applied()
    {
        string path = ArmOverlay();
        _editor.UserEdit(path, OverlayHighlight, OverlayNew);
        int at = OverlayNew.Split('\n')[2].IndexOf("Warden", StringComparison.Ordinal);
        _editor.UserEdit(path, new TextRange(new TextPosition(4, at), new TextPosition(4, at + 6)), "Warder");

        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task An_inserted_paste_with_a_line_added_before_the_save_is_applied()
    {
        string path = _editor.Write("src/Socket.cs", OverlayText);
        _editor.Open(path, OverlayText, dirty: false);
        var caret = new TextRange(new TextPosition(2, 0), new TextPosition(2, 0));
        const string inserted = "    void Hide()\n    {\n        _overlay.Visible = false;\n    }\n";
        _tracker.Arm(new ArmedChange("c1", path, MutationTraits.Of("InsertBefore"), inserted, null, null, 0, OverlayText), caret);
        _editor.UserEdit(path, caret, inserted);
        _editor.UserEdit(path, new TextRange(new TextPosition(4, 0), new TextPosition(4, 0)), "        if (_overlay == null) return;\n");

        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task An_edited_paste_that_is_then_undone_is_not_applied()
    {
        string path = ArmOverlay();
        _editor.UserEdit(path, OverlayHighlight, OverlayNew);
        _editor.UserEdit(path, new TextRange(new TextPosition(5, 8), new TextPosition(5, 16)), "_crack");
        _editor.UserEdit(path, OverlayHighlight, OverlayOld);

        await SavedAsync(path);

        Assert.Empty(States());
        Assert.Equal("c2", _tracker.Current?.MutationId);
    }

    [Fact]
    public async Task An_undone_insert_beside_similar_code_is_not_applied()
    {
        const string text = "void Draw()\n{\n    DrawLine(p1, p2, Shadow, 3.0f, true);\n}\n";
        string path = _editor.Write("src/draw.ts", text);
        _editor.Open(path, text, dirty: false);
        var caret = new TextRange(new TextPosition(2, 0), new TextPosition(2, 0));
        const string inserted = "    DrawLine(p0, p1, Shadow, 3.0f, true);\n";
        _tracker.Arm(new ArmedChange("c1", path, MutationTraits.Of("InsertBefore"), inserted, null, null, 0, text), caret);
        _editor.UserEdit(path, caret, inserted);
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 0), new TextPosition(3, 0)), "");

        await SavedAsync(path);

        Assert.Empty(States());
    }

    /// <summary>Own code, a paste beside the old code, a broken file: the developer decides, the build says what is wrong.</summary>
    [Theory]
    [InlineData(2, 0, 6, 5, "    void Show(bool on) => throw new NotImplementedException();")]
    [InlineData(4, 8, 4, 8, "// kept as it was")]
    [InlineData(6, 5, 6, 5, "\n" + OverlayNew)]
    [InlineData(4, 0, 4, 10, "        if (_overlay == null) {{{")]
    [InlineData(2, 0, 6, 5, "")]
    public async Task Whatever_the_user_writes_at_the_highlighted_place_is_the_change(int startLine, int start, int endLine, int end, string text)
    {
        string path = ArmOverlay();
        _editor.UserEdit(path, new TextRange(new TextPosition(startLine, start), new TextPosition(endLine, end)), text);

        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }

    /// <summary>The old code deleted first, then the change pasted a while later: the arm used to end once its code was gone.</summary>
    [Fact]
    public async Task Deleting_the_old_code_before_pasting_keeps_the_change_armed()
    {
        string path = ArmOverlay();
        _editor.UserEdit(path, OverlayHighlight, "");
        await Task.Delay(600);
        await _tracker.WhenIdleAsync();
        Assert.Equal("c2", _tracker.Current?.MutationId);

        _editor.UserEdit(path, new TextRange(new TextPosition(2, 0), new TextPosition(2, 0)), OverlayNew);
        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task An_edit_elsewhere_or_a_reformatted_place_is_not_the_change()
    {
        string path = ArmOverlay();
        _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)), "// one\n// two\n");
        await SavedAsync(path);
        _editor.UserEdit(path, new TextRange(new TextPosition(6, 0), new TextPosition(6, 4)), "\t"); // a format-on-save
        await SavedAsync(path);

        Assert.Empty(States());
        Assert.Equal("c2", _tracker.Current?.MutationId);
    }

    [Fact]
    public async Task A_change_that_only_indents_is_applied()
    {
        const string text = "def total():\n  return 1\n";
        string path = _editor.Write("src/total.py", text);
        _editor.Open(path, text, dirty: false);
        var line = new TextRange(new TextPosition(1, 0), new TextPosition(1, 10));
        _tracker.Arm(new ArmedChange("p1", path, MutationTraits.Of("ReplaceBlock"), "    return 1", null, null, 0, text), line);
        _editor.UserEdit(path, line, "    return 1");

        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }

    /// <summary>
    /// A formatter on save, a reload from disk or Neovim's changes of one moment can arrive as one edit from the first line
    /// to the last. The place moved with it is not the change; a paste made afterwards is.
    /// </summary>
    [Theory]
    [InlineData("ReplaceSymbol")]
    [InlineData("InsertBefore")]
    public async Task An_edit_around_the_place_that_leaves_it_alone_is_not_the_change(string action)
    {
        bool insert = action == "InsertBefore";
        const string text = "using B;\nusing A;\n" + OverlayText + "// end\n";
        const string after = "// header\nusing A;\n\nusing B;\n\n" + OverlayText + "\n// the end\n";
        string path = _editor.Write("src/Socket.cs", text);
        _editor.Open(path, text, dirty: false);
        var place = new TextRange(new TextPosition(4, 0), insert ? new TextPosition(4, 0) : new TextPosition(8, 5));
        _tracker.Arm(new ArmedChange("w1", path, MutationTraits.Of(action), insert ? "    int _count;\n" : OverlayNew, null, null, 0, text), place);

        _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(10, 0)), after);
        await SavedAsync(path);
        Assert.Empty(States());

        // Three lines further down now: the user's edit there is the change.
        _editor.UserEdit(path, new TextRange(new TextPosition(7, 0), insert ? new TextPosition(7, 0) : new TextPosition(11, 5)), insert ? "    long _count;\n" : "    void Show() { }");
        await SavedAsync(path);
        Assert.Equal(new[] { "Applied" }, States());
    }

    /// <summary>The same for a place at the file's own start or end, where an edit of the whole file cannot reach past it.</summary>
    [Theory]
    [InlineData("ReplaceBlock", 0, 0, 0, 8, "using C;")]
    [InlineData("InsertBefore", 0, 0, 0, 0, "using C;\n")]
    [InlineData("ReplaceBlock", 4, 0, 4, 6, "// the last")]
    [InlineData("InsertBefore", 4, 6, 4, 6, "\n// more")]
    public async Task A_reload_of_the_file_that_leaves_a_place_at_its_edge_alone_is_not_the_change(string action, int startLine, int start, int endLine, int end, string armed)
    {
        const string text = "using B;\nclass A\n{\n}\n// end";
        string path = _editor.Write("src/A.cs", text);
        _editor.Open(path, text, dirty: false);
        var place = new TextRange(new TextPosition(startLine, start), new TextPosition(endLine, end));
        _tracker.Arm(new ArmedChange("e1", path, MutationTraits.Of(action), armed, null, null, 0, text), place);

        _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(4, 6)), "using B;\nclass A\n{\n    int _x;\n    int _y;\n}\n// end");
        await SavedAsync(path);
        Assert.Empty(States());

        int moved = startLine == 0 ? 0 : 2;
        _editor.UserEdit(path, new TextRange(new TextPosition(startLine + moved, start), new TextPosition(endLine + moved, end)), armed.Replace("C", "D").Replace("e", "E"));
        await SavedAsync(path);
        Assert.Equal(new[] { "Applied" }, States());
    }

    /// <summary>Own code beside the place, sent with it as one edit from its first character on (a completion does that).</summary>
    [Fact]
    public async Task Code_added_beside_the_place_in_one_edit_with_it_is_the_change()
    {
        string path = ArmOverlay();
        _editor.UserEdit(path, new TextRange(new TextPosition(2, 0), new TextPosition(7, 0)), OverlayOld + "\n    void Hide() { }\n");

        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task An_edit_around_the_place_that_changes_it_too_is_the_change()
    {
        string path = ArmOverlay();
        string after = "// header\n" + OverlayText.Replace("AddChild(_overlay);", "_overlay.Visible = on;") + "// end\n";
        _editor.UserEdit(path, new TextRange(new TextPosition(0, 0), new TextPosition(8, 0)), after);

        await SavedAsync(path);

        Assert.Equal(new[] { "Applied" }, States());
    }
}
