using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>The Hands methods on a fake editor: what the Brain gets back over the wire.</summary>
public sealed class HandsCommandsTests : IDisposable
{
    private static readonly CoreLocator Locator = new();
    private static readonly HostCapabilities Capabilities = new(false, false, true, false, false, false, false);

    private readonly FakeEditorHost _editor = new();
    private readonly CommandRouter _router;

    public HandsCommandsTests()
    {
        _router = new HandsCommands(_editor, Locator, Capabilities).CreateRouter();
    }

    public void Dispose() => _editor.Dispose();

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

    [Fact]
    public async Task Host_info_describes_the_editor_the_workspace_and_every_capability()
    {
        var info = await ResultAsync("host/getInfo");

        Assert.Equal("fake", info.GetProperty("hostKind").GetString());
        Assert.Equal(1, info.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(_editor.Root, info.GetProperty("workspaceRoots")[0].GetString());
        Assert.Equal(7, info.GetProperty("capabilities").EnumerateObject().Count());
        Assert.True(info.GetProperty("capabilities").GetProperty("reliableSaveSignal").GetBoolean());
    }

    [Fact]
    public async Task Workspace_info_names_the_first_folder()
    {
        var info = await ResultAsync("workspace/getWorkspaceInfo");

        Assert.True(info.GetProperty("hasWorkspace").GetBoolean());
        Assert.Equal(_editor.Root, info.GetProperty("rootPath").GetString());
    }

    [Fact]
    public async Task Read_file_gives_the_editor_buffer_when_open_and_the_disk_with_a_null_version_otherwise()
    {
        string path = _editor.Write("src/a.ts", "on disk\n");

        var disk = await ResultAsync("workspace/readFile", new { filePath = path });
        Assert.Equal("on disk\n", disk.GetProperty("content").GetString());
        Assert.Equal(JsonValueKind.Null, disk.GetProperty("version").ValueKind);

        _editor.Open(path, "unsaved edit\n", version: 12);
        var open = await ResultAsync("workspace/readFile", new { filePath = path });
        Assert.Equal("unsaved edit\n", open.GetProperty("content").GetString());
        Assert.Equal(12, open.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task A_path_outside_the_workspace_is_refused_unless_open_in_an_editor()
    {
        string outside = Path.Combine(Path.GetTempPath(), "wb-outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "secret");
        try
        {
            var refused = await CallAsync("workspace/readFile", new { filePath = outside });
            Assert.Equal(-32603, refused.GetProperty("error").GetProperty("code").GetInt32());

            var sneaky = await CallAsync("workspace/readFile", new { filePath = Path.Combine(_editor.Root, "..", Path.GetFileName(outside)) });
            Assert.True(sneaky.TryGetProperty("error", out _), "'..' must not climb out of the workspace");

            _editor.Open(outside, "secret");
            Assert.Equal("secret", (await ResultAsync("workspace/readFile", new { filePath = outside })).GetProperty("content").GetString());
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task Missing_parameters_answer_invalid_params()
    {
        Assert.Equal(-32602, (await CallAsync("workspace/readFile", new { })).GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, (await CallAsync("workspace/readFilesBatch", new { filePaths = Array.Empty<string>() })).GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, (await CallAsync("workspace/grepSearch", new { query = "" })).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task A_batch_read_leaves_out_files_that_cannot_be_read()
    {
        string notes = _editor.Write("notes.txt", "hello");

        var batch = await ResultAsync("workspace/readFilesBatch", new { filePaths = new[] { notes, _editor.PathOf("src/missing.ts") } });

        var only = Assert.Single(batch.GetProperty("files").EnumerateArray());
        Assert.Equal(notes, only.GetProperty("filePath").GetString());
    }

    [Fact]
    public async Task A_batch_read_leaves_out_a_refused_path_and_reads_the_others()
    {
        string notes = _editor.Write("notes.txt", "hello");
        string outside = Path.Combine(Path.GetTempPath(), "wb-hands-outside-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "secret");
        try
        {
            var batch = await ResultAsync("workspace/readFilesBatch", new { filePaths = new[] { outside, notes } });

            var only = Assert.Single(batch.GetProperty("files").EnumerateArray());
            Assert.Equal(notes, only.GetProperty("filePath").GetString());
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public async Task A_relative_path_is_read_from_the_workspace_folder_that_holds_it()
    {
        // A multi-folder workspace: the file is only in the second folder.
        string second = Path.Combine(Path.GetTempPath(), "wb-hands-second-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(second, "src"));
        File.WriteAllText(Path.Combine(second, "src", "Only.cs"), "class Only {}");
        _editor.ExtraRoots.Add(second);
        try
        {
            var single = await ResultAsync("workspace/readFile", new { filePath = "src/Only.cs" });
            Assert.Equal("class Only {}", single.GetProperty("content").GetString());

            var batch = await ResultAsync("workspace/readFilesBatch", new { filePaths = new[] { "src/Only.cs" } });
            Assert.Equal("class Only {}", Assert.Single(batch.GetProperty("files").EnumerateArray()).GetProperty("content").GetString());
        }
        finally
        {
            Directory.Delete(second, recursive: true);
        }
    }

    [Fact]
    public async Task Grep_finds_one_based_lines_in_live_text_and_skips_dependency_folders()
    {
        string notes = _editor.Write("notes.txt", "one\ntwo\nthe token-7f3a here\r\nfour");
        _editor.Write("node_modules/pkg/index.js", "token-7f3a");
        _editor.Write("bin/Debug/out.txt", "token-7f3a");
        string open = _editor.Write("src/open.ts", "nothing on disk");
        _editor.Open(open, "x\ntoken-7f3a in the buffer");

        var found = await ResultAsync("workspace/grepSearch", new { query = "token-7f3a" });

        var matches = found.GetProperty("matches").EnumerateArray().Select(m => (m.GetProperty("file").GetString(), m.GetProperty("line").GetInt32(), m.GetProperty("text").GetString())).ToList();
        Assert.Equal(2, matches.Count);
        Assert.Contains((notes, 3, "the token-7f3a here"), matches);
        Assert.Contains((open, 2, "token-7f3a in the buffer"), matches);
    }

    [Fact]
    public async Task Navigate_selects_the_anchor_ignoring_indentation_and_answers_its_one_based_line()
    {
        string totals = _editor.Write("src/totals.ts", "export function total(xs: number[]) {\n  let sum = 0;\n  for (const x of xs) {\n    sum += x;\n  }\n  return sum;\n}\n");

        var nav = await ResultAsync("editor/navigateAndSelect", new { filePath = totals, searchAnchor = "return   sum;" });

        Assert.True(nav.GetProperty("success").GetBoolean());
        Assert.Equal(6, nav.GetProperty("navigatedLine").GetInt32());
        Assert.Equal(5, _editor.Selections.Single().Range.Start.Line);
        Assert.Equal(totals, _editor.ActivePath);
    }

    [Fact]
    public async Task Navigate_for_a_change_uses_the_locator_and_a_whole_file_change_goes_to_the_top()
    {
        string calc = _editor.Write("src/calc.ts", "export class Calc {\n  add(a: number, b: number) {\n    return a + b;\n  }\n}\n");

        var located = await ResultAsync("editor/navigateAndSelect", new { filePath = calc, searchAnchor = "return a + b;", action = "ReplaceBlock" });
        Assert.Equal(3, located.GetProperty("navigatedLine").GetInt32());

        var top = await ResultAsync("editor/navigateAndSelect", new { filePath = calc, searchAnchor = "return a + b;", action = "ReplaceFile" });
        Assert.Equal(1, top.GetProperty("navigatedLine").GetInt32());

        var missing = await ResultAsync("editor/navigateAndSelect", new { filePath = calc, searchAnchor = "no such text" });
        Assert.False(missing.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task Active_file_reports_the_editor_or_fails_readably_without_one()
    {
        var none = await CallAsync("workspace/getActiveFile");
        Assert.Equal("No active editor found.", none.GetProperty("error").GetProperty("message").GetString());

        string path = _editor.Write("src/a.cs", "class A\n{\n}\n");
        await ResultAsync("editor/navigateAndSelect", new { filePath = path, searchAnchor = "class A" });
        var active = await ResultAsync("workspace/getActiveFile");
        Assert.Equal(path, active.GetProperty("filePath").GetString());
        Assert.Equal(1, active.GetProperty("cursorLine").GetInt32()); // 0-based, as VS Code reports it
        Assert.Equal(4, active.GetProperty("totalLines").GetInt32());
    }

    [Fact]
    public async Task Save_all_reports_what_is_still_unsaved()
    {
        string path = _editor.Write("src/a.ts", "old");
        _editor.Open(path, "new");
        Assert.Equal(path, Assert.Single((await ResultAsync("workspace/listDirtyFiles")).GetProperty("files").EnumerateArray()).GetString());

        _editor.SaveSucceeds = false;
        var refused = await ResultAsync("workspace/saveAll");
        Assert.False(refused.GetProperty("saved").GetBoolean());
        Assert.Single(refused.GetProperty("remainingDirty").EnumerateArray());

        _editor.SaveSucceeds = true;
        var saved = await ResultAsync("workspace/saveAll");
        Assert.True(saved.GetProperty("saved").GetBoolean());
        Assert.Equal("new", File.ReadAllText(path));
    }
}
