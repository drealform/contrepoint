using System.Text.Json;

namespace WonderBuild.Hands.Conformance;

/// <summary>Reading the workspace (docs/hands-protocol.md: the workspace/* and editor/navigateAndSelect methods).</summary>
[Collection(HostCollection.Name)]
public sealed class WorkspaceTests(HostUnderTest host)
{
    [ConformanceFact]
    public async Task WorkspaceInfo_NamesTheOpenFolder()
    {
        var info = (await host.Hands.CallAsync("workspace/getWorkspaceInfo")).RequireResult("workspace/getWorkspaceInfo");

        Assert.True(info.GetProperty("hasWorkspace").GetBoolean());
        Assert.True(ProtocolTests.SamePath(info.GetProperty("rootPath").GetString(), host.Root));
        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("workspaceName").GetString()));
    }

    [ConformanceFact]
    public async Task ReadFile_ReturnsTheFilesText()
    {
        string path = host.PathOf("src/calculator.ts");

        var file = (await host.Hands.CallAsync("workspace/readFile", new { filePath = path })).RequireResult("workspace/readFile");

        Assert.Equal(host.ReadNormalized("src/calculator.ts"), HostUnderTest.Normalize(file.GetProperty("content").GetString()!));
        Assert.True(file.TryGetProperty("version", out _), "version must be present (null when the file is not open)");
    }

    [ConformanceFact]
    public async Task ReadFilesBatch_LeavesOutFilesThatCannotBeRead()
    {
        var batch = (await host.Hands.CallAsync("workspace/readFilesBatch", new
        {
            filePaths = new[] { host.PathOf("notes.txt"), host.PathOf("src/missing-file.ts") }
        })).RequireResult("workspace/readFilesBatch");

        var files = batch.GetProperty("files").EnumerateArray().ToList();
        var only = Assert.Single(files);
        Assert.True(ProtocolTests.SamePath(only.GetProperty("filePath").GetString(), host.PathOf("notes.txt")));
    }

    [ConformanceFact]
    public async Task GrepSearch_FindsASubstringWithItsOneBasedLine()
    {
        var found = (await host.Hands.CallAsync("workspace/grepSearch", new { query = "conformance-token-7f3a" })).RequireResult("workspace/grepSearch");

        var match = Assert.Single(found.GetProperty("matches").EnumerateArray());
        Assert.True(ProtocolTests.SamePath(match.GetProperty("file").GetString(), host.PathOf("notes.txt")));
        Assert.Equal(3, match.GetProperty("line").GetInt32());
        Assert.Contains("conformance-token-7f3a", match.GetProperty("text").GetString());
    }

    [ConformanceFact]
    public async Task SymbolMap_OutlinesTheFixtureClass_OnceTheLanguageServerAnswers()
    {
        JsonElement? calculator = null;
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (calculator == null && DateTime.UtcNow < deadline)
        {
            var map = (await host.Hands.CallAsync("workspace/getSymbolMap", new { maxFiles = 50 }, TimeSpan.FromSeconds(120)))
                .RequireResult("workspace/getSymbolMap");
            calculator = map.GetProperty("outlines").EnumerateArray()
                .Where(o => ProtocolTests.SamePath(o.GetProperty("filePath").GetString(), host.PathOf("src/calculator.ts")))
                .Select(o => (JsonElement?)o)
                .FirstOrDefault();
            if (calculator == null) await Task.Delay(2000);
        }

        Assert.True(calculator.HasValue, "src/calculator.ts never appeared in the symbol map");
        var type = Assert.Single(calculator.Value.GetProperty("symbols").EnumerateArray(), s => s.GetProperty("name").GetString() == "Calculator");
        var members = type.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
        Assert.Contains(members, m => m != null && m.StartsWith("add"));
        Assert.Contains(members, m => m != null && m.StartsWith("subtract"));
        // Outline lines are 1-based: the class spans lines 1-9 of the fixture.
        Assert.Equal(1, type.GetProperty("startLine").GetInt32());
        Assert.Equal(9, type.GetProperty("endLine").GetInt32());
    }

    [ConformanceFact]
    public async Task NavigateAndSelect_GoesToTheAnchor_AndMakesItTheActiveFile()
    {
        string path = host.PathOf("src/totals.ts");

        var nav = (await host.Hands.CallAsync("editor/navigateAndSelect", new { filePath = path, searchAnchor = "return sum;" }))
            .RequireResult("editor/navigateAndSelect");

        Assert.True(nav.GetProperty("success").GetBoolean());
        Assert.Equal(6, nav.GetProperty("navigatedLine").GetInt32());

        var active = (await host.Hands.CallAsync("workspace/getActiveFile")).RequireResult("workspace/getActiveFile");
        Assert.True(ProtocolTests.SamePath(active.GetProperty("filePath").GetString(), path));
        Assert.True(active.GetProperty("totalLines").GetInt32() >= 7);
    }

    [ConformanceFact]
    public async Task KnowledgeReferencesDiagnosticsAndProblems_AnswerInTheirDocumentedShapes()
    {
        var knowledge = (await host.Hands.CallAsync("workspace/getKnowledge")).RequireResult("workspace/getKnowledge");
        Assert.Equal(JsonValueKind.Array, knowledge.GetProperty("files").ValueKind);

        var refs = (await host.Hands.CallAsync("workspace/findReferenceExcerpts", new { symbols = new[] { "Calculator" }, contextLines = 2, maxPerSymbol = 3 }, TimeSpan.FromSeconds(120)))
            .RequireResult("workspace/findReferenceExcerpts");
        Assert.Equal(JsonValueKind.Array, refs.GetProperty("excerpts").ValueKind);
        Assert.Equal(JsonValueKind.Array, refs.GetProperty("unresolvedSymbols").ValueKind);

        var diagnostics = (await host.Hands.CallAsync("workspace/getDiagnostics", new { filePaths = new[] { host.PathOf("src/calculator.ts") } }))
            .RequireResult("workspace/getDiagnostics");
        Assert.Equal(JsonValueKind.Array, diagnostics.GetProperty("errors").ValueKind);

        var problems = (await host.Hands.CallAsync("workspace/getProblems", new { includeWarnings = false })).RequireResult("workspace/getProblems");
        Assert.Equal(JsonValueKind.Array, problems.GetProperty("problems").ValueKind);
    }
}
