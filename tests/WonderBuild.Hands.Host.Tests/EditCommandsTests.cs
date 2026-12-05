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

    public EditCommandsTests()
    {
        _hands = new HandsCommands(_editor, Locator, new HostCapabilities(true, false, true, false, false, false, true));
        _hands.Notify = (method, payload) =>
        {
            lock (_notes) _notes.Add((method, JsonSerializer.SerializeToElement(payload)));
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

        var applied = Applied(await NotesAsync(), "a1");
        Assert.Equal("11111111-2222-3333-4444-555555555555", applied.GetProperty("armSessionToken").GetString());
        Assert.Contains("return sum * 2;", applied.GetProperty("nextBaselineText").GetString());
        Assert.Null(_hands.Tracker.Current);
        Assert.Null(_editor.Highlight);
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
    public async Task The_arm_ends_when_its_anchor_disappears_or_its_file_closes()
    {
        string path = _editor.Write("src/totals.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a1", path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", Totals));

        _editor.UserEdit(path, _editor.Highlight!.Value.Range, "return total;");

        var lost = Assert.Single(await NotesAsync(), n => n.Method == MutationTracker.Disarmed);
        Assert.Equal("AnchorLost", lost.Params.GetProperty("reason").GetString());
        Assert.Null(_hands.Tracker.Current);

        string other = _editor.Write("src/other.ts", Totals);
        await ResultAsync("editor/locateMutation", Change("a2", other, "ReplaceBlock", "other.ts", "return sum;", "return sum * 2;", Totals));
        _editor.UserClose(other);
        Assert.Contains(await NotesAsync(), n => n.Method == MutationTracker.Disarmed && n.Params.GetProperty("reason").GetString() == "DocumentClosed");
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

        await ResultAsync("editor/locateMutation", Change("f1", path, "DeleteFile", "old.ts", null, null, File.ReadAllText(path)));

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (File.Exists(path) && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.False(File.Exists(path));
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (_hands.Tracker.Current != null && DateTime.UtcNow < deadline) await Task.Delay(50);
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
        var now = DateTime.UtcNow;
        // The limit is also a real-time timer that lets the next command start: long enough that it never fires while
        // the test waits on a slow machine; the fake clock moves past it instead.
        var queue = new EditQueue(TimeSpan.FromSeconds(5), () => now);
        var order = new List<string>();
        var firstMayFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = queue.RunAsync(async ticket =>
        {
            order.Add("first started");
            await firstMayFinish.Task;
            now = now.AddSeconds(10); // its limit passed while it waited, before it committed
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
}
