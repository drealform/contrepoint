using WonderBuild.Hands.Host.Editing;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// A paste over the armed change, as the host follows it: its indentation checked and
/// repaired as its own edit, checked again at save.
/// </summary>
public sealed class MutationTrackerPasteTests : IDisposable
{
    private const string Text = "class Box\n{\n    int Old() => 0;\n}\n";
    private const string Expected = "    /// <summary>Doc.</summary>\n    int Size() => 1;";
    private static readonly CoreLocator Locator = new();
    private static readonly TextRange Highlight = new(new TextPosition(2, 0), new TextPosition(2, 19)); // "    int Old() => 0;"

    private readonly FakeEditorHost _editor = new();
    private readonly List<(string Method, object? Payload)> _notes = new();
    private readonly List<string> _log = new();
    private readonly List<DocumentChange> _changes = new();
    private MutationTracker? _tracker;
    private string _path = "";

    public void Dispose()
    {
        _tracker?.Dispose();
        _editor.Dispose();
    }

    /// <summary>Opens the file and arms the change; <paramref name="before"/> hears each buffer change before the tracker does.</summary>
    private MutationTracker Start(Action<DocumentChange>? before = null)
    {
        _editor.DocumentChanged += c =>
        {
            lock (_changes) _changes.Add(c);
            before?.Invoke(c);
        };
        _tracker = new MutationTracker(_editor, Locator, (m, p) => { lock (_notes) _notes.Add((m, p)); }, line => { lock (_log) _log.Add(line); });
        _path = _editor.Write("src/Box.cs", Text);
        _editor.Open(_path, Text, dirty: false);
        _tracker.Arm(new ArmedChange("m1", _path, MutationTraits.Of("ReplaceBlock"), Expected, null, null, 0, Text), Highlight);
        return _tracker;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // Visual Studio sends the edits of one event top-down, VS Code bottom-up
    public void Several_edits_of_one_event_move_the_armed_range_alike_in_any_order(bool topDown)
    {
        static TextEdit Insert(int line, int added) =>
            new(new TextRange(new TextPosition(line, 0), new TextPosition(line, 0)), new string('\n', added));
        var armed = new TextRange(new TextPosition(10, 4), new TextPosition(12, 1));
        // Five lines added above the range, one inside it, two below: the lines are those before the event.
        var edits = new[] { Insert(2, 5), Insert(11, 1), Insert(14, 2) };

        var moved = MutationTracker.Shift(armed, topDown ? edits : edits.Reverse().ToArray());

        Assert.Equal(new TextRange(new TextPosition(15, 4), new TextPosition(18, 1)), moved);
    }

    private string Line(int line) => _editor.TextOf(_path).Split('\n')[line];

    private bool Logged(string part)
    {
        lock (_log) return _log.Any(l => l.Contains(part, StringComparison.Ordinal));
    }

    private List<string> States()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == MutationTracker.StatusChanged)
                .Select(n => (string)n.Payload!.GetType().GetProperty("state")!.GetValue(n.Payload)!).ToList();
        }
    }

    [Fact]
    public async Task A_paste_that_lost_an_indent_gets_it_back_as_its_own_edit()
    {
        var tracker = Start();

        _editor.UserEdit(_path, Highlight, "/// <summary>Doc.</summary>\n    int Size() => 1;");
        await tracker.WhenIdleAsync();

        Assert.Equal("    /// <summary>Doc.</summary>", Line(2));
        Assert.Equal("    int Size() => 1;", Line(3));
        lock (_changes)
        {
            Assert.Equal(2, _changes.Count); // the paste, then the repair: undo takes the repair back first
            Assert.Equal(new TextRange(new TextPosition(2, 0), new TextPosition(2, 27)), _changes[1].Edits.Single().Range);
            Assert.Equal("    /// <summary>Doc.</summary>", _changes[1].Edits.Single().Text);
        }
        Assert.True(tracker.IsPlaceEdited);
        Assert.True(Logged("Indentation changed in the paste itself: line 3 has 0 leading columns, the change has 4."));

        _editor.UserSave(_path);
        await tracker.WhenIdleAsync();
        Assert.Equal(new[] { "Applied" }, States());
        Assert.False(Logged("before the save"));
    }

    [Fact]
    public async Task A_paste_the_editor_formats_keeps_the_formatted_indentation()
    {
        var tracker = Start();
        var asked = new List<string>();
        tracker.FormatsOnPaste = languageId => { asked.Add(languageId); return languageId == "csharp"; };

        _editor.UserEdit(_path, Highlight, "/// <summary>Doc.</summary>\n    int Size() => 1;");
        await tracker.WhenIdleAsync();

        Assert.Equal("/// <summary>Doc.</summary>", Line(2));
        lock (_changes) Assert.Single(_changes); // the paste only: no repair over the editor's formatting
        Assert.Equal(new[] { "csharp" }, asked);
        Assert.True(Logged("The editor formats pastes in this file's language"));
        Assert.True(tracker.IsPlaceEdited);
    }

    [Fact]
    public async Task A_paste_whose_code_differs_or_that_starts_mid_line_is_left_as_pasted()
    {
        var tracker = Start();

        // Same code once whitespace is ignored, so it is the change, but "Size()=>1" is the user's own spacing.
        _editor.UserEdit(_path, Highlight, "/// <summary>Doc.</summary>\n    int Size()=>1;");
        await tracker.WhenIdleAsync();
        Assert.Equal("/// <summary>Doc.</summary>", Line(2));
        Assert.True(tracker.IsPlaceEdited);

        // Pasted after the line's own indentation: the first line cannot be told apart from what was there before it.
        var midLine = new TextRange(new TextPosition(2, 0), new TextPosition(3, 18));
        _editor.UserEdit(_path, midLine, "    int Old() => 0;");
        _editor.UserEdit(_path, new TextRange(new TextPosition(2, 4), new TextPosition(2, 19)), "/// <summary>Doc.</summary>\n  int Size() => 1;");
        await tracker.WhenIdleAsync();
        Assert.Equal("  int Size() => 1;", Line(3));
        Assert.True(Logged("Indentation changed in the paste itself"));
        lock (_changes) Assert.Equal(3, _changes.Count);
    }

    [Fact]
    public async Task A_paste_typed_over_before_the_repair_is_left_to_the_user()
    {
        var tracker = Start(change =>
        {
            // The user types at the end of the file the moment the paste lands: the buffer is no longer as pasted.
            if (change.VersionAfter == 8) _editor.UserEdit(_path, new TextRange(new TextPosition(5, 0), new TextPosition(5, 0)), "// x");
        });

        _editor.UserEdit(_path, Highlight, "/// <summary>Doc.</summary>\n    int Size() => 1;");
        await tracker.WhenIdleAsync();

        Assert.Equal("/// <summary>Doc.</summary>", Line(2));
        Assert.True(Logged("Indentation not restored"));
    }

    [Fact]
    public async Task An_indent_lost_after_the_paste_is_reported_at_save_once()
    {
        var tracker = Start();
        _editor.UserEdit(_path, Highlight, Expected);
        // A formatter or plugin un-indents the second line afterwards.
        _editor.UserEdit(_path, new TextRange(new TextPosition(3, 0), new TextPosition(3, 2)), "");
        await tracker.WhenIdleAsync();
        Assert.False(Logged("Indentation changed"));

        _editor.UserSave(_path);
        await tracker.WhenIdleAsync();

        Assert.True(Logged("Indentation changed after the paste, before the save: line 4 has 2 leading columns, the change has 4."));
        Assert.Equal("  int Size() => 1;", Line(3)); // reported, not repaired
    }

    [Fact]
    public void The_repair_edit_spans_the_repaired_lines_and_keeps_the_ones_between()
    {
        var repairs = new[] { new WonderBuild.Hands.Host.Core.IndentRepair(1, "    ", 0), new WonderBuild.Hands.Host.Core.IndentRepair(3, "\t", 2) };

        var (range, text) = MutationTracker.IndentRepairEdit(10, "\r\na();\r\n  b();\r\n  c();\r\nd();", repairs);

        Assert.Equal(new TextRange(new TextPosition(11, 0), new TextPosition(13, 6)), range);
        Assert.Equal("    a();\r\n  b();\r\n\tc();", text);
    }
}

/// <summary>
/// Save and advance (VS Code Hands: wb.advanceOnSave and wb.saveAndAdvance), and the armed change told to an editor
/// that shows it itself, against an editor that reports both.
/// </summary>
public sealed class MutationTrackerSaveTests : IDisposable
{
    private const string Text = "export function total(items: number[]): number {\n  let sum = 0;\n  return sum;\n}\n";
    private static readonly CoreLocator Locator = new();
    private static readonly TextRange Highlight = new(new TextPosition(2, 2), new TextPosition(2, 13)); // "return sum;"

    private readonly FakeEditorHost _fake = new();
    private readonly DetailedEditor _editor;
    private readonly List<(string Method, object? Payload)> _notes = new();
    private readonly MutationTracker _tracker;
    private readonly string _path;

    public MutationTrackerSaveTests()
    {
        _editor = new DetailedEditor(_fake);
        _tracker = new MutationTracker(_editor, Locator, (m, p) => { lock (_notes) _notes.Add((m, p)); }, _ => { });
        _path = _fake.Write("src/total.ts", Text);
        _fake.Open(_path, Text, dirty: false);
    }

    public void Dispose()
    {
        _tracker.Dispose();
        _fake.Dispose();
    }

    private ArmedChange Change(string id) =>
        new(id, _path, MutationTraits.Of("ReplaceBlock"), "return sum * 2;", null, null, 0, Text);

    private List<string> States()
    {
        lock (_notes)
        {
            return _notes.Where(n => n.Method == MutationTracker.StatusChanged)
                .Select(n => (string)n.Payload!.GetType().GetProperty("state")!.GetValue(n.Payload)!).ToList();
        }
    }

    [Fact]
    public async Task With_advance_on_save_off_only_a_save_that_asks_to_advance_completes_the_change()
    {
        _tracker.AdvanceOnSave = () => false;
        _tracker.Arm(Change("m1"), Highlight);
        _fake.UserEdit(_path, Highlight, "return sum * 2;");

        _fake.UserSave(_path);
        await _tracker.WhenIdleAsync();
        Assert.Empty(States());
        Assert.True(_tracker.IsPlaceEdited);

        _editor.NextSaveAdvances = true;
        _fake.UserSave(_path);
        await _tracker.WhenIdleAsync();
        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task A_save_the_editor_made_by_itself_leaves_the_change_armed_until_the_users_own_save()
    {
        _tracker.Arm(Change("m1"), Highlight);
        _fake.UserEdit(_path, Highlight, "return sum *");
        _editor.NextSaveIsAutomatic = true;
        _fake.UserSave(_path);
        await _tracker.WhenIdleAsync();
        Assert.Empty(States());
        Assert.True(_tracker.IsPlaceEdited);

        _fake.UserSave(_path); // Ctrl+S with nothing left to write: the text is the same
        await _tracker.WhenIdleAsync();
        Assert.Equal(new[] { "Applied" }, States());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)] // an editor with no such setting: every save advances, as before
    public async Task With_advance_on_save_on_a_plain_save_completes_the_change(bool? setting)
    {
        if (setting is { } on) _tracker.AdvanceOnSave = () => on;
        _tracker.Arm(Change("m1"), Highlight);
        _fake.UserEdit(_path, Highlight, "return sum * 2;");

        _fake.UserSave(_path);
        await _tracker.WhenIdleAsync();

        Assert.Equal(new[] { "Applied" }, States());
    }

    [Fact]
    public async Task An_editor_that_shows_the_armed_change_hears_it_on_arm_and_nulls_when_it_ends()
    {
        _tracker.Arm(Change("m1"), Highlight);
        Assert.Equal((_path, (TextRange?)Highlight, "return sum * 2;"), _editor.ArmedCalls.Last());

        _tracker.Disarm("m1");
        Assert.Equal((null, null, null), _editor.ArmedCalls.Last());

        _tracker.Arm(Change("m2"), Highlight);
        _fake.UserEdit(_path, Highlight, "return sum * 2;");
        _fake.UserSave(_path);
        await _tracker.WhenIdleAsync();
        Assert.Equal(new[] { "Applied" }, States());
        Assert.Equal((null, null, null), _editor.ArmedCalls.Last());
        Assert.Equal(4, _editor.ArmedCalls.Count);
    }

    /// <summary>The fake editor, reporting saves with details (as RemoteEditorHost does) and hearing the armed change.</summary>
    private sealed class DetailedEditor : IEditorHost, IDocumentSaveDetails, IArmedChangeSink
    {
        private readonly FakeEditorHost _inner;

        public DetailedEditor(FakeEditorHost inner)
        {
            _inner = inner;
            inner.DocumentSaved += (path, text) =>
            {
                DocumentSavedWithDetails?.Invoke(new DocumentSave(path, text, NextSaveAdvances, NextSaveIsAutomatic));
                NextSaveAdvances = NextSaveIsAutomatic = false;
                DocumentSaved?.Invoke(path, text);
            };
        }

        public bool NextSaveAdvances { get; set; }

        public bool NextSaveIsAutomatic { get; set; }

        public List<(string? FilePath, TextRange? Range, string? ExpectedText)> ArmedCalls { get; } = new();

        public void SetArmedChange(string? filePath, TextRange? range, string? expectedText)
        {
            lock (ArmedCalls) ArmedCalls.Add((filePath, range, expectedText));
        }

        public event Action<DocumentSave>? DocumentSavedWithDetails;
        public event Action<string, string>? DocumentSaved;
        public event Action<string, int>? ActiveDocumentChanged { add => _inner.ActiveDocumentChanged += value; remove => _inner.ActiveDocumentChanged -= value; }
        public event Action? ProblemsChanged { add => _inner.ProblemsChanged += value; remove => _inner.ProblemsChanged -= value; }
        public event Action<DocumentChange>? DocumentChanged { add => _inner.DocumentChanged += value; remove => _inner.DocumentChanged -= value; }
        public event Action<string>? DocumentClosed { add => _inner.DocumentClosed += value; remove => _inner.DocumentClosed -= value; }

        public EditorIdentity Identity => _inner.Identity;
        public Task<EditorWorkspace> GetWorkspaceAsync(CancellationToken ct) => _inner.GetWorkspaceAsync(ct);
        public Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken ct) => _inner.GetOpenDocumentAsync(filePath, ct);
        public Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken ct) => _inner.IsOpenInEditorAsync(filePath, ct);
        public Task<ActiveEditor?> GetActiveEditorAsync(CancellationToken ct) => _inner.GetActiveEditorAsync(ct);
        public Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken ct) => _inner.ShowDocumentAsync(filePath, ct);
        public Task SelectAsync(string filePath, TextRange range, CancellationToken ct) => _inner.SelectAsync(filePath, range, ct);
        public Task<IReadOnlyList<string>> GetDirtyFilesAsync(CancellationToken ct) => _inner.GetDirtyFilesAsync(ct);
        public Task<bool> SaveAllAsync(CancellationToken ct) => _inner.SaveAllAsync(ct);
        public Task<int?> ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken ct) => _inner.ApplyEditAsync(filePath, range, text, expectedVersion, ct);
        public Task<bool> SaveDocumentAsync(string filePath, int? expectedVersion, CancellationToken ct) => _inner.SaveDocumentAsync(filePath, expectedVersion, ct);
        public Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken ct) => _inner.ReloadFromDiskAsync(filePath, expectedVersion, ct);
        public Task<bool> ReplaceSelectionAsync(string text, CancellationToken ct) => _inner.ReplaceSelectionAsync(text, ct);
        public Task SetHighlightAsync(string filePath, TextRange? range, HighlightKind kind, CancellationToken ct) => _inner.SetHighlightAsync(filePath, range, kind, ct);
        public Task ClearHighlightsAsync(CancellationToken ct) => _inner.ClearHighlightsAsync(ct);
        public Task SetClipboardTextAsync(string text, CancellationToken ct) => _inner.SetClipboardTextAsync(text, ct);
        public Task ShowMessageAsync(string message, bool isWarning, CancellationToken ct) => _inner.ShowMessageAsync(message, isWarning, ct);
        public Task<bool> ConfirmAsync(string question, string confirmLabel, string declineLabel, CancellationToken ct) => _inner.ConfirmAsync(question, confirmLabel, declineLabel, ct);
        public Task<bool> MoveToTrashAsync(string filePath, CancellationToken ct) => _inner.MoveToTrashAsync(filePath, ct);
        public Task<IReadOnlyList<DocumentSymbol>?> GetDocumentSymbolsAsync(string filePath, CancellationToken ct) => _inner.GetDocumentSymbolsAsync(filePath, ct);
        public Task<IReadOnlyList<Workspace.ReferenceSite>?> FindReferencesAsync(string symbol, int maxSites, CancellationToken ct) => _inner.FindReferencesAsync(symbol, maxSites, ct);
        public Task<IReadOnlyList<Workspace.ReferenceSite>?> FindReferencesInFileAsync(string filePath, string symbolPath, int maxSites, CancellationToken ct) => _inner.FindReferencesInFileAsync(filePath, symbolPath, maxSites, ct);
        public Task<IReadOnlyList<EditorDiagnostic>> GetProblemsAsync(CancellationToken ct) => _inner.GetProblemsAsync(ct);
        public Task<IReadOnlyList<EditorDiagnostic>> GetFileDiagnosticsAsync(string filePath, CancellationToken ct) => _inner.GetFileDiagnosticsAsync(filePath, ct);
        public Task<IReadOnlyList<string>?> FindDeclarationFilesAsync(string name, CancellationToken ct) => _inner.FindDeclarationFilesAsync(name, ct);
        public Task ShowDiffAsync(string leftPath, string rightPath, string title, string leftLabel, string rightLabel, CancellationToken ct) => _inner.ShowDiffAsync(leftPath, rightPath, title, leftLabel, rightLabel, ct);
    }
}
