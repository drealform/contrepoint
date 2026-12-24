using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editing;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>Arm & Locate, direct apply and the tracking that follows, on a fake editor (the core runs for real).</summary>
public sealed class EditCommandsTests : IDisposable
{
    private const string Totals = "export function total(items: number[]): number {\n  let sum = 0;\n  for (const item of items) {\n    sum += item;\n  }\n  return sum;\n}\n";

    private static readonly CoreLocator Locator = new();

    private readonly FakeEditorHost _editor = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;
    private readonly List<(string Method, JsonElement Params)> _notes = new();
    /// <summary>Called with each note as it is sent, after it is recorded.</summary>
    private Action<string, JsonElement>? _onNote;

    public EditCommandsTests()
    {
        _hands = new HandsCommands(_editor, Locator, new HostCapabilities(true, false, true, false, false, false, true));
        _hands.Notify = (method, payload) =>
        {
            var note = JsonSerializer.SerializeToElement(payload);
            lock (_notes) _notes.Add((method, note));
            _onNote?.Invoke(method, note);
        };
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    private static object Change(string id, string filePath, string action, string? targetSymbol, string? anchor, string? code, string? baseline, string? token = null) => new
    {
        mutationId = id,
        filePath,
        action,
        targetSymbol,
        anchor,
        expectedReplacement = code,
        baselineText = baseline,
        armSessionToken = token,
    };

    private async Task<JsonElement> CallAsync(string method, object? @params = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
        return JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
    }

    private async Task<JsonElement> ResultAsync(string method, object? @params = null)
    {
        var response = await CallAsync(method, @params);
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    private async Task<List<(string Method, JsonElement Params)>> NotesAsync()
    {
        await _hands.Tracker.WhenIdleAsync();
        lock (_notes) return _notes.ToList();
    }

    private JsonElement Applied(IEnumerable<(string Method, JsonElement Params)> notes, string id) =>
        Assert.Single(notes, n => n.Method == MutationTracker.StatusChanged && n.Params.GetProperty("mutationId").GetString() == id).Params;

    // --- Direct apply ---

    [Fact]
    public async Task Apply_replaces_the_block_saves_it_and_reports_applied_with_the_next_baseline()
    {
        string path = _editor.Write("src/totals.ts", Totals);

        var result = await ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        string expected = Totals.Replace("return sum;", "return sum * 2;");
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Equal(expected, result.GetProperty("nextBaselineText").GetString());
        var applied = Applied(await NotesAsync(), "m1");
        Assert.Equal("Applied", applied.GetProperty("state").GetString());
        Assert.Equal(expected, applied.GetProperty("nextBaselineText").GetString());
    }

    [Fact]
    public async Task Apply_keeps_the_files_crlf_line_endings()
    {
        string crlf = Totals.Replace("\n", "\r\n");
        string path = _editor.Write("src/totals.ts", crlf);

        var result = await ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceBlock", "totals.ts", "  for (const item of items) {\n    sum += item;\n  }",
            "  for (const item of items) {\n    sum += item * 2;\n  }", crlf));

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        string saved = File.ReadAllText(path);
        Assert.Contains("sum += item * 2;", saved);
        Assert.DoesNotContain("\n", saved.Replace("\r\n", ""));
    }

    [Fact]
    public async Task Apply_refuses_lines_edited_since_the_baseline_and_leaves_the_file()
    {
        const string drift = "export const limit = 10;\nexport const name = 'drift';\n";
        string path = _editor.Write("src/drift.ts", drift);

        var result = await ResultAsync("editor/applyMutation",
            Change("m1", path, "ReplaceBlock", "drift.ts", "export const limit = 10;", "export const limit = 20;", drift.Replace("limit = 10", "limit = 5")));

        Assert.False(result.GetProperty("success").GetBoolean());
        Assert.Equal("Drift", result.GetProperty("failureStage").GetString());
        Assert.StartsWith("Conflict:", result.GetProperty("reason").GetString());
        Assert.Equal(drift, File.ReadAllText(path));
    }

    [Fact]
    public async Task Apply_refuses_a_file_with_unsaved_edits()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        _editor.Open(path, Totals + "// typing\n");

        var result = await ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceBlock", "totals.ts", "return sum;", "return 0;", Totals));

        Assert.Equal("UnsavedChanges", result.GetProperty("failureStage").GetString());
        Assert.Equal(Totals, File.ReadAllText(path));
    }

    [Fact]
    public async Task Apply_reverts_an_edit_that_breaks_the_braces()
    {
        string path = _editor.Write("src/totals.ts", Totals);

        var result = await ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum; } }", Totals));

        Assert.False(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(Totals, File.ReadAllText(path));
        Assert.Equal(Totals, _editor.TextOf(path));
        Assert.False(_editor.IsDirty(path));
    }

    [Fact]
    public async Task Apply_revert_keeps_typing_made_just_before_the_reload()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        bool typed = false;
        _editor.BeforeEditorStep = p =>
        {
            if (typed) return;
            typed = true;
            _editor.UserEdit(p, TextRange.At(new TextPosition(0, 0)), "// typed\n");
        };

        var result = await ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum; } }", Totals));

        Assert.False(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal("Revert", result.GetProperty("failureStage").GetString());
        Assert.StartsWith("// typed\n", _editor.TextOf(path));
        Assert.Equal(Totals, File.ReadAllText(path));
    }

    [Fact]
    public async Task Apply_delete_keeps_a_buffer_typed_into_after_the_check()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        _editor.Open(path, Totals, dirty: false);
        _editor.BeforeEditorStep = p => _editor.UserEdit(p, TextRange.At(new TextPosition(0, 0)), "// typed\n");

        var result = await ResultAsync("editor/applyMutation", Change("d1", path, "DeleteFile", "totals.ts", null, null, Totals));

        Assert.Equal("UnsavedChanges", result.GetProperty("failureStage").GetString());
        Assert.True(File.Exists(path));
        Assert.Empty(_editor.Trashed);
        Assert.StartsWith("// typed\n", _editor.TextOf(path));
    }

    [Fact]
    public async Task Apply_creates_and_deletes_a_file()
    {
        string path = _editor.PathOf("src/new/created.ts");

        var created = await ResultAsync("editor/applyMutation", Change("c1", path, "CreateFile", "created.ts", null, "export const created = true;\n", null));
        Assert.True(created.GetProperty("success").GetBoolean(), created.ToString());
        Assert.Equal("export const created = true;\n", File.ReadAllText(path));

        var deleted = await ResultAsync("editor/applyMutation", Change("d1", path, "DeleteFile", "created.ts", null, null, File.ReadAllText(path)));
        Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
        Assert.False(File.Exists(path));
        Assert.Contains(path, _editor.Trashed);
    }

    // --- Arm & Locate ---

    [Fact]
    public async Task Locate_highlights_and_copies_the_change_and_a_paste_then_save_completes_it()
    {
        string path = _editor.Write("src/totals.ts", Totals);

        Assert.True((await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals, "11111111-2222-3333-4444-555555555555"))).GetProperty("success").GetBoolean());

        var (hlPath, range, kind) = _editor.Highlight!.Value;
        Assert.Equal((path, HighlightKind.Change), (hlPath, kind));
        Assert.Equal(5, range.Start.Line);
        Assert.Contains("return sum * 2;", _editor.Clipboard);
        Assert.Equal("a1", _hands.Tracker.Current?.MutationId);

        // The user pastes over the highlighted code and saves.
        _editor.UserEdit(path, range, _editor.Clipboard!);
        _editor.UserSave(path);

        var notes = await NotesAsync();
        var applied = Applied(notes, "a1");
        // A paste the user saved here sends them back to the Brain (a direct apply does not: BrainLauncherTests).
        Assert.Contains(notes, n => n.Method == MutationTracker.FocusBrain);
        Assert.Equal("11111111-2222-3333-4444-555555555555", applied.GetProperty("armSessionToken").GetString());
        Assert.Contains("return sum * 2;", applied.GetProperty("nextBaselineText").GetString());
        Assert.Null(_hands.Tracker.Current);
        Assert.Null(_editor.Highlight);
    }

    [Fact]
    public async Task A_whole_function_pasted_as_one_edit_then_saved_completes_the_change()
    {
        // As Neovim's plugin reports a visual `p` over the function: one edit, the whole pasted code over the highlight.
        string path = _editor.Write("src/totals.ts", Totals);
        const string Renamed = "export function total(items: number[]): number {\n  let runningTotal = 0;\n  for (const item of items) {\n    runningTotal += item;\n  }\n  return runningTotal;\n}";

        Assert.True((await ResultAsync("editor/locateMutation", Change("f1", path, "ReplaceSymbol", "total", "export function total(items: number[]): number {", Renamed, Totals))).GetProperty("success").GetBoolean());
        var range = _editor.Highlight!.Value.Range;
        Assert.Equal((0, 6), (range.Start.Line, range.End.Line));

        _editor.UserEdit(path, range, _editor.Clipboard!);
        _editor.UserSave(path);

        var notes = await NotesAsync();
        Assert.DoesNotContain(notes, n => n.Method == MutationTracker.Disarmed);
        Applied(notes, "f1");
        Assert.Contains(notes, n => n.Method == MutationTracker.FocusBrain);
    }

    private const string Calculator = "export class Calculator {\n  add(a: number, b: number): number {\n    return a + b;\n  }\n\n  subtract(a: number, b: number): number {\n    return a - b;\n  }\n}\n";

    [Fact]
    public async Task A_paste_beside_the_highlight_that_breaks_the_file_is_a_conflict_and_a_good_paste_then_completes_it()
    {
        // As seen live in Neovim: the selection was gone, so `p` put the code after the highlighted brace instead of over it.
        string path = _editor.Write("src/calculator.ts", Calculator);
        Assert.True((await ResultAsync("editor/locateMutation", Change("c1", path, "InsertBefore", "Calculator", "  subtract(a: number, b: number): number {",
            "  multiply(a: number, b: number): number {\n    return a * b;\n  }\n", Calculator, "11111111-2222-3333-4444-555555555555"))).GetProperty("success").GetBoolean());
        var range = _editor.Highlight!.Value.Range;
        string clipboard = _editor.Clipboard!;

        _editor.UserEdit(path, TextRange.At(new TextPosition(range.Start.Line, 2)), clipboard); // inside the line, not over it
        _editor.UserSave(path);

        var notes = await NotesAsync();
        var status = Assert.Single(notes, n => n.Method == MutationTracker.StatusChanged).Params;
        Assert.Equal("Conflict", status.GetProperty("state").GetString());
        Assert.Contains("broke the file's structure", status.GetProperty("reason").GetString());
        Assert.Equal("11111111-2222-3333-4444-555555555555", status.GetProperty("armSessionToken").GetString());
        Assert.DoesNotContain(notes, n => n.Method == MutationTracker.FocusBrain);
        Assert.Equal("c1", _hands.Tracker.Current?.MutationId); // still armed: fixing the paste completes it

        // The user undoes the paste and pastes over the highlighted code.
        _editor.Open(path, Calculator);
        _editor.UserEdit(path, range, clipboard);
        _editor.UserSave(path);

        notes = await NotesAsync();
        Assert.Equal("Applied", notes.Last(n => n.Method == MutationTracker.StatusChanged).Params.GetProperty("state").GetString());
        Assert.Null(_hands.Tracker.Current);
    }

    [Fact]
    public async Task A_paste_beside_the_highlighted_code_that_leaves_it_in_place_is_a_conflict()
    {
        // Valid code either way, so the structure check passes: the caret was at the highlight's end, not over it.
        string path = _editor.Write("src/totals.ts", Totals);
        Assert.True((await ResultAsync("editor/locateMutation", Change("b1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals))).GetProperty("success").GetBoolean());
        var range = _editor.Highlight!.Value.Range;

        _editor.UserEdit(path, TextRange.At(range.End), "\n  " + _editor.Clipboard!.Trim());
        _editor.UserSave(path);

        var status = Assert.Single(await NotesAsync(), n => n.Method == MutationTracker.StatusChanged).Params;
        Assert.Equal("Conflict", status.GetProperty("state").GetString());
        Assert.Contains("beside the highlighted code", status.GetProperty("reason").GetString());
        Assert.Equal("b1", _hands.Tracker.Current?.MutationId);
    }

    [Fact]
    public async Task A_save_before_the_paste_does_not_complete_the_change()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));

        _editor.UserEdit(path, TextRange.At(new TextPosition(0, 0)), "// unrelated\n");
        _editor.UserSave(path);

        Assert.DoesNotContain(await NotesAsync(), n => n.Method == MutationTracker.StatusChanged);
        Assert.Equal("a1", _hands.Tracker.Current?.MutationId);
    }

    [Fact]
    public async Task A_highlight_clear_the_editor_refuses_is_logged_and_the_Brain_still_hears_of_the_disarm()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));
        var range = _editor.Highlight!.Value.Range;
        _editor.ClearHighlightsFailure = new InvalidOperationException("the editor is closing");

        _editor.UserEdit(path, range, "return total;");

        Assert.Single(await NotesAsync(), n => n.Method == MutationTracker.Disarmed);

        var log = new List<string>();
        await EditorHighlights.ClearLoggedAsync(_editor, log.Add);
        Assert.Equal("Clearing the highlights failed: the editor is closing", Assert.Single(log));
    }

    [Fact]
    public async Task The_arm_ends_when_its_anchor_disappears_or_its_file_closes()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));

        _editor.UserEdit(path, _editor.Highlight!.Value.Range, "return total;");

        var lost = Assert.Single(await NotesAsync(), n => n.Method == MutationTracker.Disarmed);
        Assert.Equal("AnchorLost", lost.Params.GetProperty("reason").GetString());
        Assert.Null(_hands.Tracker.Current);
        Assert.Null(_editor.Highlight); // the released change keeps no highlight

        string other = _editor.Write("src/other.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a2", other, "ReplaceBlock", "other.ts", "return sum;", "return sum * 2;", Totals));
        Assert.NotNull(_editor.Highlight);
        _editor.UserClose(other);
        Assert.Contains(await NotesAsync(), n => n.Method == MutationTracker.Disarmed && n.Params.GetProperty("reason").GetString() == "DocumentClosed");
        Assert.Null(_editor.Highlight);
    }

    [Fact]
    public async Task A_file_of_the_same_name_in_another_folder_neither_completes_nor_disarms_the_change()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        string sameName = _editor.Write("tests/totals.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));
        var range = _editor.Highlight!.Value.Range;

        // The user pastes the change into the other totals.ts, saves it and closes it.
        _editor.Open(sameName, Totals, dirty: false);
        _editor.UserEdit(sameName, range, _editor.Clipboard!);
        _editor.UserSave(sameName);
        _editor.UserClose(sameName);

        var notes = await NotesAsync();
        Assert.DoesNotContain(notes, n => n.Method is MutationTracker.StatusChanged or MutationTracker.Disarmed);
        Assert.Equal("a1", _hands.Tracker.Current?.MutationId);
        Assert.NotNull(_editor.Highlight);
    }

    [Fact]
    public async Task The_armed_file_matches_under_another_drive_letter_case_and_separators()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        string variant = char.ToLowerInvariant(path[0]) + path.Substring(1).Replace('\\', '/');
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));

        _editor.Open(variant, Totals, dirty: false);
        _editor.UserEdit(variant, _editor.Highlight!.Value.Range, _editor.Clipboard!);
        _editor.UserSave(variant);
        Applied(await NotesAsync(), "a1");

        string other = _editor.Write("src/other.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a2", other, "ReplaceBlock", "other.ts", "return sum;", "return sum * 2;", Totals));
        _editor.UserClose(char.ToLowerInvariant(other[0]) + other.Substring(1).Replace('\\', '/'));
        Assert.Contains(await NotesAsync(), n => n.Method == MutationTracker.Disarmed && n.Params.GetProperty("mutationId").GetString() == "a2");
    }

    [Fact]
    public async Task Disarm_releases_only_its_own_change()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals, "11111111-2222-3333-4444-555555555555"));

        Assert.False((await ResultAsync("editor/disarmMutation", new { mutationId = "other" })).GetProperty("success").GetBoolean());
        Assert.False((await ResultAsync("editor/disarmMutation", new { mutationId = "a1", armSessionToken = "99999999-2222-3333-4444-555555555555" })).GetProperty("success").GetBoolean());
        Assert.NotNull(_editor.Highlight);

        Assert.True((await ResultAsync("editor/disarmMutation", new { mutationId = "a1" })).GetProperty("success").GetBoolean());
        Assert.Null(_hands.Tracker.Current);
        Assert.Null(_editor.Highlight);
        Assert.Equal(Totals, File.ReadAllText(path));
    }

    [Fact]
    public async Task A_delete_leaves_the_clipboard_alone_and_completes_when_the_code_goes()
    {
        string path = _editor.Write("notes.txt", "Notes for the suite.\nKeep this line.\n");

        await ResultAsync("editor/locateMutation", Change("x1", path, "DeleteBlock", "notes.txt", "Notes for the suite.", null, File.ReadAllText(path)));

        Assert.Null(_editor.Clipboard);
        Assert.Equal(HighlightKind.Delete, _editor.Highlight!.Value.Kind);
        Assert.Contains(_editor.Messages, m => m.Contains("DELETE"));

        _editor.UserEdit(path, _editor.Highlight!.Value.Range, "");
        _editor.UserSave(path);
        Applied(await NotesAsync(), "x1");
    }

    [Fact]
    public async Task Arming_a_file_delete_asks_and_moves_the_file_to_the_recycle_bin()
    {
        string path = _editor.Write("src/old.ts", "export const old = 1;\n");
        // The delete runs in the background; the tracker sends f1's status note after the file went to the recycle bin.
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _onNote = (method, note) =>
        {
            if (method == MutationTracker.StatusChanged && note.GetProperty("mutationId").GetString() == "f1") completed.TrySetResult();
        };

        await ResultAsync("editor/locateMutation", Change("f1", path, "DeleteFile", "old.ts", null, null, File.ReadAllText(path)));

        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(File.Exists(path));
        Assert.Null(_hands.Tracker.Current);
        Applied(await NotesAsync(), "f1");
    }

    [Fact]
    public async Task Jump_and_paste_leaves_the_file_unsaved_until_save_all()
    {
        string path = _editor.Write("src/paste.ts", "// Lines are inserted here.\nexport const pasted: string[] = [];\n");

        var pasted = await ResultAsync("editor/jumpAndPaste", new { filePath = path, targetLine = 2, codeSnippet = "// pasted\n" });
        Assert.True(pasted.GetProperty("newVersion").GetInt32() > 0);
        Assert.Contains(path, (await ResultAsync("workspace/listDirtyFiles")).GetProperty("files").EnumerateArray().Select(f => f.GetString()));

        Assert.True((await ResultAsync("workspace/saveAll")).GetProperty("saved").GetBoolean());
        Assert.Equal("// Lines are inserted here.\n// pasted\nexport const pasted: string[] = [];\n", File.ReadAllText(path));
    }

    [Fact]
    public async Task Replace_selection_needs_an_active_editor()
    {
        var response = await CallAsync("editor/replaceSelection", new { text = "x" });
        Assert.Equal("No active text editor.", response.GetProperty("error").GetProperty("message").GetString());
    }

    // --- The queue ---

    [Fact]
    public async Task Edit_commands_run_one_at_a_time_and_a_late_one_ends_without_changing_anything()
    {
        // The limit's expiry runs on the test's clock too: it fires when the clock moves past it, never on its own.
        var clock = new ManualClock();
        var queue = new EditQueue(TimeSpan.FromSeconds(5), clock);
        var order = new List<string>();
        var firstMayFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = queue.RunAsync(async ticket =>
        {
            order.Add("first started");
            await firstMayFinish.Task;
            clock.Advance(TimeSpan.FromSeconds(10)); // its limit passed while it waited, before it committed
            return ticket.TryCommit();
        }, abortable: true);
        var second = queue.RunAsync(ticket =>
        {
            order.Add("second started");
            return Task.FromResult(ticket.TryCommit());
        }, abortable: true);

        await Task.Delay(100);
        Assert.Equal(new[] { "first started" }, order);
        firstMayFinish.SetResult(true);

        Assert.False(await first);
        Assert.False(await second); // queued at the same moment, so past its limit too
        Assert.Equal(new[] { "first started", "second started" }, order);
    }

    [Fact]
    public async Task A_command_that_committed_keeps_its_slot_when_its_time_limit_passes_after()
    {
        var clock = new ManualClock();
        var queue = new EditQueue(TimeSpan.FromSeconds(5), clock);
        var firstMayCommit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstMayFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool secondStarted = false;

        var first = queue.RunAsync(async ticket =>
        {
            await firstMayCommit.Task; // the second is queued by then, with the same limit
            bool committed = ticket.TryCommit();
            clock.Advance(TimeSpan.FromSeconds(10)); // the expiry fires after the commit: it must not release the slot
            bool live = ticket.IsLive;
            await firstMayFinish.Task;
            return (committed, live, secondStartedMeanwhile: Volatile.Read(ref secondStarted));
        }, abortable: true);
        var second = queue.RunAsync(ticket =>
        {
            Volatile.Write(ref secondStarted, true);
            return Task.FromResult(ticket.TryCommit());
        }, abortable: true);

        firstMayCommit.SetResult(true);
        await Task.Delay(100);
        Assert.False(Volatile.Read(ref secondStarted));
        firstMayFinish.SetResult(true);

        var (committed, live, meanwhile) = await first;
        Assert.True(committed);
        Assert.True(live);
        Assert.False(meanwhile);
        Assert.False(await second); // it waited past its own limit
    }

    [Fact]
    public async Task A_command_whose_slot_was_released_can_no_longer_commit_even_if_its_clock_reads_within_the_limit()
    {
        var clock = new ManualClock();
        var queue = new EditQueue(TimeSpan.FromSeconds(5), clock);
        var expired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRan = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = queue.RunAsync(async ticket =>
        {
            await expired.Task;
            return (live: ticket.IsLive, committed: ticket.TryCommit(), after: ticket.IsCommitted);
        }, abortable: true);
        var second = queue.RunAsync(ticket =>
        {
            secondRan.TrySetResult(true);
            return Task.FromResult((live: true, committed: false, after: false));
        }, abortable: false);

        clock.Advance(TimeSpan.FromSeconds(10)); // the expiry releases the slot: the next command runs
        await secondRan.Task.WaitAsync(TimeSpan.FromSeconds(10));
        expired.SetResult(true);

        var result = await first;
        Assert.False(result.live);
        Assert.False(result.committed);
        Assert.False(result.after);
        await second;
    }

    [Fact]
    public void A_ticket_is_committed_or_expired_never_both()
    {
        var clock = new ManualClock();
        var committedFirst = new EditTicket(TimeSpan.FromSeconds(5), clock);
        Assert.True(committedFirst.TryCommit());
        Assert.False(committedFirst.TryExpire());
        Assert.True(committedFirst.IsLive);

        var expiredFirst = new EditTicket(TimeSpan.FromSeconds(5), clock);
        Assert.True(expiredFirst.TryExpire());
        Assert.False(expiredFirst.TryCommit()); // the clock still reads within the limit
        Assert.False(expiredFirst.IsLive);
        Assert.False(expiredFirst.IsCommitted);

        // Past the limit, a check expires it for good.
        var late = new EditTicket(TimeSpan.FromSeconds(5), clock);
        clock.Advance(TimeSpan.FromSeconds(6));
        Assert.False(late.IsLive);
        Assert.True(late.TryExpire());
        Assert.False(late.TryCommit());
    }

    /// <summary>Hands on its own fake editor whose edit queue reads a clock the test moves.</summary>
    private sealed class ClockedHands : IDisposable
    {
        public readonly FakeEditorHost Editor = new();
        public readonly EditQueue Queue;
        public readonly HandsCommands Hands;
        public readonly ManualClock Clock = new();
        private readonly CommandRouter _router;

        public ClockedHands()
        {
            Queue = new EditQueue(TimeSpan.FromSeconds(5), Clock);
            Hands = new HandsCommands(Editor, Locator, new HostCapabilities(true, false, true, false, false, false, true), editQueue: Queue);
            _router = Hands.CreateRouter();
        }

        public async Task<JsonElement> CallAsync(string method, object @params)
        {
            string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
            return JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        }

        public async Task<JsonElement> ResultAsync(string method, object @params)
        {
            var response = await CallAsync(method, @params);
            Assert.False(response.TryGetProperty("error", out var error), error.ToString());
            return response.GetProperty("result");
        }

        public void Dispose()
        {
            Hands.Dispose();
            Editor.Dispose();
        }
    }

    [Fact]
    public async Task An_apply_that_starts_past_its_time_limit_leaves_the_armed_change_and_the_editor_alone()
    {
        using var h = new ClockedHands();
        string armedPath = h.Editor.Write("src/totals.ts", Totals);
        string applyPath = h.Editor.Write("src/other.ts", Totals);
        await h.ResultAsync("editor/locateMutation", Change("a1", armedPath, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));

        // A command ahead in the queue keeps the apply waiting past its time limit.
        var ahead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = h.Queue.RunAsync(_ => ahead.Task, abortable: false);
        var apply = h.ResultAsync("editor/applyMutation", Change("m1", applyPath, "ReplaceBlock", "other.ts", "return sum;", "return 0;", Totals));
        await Task.Delay(100);
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        ahead.SetResult(true);
        await blocker;

        var result = await apply;
        Assert.Equal("TimeLimit", result.GetProperty("failureStage").GetString());
        Assert.Equal("a1", h.Hands.Tracker.Current?.MutationId);
        Assert.NotNull(h.Editor.Highlight);
        Assert.Equal(armedPath, h.Editor.ActivePath);
        Assert.Equal(Totals, File.ReadAllText(applyPath));
    }

    [Fact]
    public async Task An_apply_whose_time_limit_passes_while_the_file_opens_does_not_reload_or_select_it()
    {
        using var h = new ClockedHands();
        string onDisk = Totals + "// saved by git\n";
        string path = h.Editor.Write("src/totals.ts", onDisk);
        h.Editor.Open(path, Totals, dirty: false); // a clean buffer behind the file on disk, which the apply would reload
        h.Editor.OnShowDocument = _ => h.Clock.Advance(TimeSpan.FromSeconds(10));

        var result = await h.ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceBlock", "totals.ts", "return sum;", "return 0;", onDisk));

        Assert.Equal("TimeLimit", result.GetProperty("failureStage").GetString());
        Assert.Equal(Totals, h.Editor.TextOf(path));
        Assert.Empty(h.Editor.Selections);
        Assert.Equal(onDisk, File.ReadAllText(path));
    }

    [Fact]
    public async Task A_locate_that_starts_past_its_time_limit_arms_nothing_and_does_not_show_the_file()
    {
        using var h = new ClockedHands();
        string path = h.Editor.Write("src/totals.ts", Totals);
        int shows = 0;
        h.Editor.OnShowDocument = _ => shows++;

        // A command ahead in the queue keeps the locate waiting past its time limit.
        var ahead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = h.Queue.RunAsync(_ => ahead.Task, abortable: false);
        var locate = h.CallAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));
        await Task.Delay(100);
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        ahead.SetResult(true);
        await blocker;

        var response = await locate;
        Assert.True(response.TryGetProperty("error", out var error), response.ToString());
        Assert.Contains("armed", error.ToString());
        Assert.Equal(0, shows);
        Assert.Null(h.Editor.ActivePath);
        Assert.Null(h.Hands.Tracker.Current);
        Assert.Null(h.Editor.Highlight);
    }

    [Fact]
    public async Task A_locate_whose_time_limit_passes_while_it_runs_shows_no_warning()
    {
        using var h = new ClockedHands();
        string path = h.Editor.Write("src/totals.ts", Totals);
        h.Editor.OnShowDocument = _ => h.Clock.Advance(TimeSpan.FromSeconds(10));

        // No baseline: the "cannot check for edits" warning would show if it came before the commit.
        var response = await h.CallAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", null));

        Assert.True(response.TryGetProperty("error", out var error), response.ToString());
        Assert.Contains("armed", error.ToString());
        lock (h.Editor.Messages) Assert.Empty(h.Editor.Messages);
        Assert.Null(h.Hands.Tracker.Current);
    }

    [Fact]
    public async Task A_locate_without_a_baseline_shows_the_warning_once_it_has_committed()
    {
        using var h = new ClockedHands();
        string path = h.Editor.Write("src/totals.ts", Totals);

        await h.ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", null));

        lock (h.Editor.Messages) Assert.Contains(h.Editor.Messages, m => m.Contains("Cannot check", StringComparison.Ordinal));
    }

    // --- The core's warnings ---

    /// <summary>A method whose closing brace is missing: the locator guesses where it ends and warns (no symbols).</summary>
    private const string UnbalancedWorker = "public class Worker\n{\n    public void Run()\n    {\n        Step();\n\n    public void Last() { }\n}\n";

    private static object RunChange(string id, string path, string text) =>
        Change(id, path, "ReplaceSymbol", "Run", "public void Run()", "public void Run()\n{\n    Step();\n    Step();\n}", text);

    private static TextRange Lines(string text, int from, int to) =>
        new(new TextPosition(from, 0), new TextPosition(to, text.Split('\n')[to].Length));

    [Fact]
    public async Task Locate_shows_the_plans_warning_once_it_has_committed()
    {
        // Roslyn's range starts at the attribute; the replacement leaves it and the doc comment out, so the plan selects
        // from the declaration down and says so.
        const string text = "public class Worker\n{\n    /// <summary>Runs.</summary>\n    [Obsolete]\n    public void Run()\n    {\n        Step();\n    }\n}\n";
        string path = _editor.Write("src/Worker.cs", text);

        await ResultAsync("editor/locateMutation", RunChange("a1", path, text));

        Assert.Equal(4, _editor.Highlight!.Value.Range.Start.Line);
        lock (_editor.Messages) Assert.Contains(_editor.Warnings, m => m.Contains("leaves out its attributes/doc comment", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Several_places_match_Locate_arms_the_first_and_says_so_and_a_direct_apply_changes_nothing()
    {
        const string text = "function pick(a, b) {\n  if (!a) {\n    return null;\n  }\n  if (!b) {\n    return null;\n  }\n}\n";
        const string popup = "Contrepoint: 2 places match. Selected line 3; also fits line 6.";
        string path = _editor.Write("src/pick.js", text);

        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "pick.js", "return null;", "return undefined;", text));

        Assert.Equal(2, _editor.Highlight!.Value.Range.Start.Line);
        Assert.Contains("return undefined;", _editor.Clipboard);
        Assert.Equal("a1", _hands.Tracker.Current?.MutationId);
        lock (_editor.Messages) Assert.Equal([popup], _editor.Warnings);

        var applied = await ResultAsync("editor/applyMutation", Change("a2", path, "ReplaceBlock", "pick.js", "return null;", "return undefined;", text));

        Assert.False(applied.GetProperty("success").GetBoolean());
        Assert.Contains("matches 2 places", applied.GetProperty("reason").GetString());
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Null(_hands.Tracker.Current);
    }

    [Fact]
    public async Task A_locates_messages_are_one_message_shown_once_the_code_is_selected()
    {
        // Visual Studio has one message bar and Neovim one message line: a second message would replace the first.
        const string text = "function pick(a, b) {\n  if (!a) {\n    return null;\n  }\n  if (!b) {\n    return null;\n  }\n}\n";
        string path = _editor.Write("src/pick.js", text);
        int messagesAtSelect = -1;
        _editor.OnSelect = _ => { lock (_editor.Messages) messagesAtSelect = _editor.Messages.Count; };

        await ResultAsync("editor/locateMutation", Change("a1", path, "DeleteBlock", "pick.js", "return null;", null, text));

        Assert.Equal(0, messagesAtSelect);
        lock (_editor.Messages)
        {
            Assert.Equal(["Contrepoint: 2 places match. Selected line 3; also fits line 6. DELETE 'pick.js'. " +
                          "Press Delete to remove the highlighted code, then save. Do not paste."], _editor.Messages);
        }
    }

    [Fact]
    public void OneMessage_names_Contrepoint_once_and_drops_a_repeated_message() =>
        Assert.Equal("Contrepoint: Cannot check 'Run'. The file has unbalanced braces.",
            EditCommands.OneMessage(["Contrepoint: cannot check 'Run'.", "The file has unbalanced braces.", "Contrepoint: cannot check 'Run'."]));

    [Fact]
    public async Task Locate_shows_the_locators_warning_once_it_has_committed()
    {
        string path = _editor.Write("src/Worker.cs", UnbalancedWorker);

        await ResultAsync("editor/locateMutation", RunChange("a1", path, UnbalancedWorker));

        Assert.Equal("a1", _hands.Tracker.Current?.MutationId);
        lock (_editor.Messages) Assert.Contains(_editor.Warnings, m => m.Contains("unbalanced braces", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_locate_whose_time_limit_passes_shows_none_of_the_locators_warnings()
    {
        using var h = new ClockedHands();
        string path = h.Editor.Write("src/Worker.cs", UnbalancedWorker);
        h.Editor.OnShowDocument = _ => h.Clock.Advance(TimeSpan.FromSeconds(10));

        var response = await h.CallAsync("editor/locateMutation", RunChange("a1", path, UnbalancedWorker));

        Assert.True(response.TryGetProperty("error", out _), response.ToString());
        lock (h.Editor.Messages) Assert.Empty(h.Editor.Messages);
        Assert.Null(h.Hands.Tracker.Current);
    }

    [Fact]
    public async Task Apply_shows_the_locators_warning_as_vs_code_does()
    {
        // The anchor is in StormEffect's Apply but the change names SafetyEffect's: located by name, with a warning.
        const string text = "class StormEffect\n{\n    public int Apply(int state)\n    {\n        state += 1;\n        return state;\n    }\n}\n" +
                            "class SafetyEffect\n{\n    public int Apply(int state)\n    {\n        state += 2;\n        return state;\n    }\n}\n";
        string path = _editor.Write("src/Effects.cs", text);
        DocumentSymbol Method(int from, int to) => new("Apply(int)", "", 5, Lines(text, from, to), Lines(text, from, from), Array.Empty<DocumentSymbol>());
        _editor.Symbols[path] = new[]
        {
            new DocumentSymbol("StormEffect", "", 4, Lines(text, 0, 7), Lines(text, 0, 0), new[] { Method(2, 6) }),
            new DocumentSymbol("SafetyEffect", "", 4, Lines(text, 8, 15), Lines(text, 8, 8), new[] { Method(10, 14) }),
        };

        var result = await ResultAsync("editor/applyMutation", Change("m1", path, "ReplaceSymbol", "SafetyEffect.Apply", "state += 1;",
            "public int Apply(int state)\n{\n    state += 3;\n    return state;\n}", text));

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Contains("state += 3;", File.ReadAllText(path));
        lock (_editor.Messages) Assert.Contains(_editor.Warnings, m => m.Contains("but it names 'SafetyEffect.Apply'", StringComparison.Ordinal));
    }

    [Fact]
    public void TryReadDiskText_decodes_utf16_bom_and_returns_null_for_non_utf8_bytes()
    {
        const string text = "class Café {}\n";
        string lePath = Path.Combine(_editor.Root, "le.cs");
        File.WriteAllBytes(lePath, System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes(text)).ToArray());
        Assert.Equal(text, EditCommands.TryReadDiskText(lePath));

        string bePath = Path.Combine(_editor.Root, "be.cs");
        File.WriteAllBytes(bePath, System.Text.Encoding.BigEndianUnicode.GetPreamble().Concat(System.Text.Encoding.BigEndianUnicode.GetBytes(text)).ToArray());
        Assert.Equal(text, EditCommands.TryReadDiskText(bePath));

        string win1252Path = Path.Combine(_editor.Root, "win1252.cs");
        File.WriteAllBytes(win1252Path, new byte[] { 0x63, 0x6C, 0x61, 0x73, 0x73, 0x20, 0x43, 0x61, 0x66, 0xE9, 0x20, 0x7B, 0x7D, 0x0A });
        Assert.Null(EditCommands.TryReadDiskText(win1252Path));
    }

    [Fact]
    public async Task Apply_succeeds_when_disk_file_uses_non_utf8_encoding_matching_open_buffer()
    {
        const string bufferText = "export const label = 'café';\nexport const value = 1;\n";
        string path = _editor.Write("src/win1252.ts", bufferText);
        // Simulate Windows-1252 bytes on disk while the editor buffer holds the decoded Unicode text.
        File.WriteAllBytes(path, System.Text.Encoding.Latin1.GetBytes(bufferText));

        var result = await ResultAsync("editor/applyMutation",
            Change("m1", path, "ReplaceBlock", "win1252.ts", "export const value = 1;", "export const value = 2;", bufferText));

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Contains("export const value = 2;", result.GetProperty("nextBaselineText").GetString());
    }
}
