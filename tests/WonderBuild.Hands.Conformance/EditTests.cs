using System.Text.Json;

namespace WonderBuild.Hands.Conformance;

/// <summary>
/// Changing files (docs/hands-protocol.md: editor/applyMutation, editor/locateMutation, editor/jumpAndPaste and the save
/// methods). Each test owns one fixture file, so the tests do not depend on their order.
/// </summary>
[Collection(HostCollection.Name)]
public sealed class EditTests(HostUnderTest host)
{
    private static object Change(string id, string filePath, string action, string? targetSymbol, string? anchor, string? code, string? baseline) => new
    {
        mutationId = id,
        filePath,
        action,
        targetSymbol,
        anchor,
        expectedReplacement = code,
        baselineText = baseline
    };

    [ConformanceFact]
    public async Task ApplyMutation_ReplacesABlockAlignedToTheTarget_SavesIt_AndReportsApplied()
    {
        string path = host.PathOf("src/totals.ts");
        string baseline = File.ReadAllText(path);
        string id = $"conf-block-{Guid.NewGuid():N}";

        var result = (await host.Hands.CallAsync("editor/applyMutation",
            Change(id, path, "ReplaceBlock", "totals.ts", "return sum;", "return sum * 2;", baseline)))
            .RequireResult("editor/applyMutation");

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(
            "export function total(items: number[]): number {\n  let sum = 0;\n  for (const item of items) {\n    sum += item;\n  }\n  return sum * 2;\n}\n",
            host.ReadNormalized("src/totals.ts"));
        Assert.Equal(host.ReadNormalized("src/totals.ts"), HostUnderTest.Normalize(result.GetProperty("nextBaselineText").GetString()!));

        var applied = await host.Hands.WaitForNotificationAsync(
            "editor/mutationStatusChanged",
            p => p.ValueKind == JsonValueKind.Object && p.GetProperty("mutationId").GetString() == id && p.GetProperty("state").GetString() == "Applied",
            TimeSpan.FromSeconds(10));
        Assert.True(applied.TryGetProperty("filePath", out _));
    }

    [ConformanceFact]
    public async Task ApplyMutation_RefusesLinesEditedSinceTheBaseline_AndLeavesTheFile()
    {
        string path = host.PathOf("src/drift.ts");
        string before = host.ReadNormalized("src/drift.ts");
        string staleBaseline = before.Replace("limit = 10", "limit = 5");

        var result = (await host.Hands.CallAsync("editor/applyMutation",
            Change($"conf-drift-{Guid.NewGuid():N}", path, "ReplaceBlock", "drift.ts", "export const limit = 10;", "export const limit = 20;", staleBaseline)))
            .RequireResult("editor/applyMutation");

        Assert.False(result.GetProperty("success").GetBoolean());
        Assert.Equal("Drift", result.GetProperty("failureStage").GetString());
        Assert.StartsWith("Conflict:", result.GetProperty("reason").GetString());
        Assert.Equal(before, host.ReadNormalized("src/drift.ts"));
    }

    [ConformanceFact]
    public async Task ApplyMutation_ReplacesAWholeSymbol_ByTheLanguageServersRange()
    {
        string path = host.PathOf("src/shapes.ts");
        string baseline = File.ReadAllText(path);
        const string replacement = "  area(): number {\n    return 1;\n  }";

        // The language server may still be starting: until it has the range, a direct apply is refused at the Locator stage.
        JsonElement result = default;
        var deadline = DateTime.UtcNow.AddSeconds(90);
        do
        {
            result = (await host.Hands.CallAsync("editor/applyMutation",
                Change($"conf-symbol-{Guid.NewGuid():N}", path, "ReplaceSymbol", "area", "area(): number {", replacement, baseline), TimeSpan.FromSeconds(120)))
                .RequireResult("editor/applyMutation");
            if (result.GetProperty("success").GetBoolean() || result.GetProperty("failureStage").GetString() != "Locator") break;
            await Task.Delay(2000);
        }
        while (DateTime.UtcNow < deadline);

        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        Assert.Equal(
            "export class Shape {\n  area(): number {\n    return 1;\n  }\n\n  name(): string {\n    return 'shape';\n  }\n}\n",
            host.ReadNormalized("src/shapes.ts"));
    }

    [ConformanceFact]
    public async Task ApplyMutation_CreatesAndDeletesAFile()
    {
        string path = host.PathOf($"src/created-{Guid.NewGuid():N}.ts");
        const string content = "export const created = true;\n";

        var created = (await host.Hands.CallAsync("editor/applyMutation",
            Change($"conf-create-{Guid.NewGuid():N}", path, "CreateFile", Path.GetFileName(path), null, content, null)))
            .RequireResult("editor/applyMutation (CreateFile)");
        Assert.True(created.GetProperty("success").GetBoolean(), created.ToString());
        Assert.Equal(content, HostUnderTest.Normalize(File.ReadAllText(path)));

        var deleted = (await host.Hands.CallAsync("editor/applyMutation",
            Change($"conf-delete-{Guid.NewGuid():N}", path, "DeleteFile", Path.GetFileName(path), null, null, File.ReadAllText(path))))
            .RequireResult("editor/applyMutation (DeleteFile)");
        Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
        Assert.False(File.Exists(path));
    }

    [ConformanceFact]
    public async Task ApplyMutation_CreatesAFileOverItsLeftoverTab_WhichShowsTheNewText_Saved()
    {
        string path = host.PathOf($"src/leftover-{Guid.NewGuid():N}.ts");
        const string old = "export const leftover = 'old';\n";
        const string created = "export const leftover = 'new';\n";

        // Created and shown, then deleted on disk behind the editor's back (as a git reset does): its tab stays.
        var first = (await host.Hands.CallAsync("editor/applyMutation",
            Change($"conf-leftover-{Guid.NewGuid():N}", path, "CreateFile", Path.GetFileName(path), null, old, null)))
            .RequireResult("editor/applyMutation (CreateFile)");
        Assert.True(first.GetProperty("success").GetBoolean(), first.ToString());
        File.Delete(path);
        await Task.Delay(1000); // the editor notices the file is gone, as it had in the e2e run

        var second = (await host.Hands.CallAsync("editor/applyMutation",
            Change($"conf-leftover-{Guid.NewGuid():N}", path, "CreateFile", Path.GetFileName(path), null, created, null)))
            .RequireResult("editor/applyMutation (CreateFile over a leftover tab)");
        Assert.True(second.GetProperty("success").GetBoolean(), second.ToString());
        Assert.Equal(created, HostUnderTest.Normalize(File.ReadAllText(path)));

        // The editor shows the new text, unmodified: nothing of the old tab is left to be saved over the file. VS Code may
        // reopen its closed document's model with the old text for a moment, until its file watcher reloads it.
        string shownText = "";
        for (var deadline = DateTime.UtcNow.AddSeconds(5); DateTime.UtcNow < deadline; await Task.Delay(100))
        {
            var shown = (await host.Hands.CallAsync("workspace/readFile", new { filePath = path })).RequireResult("workspace/readFile");
            shownText = HostUnderTest.Normalize(shown.GetProperty("content").GetString()!);
            if (shownText == created) break;
        }
        Assert.Equal(created, shownText);
        var dirty = (await host.Hands.CallAsync("workspace/listDirtyFiles")).RequireResult("workspace/listDirtyFiles");
        Assert.DoesNotContain(dirty.GetProperty("files").EnumerateArray(), f => ProtocolTests.SamePath(f.GetString(), path));
    }

    [ConformanceFact]
    public async Task LocateMutation_ArmsTheChange_AndDisarmEndsIt()
    {
        string path = host.PathOf("notes.txt");
        string id = $"conf-locate-{Guid.NewGuid():N}";

        // A delete leaves the user's clipboard alone, so the suite never overwrites it.
        var armed = (await host.Hands.CallAsync("editor/locateMutation",
            Change(id, path, "DeleteBlock", "notes.txt", "Notes for the Hands conformance suite.", null, File.ReadAllText(path))))
            .RequireResult("editor/locateMutation");
        Assert.True(armed.GetProperty("success").GetBoolean());

        var disarmed = (await host.Hands.CallAsync("editor/disarmMutation", new { mutationId = id })).RequireResult("editor/disarmMutation");
        Assert.True(disarmed.GetProperty("success").GetBoolean());
        Assert.Contains("Notes for the Hands conformance suite.", host.ReadNormalized("notes.txt"));
    }

    [ConformanceFact]
    public async Task JumpAndPaste_LeavesTheFileDirty_UntilSaveAll()
    {
        string path = host.PathOf("src/paste.ts");

        var pasted = (await host.Hands.CallAsync("editor/jumpAndPaste", new { filePath = path, targetLine = 2, codeSnippet = "// pasted by the conformance suite\n" }))
            .RequireResult("editor/jumpAndPaste");
        Assert.True(pasted.GetProperty("newVersion").GetInt32() > 0);

        var dirty = (await host.Hands.CallAsync("workspace/listDirtyFiles")).RequireResult("workspace/listDirtyFiles");
        Assert.Contains(dirty.GetProperty("files").EnumerateArray(), f => ProtocolTests.SamePath(f.GetString(), path));

        var saved = (await host.Hands.CallAsync("workspace/saveAll")).RequireResult("workspace/saveAll");
        Assert.True(saved.GetProperty("saved").GetBoolean());
        Assert.Empty(saved.GetProperty("remainingDirty").EnumerateArray());
        Assert.Equal(
            "// Lines are inserted here by editor/jumpAndPaste.\n// pasted by the conformance suite\nexport const pasted: string[] = [];\n",
            host.ReadNormalized("src/paste.ts"));
    }
}
