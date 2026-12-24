using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// CreateFile over a tab left open on a file deleted on disk (git reset it away): the tab is closed, not reloaded, when
/// the editor can close it unmodified; a tab with unsaved changes refuses the create before anything is written.
/// </summary>
public sealed class CreateFileOverLeftoverTabTests : IDisposable
{
    private const string Old = "export const created = false;\n";
    private const string New = "export const created = true;\n";

    private static readonly CoreLocator Locator = new();

    private readonly ClosingEditor _editor = new();
    private readonly List<string> _log = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;

    public CreateFileOverLeftoverTabTests()
    {
        _hands = new HandsCommands(_editor, Locator, new HostCapabilities(true, false, true, false, false, false, true), line => { lock (_log) _log.Add(line); });
        _hands.Notify = (_, _) => { };
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    private async Task<JsonElement> CreateAsync(string path, string? baseline = null)
    {
        var change = new { mutationId = "c1", filePath = path, action = "CreateFile", targetSymbol = Path.GetFileName(path), expectedReplacement = New, baselineText = baseline };
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method = "editor/applyMutation", @params = change });
        var response = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    /// <summary>A tab open on a file that is no longer on disk, clean (the editor read it before git deleted it).</summary>
    private string LeftoverTab()
    {
        string path = _editor.PathOf("src/created.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _editor.Open(path, Old, dirty: false);
        return path;
    }

    [Fact]
    public async Task A_clean_leftover_tab_is_closed_then_the_file_is_written_and_shown_fresh()
    {
        string path = LeftoverTab();

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(New, File.ReadAllText(path));
        Assert.Equal(new[] { path }, _editor.Closed);
        Assert.Empty(_editor.Reloads);
        Assert.Equal(New, _editor.TextOf(path));
        Assert.False(_editor.IsDirty(path));
        Assert.Equal(path, _editor.ActivePath);
    }

    [Fact]
    public async Task A_leftover_tab_without_text_is_closed_too_before_the_file_is_written()
    {
        // Visual Studio restores the tab of a file deleted since without a text buffer: no open document answers for it.
        string path = _editor.PathOf("src/created.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _editor.TextlessTabs.Add(path);

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(New, File.ReadAllText(path));
        Assert.Equal(new[] { path }, _editor.Closed);
        Assert.Empty(_editor.TextlessTabs);
        Assert.Equal(New, _editor.TextOf(path));
    }

    [Fact]
    public async Task A_file_with_no_tab_at_all_asks_the_editor_to_close_nothing()
    {
        string path = _editor.PathOf("src/created.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(0, _editor.CloseRequests);
    }

    [Fact]
    public async Task A_leftover_tab_typed_into_before_the_close_refuses_the_create_before_anything_is_written()
    {
        string path = LeftoverTab();
        // Clean when Hands checked it; the editor finds the typing in the same step as the close.
        _editor.BeforeEditorStep = p => _editor.UserEdit(p, TextRange.At(new TextPosition(0, 0)), "// typed\n");

        var result = await CreateAsync(path);

        Assert.False(result.GetProperty("success").GetBoolean());
        Assert.Equal("UnsavedChanges", result.GetProperty("failureStage").GetString());
        Assert.False(File.Exists(path));
        Assert.Empty(_editor.Closed);
        Assert.Equal("// typed\n" + Old, _editor.TextOf(path));
    }

    [Fact]
    public async Task An_editor_that_cannot_close_documents_keeps_the_tab_and_reloads_it()
    {
        _editor.CanCloseDocument = false;
        string path = LeftoverTab();

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(New, File.ReadAllText(path));
        Assert.Equal(0, _editor.CloseRequests);
        Assert.Equal(new[] { path }, _editor.Reloads);
        Assert.Equal(New, _editor.TextOf(path));
    }

    [Fact]
    public async Task A_file_not_open_is_created_and_shown_without_a_close()
    {
        string path = _editor.PathOf("src/new/created.ts");

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(New, File.ReadAllText(path));
        Assert.Equal(0, _editor.CloseRequests);
        Assert.Equal(New, _editor.TextOf(path));
    }

    [Fact]
    public async Task A_file_still_on_disk_keeps_its_tab_and_reloads_it()
    {
        string path = _editor.Write("src/created.ts", Old);
        _editor.Open(path, Old, dirty: false);

        var result = await CreateAsync(path, baseline: Old);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(New, File.ReadAllText(path));
        Assert.Equal(0, _editor.CloseRequests);
        Assert.Equal(New, _editor.TextOf(path));
    }

    [Fact]
    public async Task A_reopened_tab_that_shows_the_old_text_for_a_moment_is_waited_for()
    {
        string path = LeftoverTab();
        _editor.StaleReadsAfterShow = 3; // VS Code reopens a just-closed tab from its cache before it reads the new file
        _hands.Edits.ReopenSettleTime = TimeSpan.FromSeconds(30);

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(0, _editor.StaleReadsLeft);
        Assert.Equal(New, (await _editor.GetOpenDocumentAsync(path, CancellationToken.None))!.Text);
    }

    [Fact]
    public async Task A_reopened_tab_that_never_shows_the_new_text_is_logged_and_the_create_still_succeeds()
    {
        string path = LeftoverTab();
        _editor.StaleReadsAfterShow = int.MaxValue;
        _hands.Edits.ReopenSettleTime = TimeSpan.FromMilliseconds(150);

        var result = await CreateAsync(path);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(New, File.ReadAllText(path));
        lock (_log) Assert.Contains(_log, l => l.Contains("its reopened tab still shows the old text", StringComparison.Ordinal));
    }

    /// <summary>An editor that closes a document only when it is unmodified, checked in the same step as the close.</summary>
    private sealed class ClosingEditor : FakeEditorHost, IEditorHost, IEditorCloseDocument
    {
        public bool CanCloseDocument { get; set; } = true;

        public int CloseRequests { get; private set; }

        public List<string> Closed { get; } = new();

        public List<string> Reloads { get; } = new();

        /// <summary>Tabs open on a path with no text buffer behind them (Visual Studio's restored tab of a deleted file).</summary>
        public HashSet<string> TextlessTabs { get; } = new(StringComparer.OrdinalIgnoreCase);

        public new Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken cancellationToken) =>
            TextlessTabs.Contains(filePath) ? Task.FromResult(true) : base.IsOpenInEditorAsync(filePath, cancellationToken);

        public Task<CloseDocumentOutcome> CloseDocumentIfUnmodifiedAsync(string filePath, CancellationToken cancellationToken)
        {
            CloseRequests++;
            BeforeEditorStep?.Invoke(filePath);
            if (!IsOpenInEditorAsync(filePath, cancellationToken).Result) return Task.FromResult(CloseDocumentOutcome.NotOpen);
            if (TextlessTabs.Remove(filePath))
            {
                Closed.Add(filePath);
                return Task.FromResult(CloseDocumentOutcome.Closed);
            }
            if (IsDirty(filePath)) return Task.FromResult(CloseDocumentOutcome.Unsaved);
            UserClose(filePath);
            Closed.Add(filePath);
            return Task.FromResult(CloseDocumentOutcome.Closed);
        }

        /// <summary>Reads of a shown file that still answer the old text, as VS Code's reopened tab does for a moment.</summary>
        public int StaleReadsAfterShow { get; set; }

        public int StaleReadsLeft { get; private set; }

        public new async Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken cancellationToken)
        {
            var shown = await base.ShowDocumentAsync(filePath, cancellationToken);
            StaleReadsLeft = StaleReadsAfterShow;
            return shown;
        }

        public new async Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken cancellationToken)
        {
            var document = await base.GetOpenDocumentAsync(filePath, cancellationToken);
            if (document == null || StaleReadsLeft <= 0) return document;
            StaleReadsLeft--;
            return document with { Text = Old };
        }

        public new Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken)
        {
            Reloads.Add(filePath);
            return base.ReloadFromDiskAsync(filePath, expectedVersion, cancellationToken);
        }
    }
}
