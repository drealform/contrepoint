using System.Text.Json;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Schemas;
using Xunit.Abstractions;

namespace WonderBuild.Core.Tests.Llm;

[Collection("JsonExtractionTests")]
public sealed class JsonExtractionTests
{
    private sealed record TestPayload(string Name, int Value);

    private readonly JsonSerializerOptions _options = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [Theory]
    [InlineData("raw valid json", "{\"name\":\"Alpha\",\"value\":42}", "Alpha", 42)]
    [InlineData("markdown fences", "```json\n{\"name\":\"Bravo\",\"value\":10}\n```", "Bravo", 10)]
    [InlineData("conversational prose", "Sure! Here is the output:\n{\"name\":\"ProseTest\",\"value\":99}\nHope this helps!", "ProseTest", 99)]
    [InlineData("braces in strings and escapes", "{\"name\":\"Value with {brace} and \\\"escaped quote\\\"\",\"value\":7}", "Value with {brace} and \"escaped quote\"", 7)]
    [InlineData("multiple candidates, highest scored", "Partial candidate: {\"name\":\"Low\",\"value\":5} then better candidate: {\"name\":\"High\",\"value\":100}", "High", 100)]
    public void TryDeserializeBalancedJson_Succeeds(string caseName, string raw, string expectedName, int expectedValue)
    {
        bool success = JsonExtraction.TryDeserializeBalancedJson<TestPayload>(
            raw,
            _options,
            p => p.Value,
            out var value,
            out var error);

        Assert.True(success, caseName);
        Assert.NotNull(value);
        Assert.Equal(expectedName, value.Name);
        Assert.Equal(expectedValue, value.Value);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("null or whitespace", "   ", "Empty response payload.")]
    [InlineData("malformed json", "Here is bad json: { \"name\": incomplete...", "No valid JSON object found in response.")]
    public void TryDeserializeBalancedJson_Fails(string caseName, string raw, string expectedError)
    {
        bool success = JsonExtraction.TryDeserializeBalancedJson<TestPayload>(
            raw,
            _options,
            _ => 1,
            out var value,
            out var error);

        Assert.False(success, caseName);
        Assert.Null(value);
        Assert.Equal(expectedError, error);
    }

    [Fact]
    public void TryDeserializeBalancedJson_UserFailurePayload_RepairsAndExtractsSuccessfully()
    {
        // Replicates verbatim doubled-quotes, unescaped XAML bindings and brackets in code anchors
        const string raw = """
        {
          "level": "Low",
          "notes": "Distinguish Task and Ask items when the Kairos timeline is in collapsed mode.",
          "risks": [
            {
              "category": "Architecture",
              "description": "Ensure modifications do not break layout height constraints.",
              "severity": "Minor"
            }
          ],
          "options": [
            {
              "id": "opt-distinguish-collapsed-prompt-types",
              "title": "Make Prompt Types Visually Distinguishable in Collapsed Mode",
              "description": "Update TaskTabViewModel to provide a prompt-type specific glyph.",
              "recommended": true,
              "changes": [
                {
                  "id": "tasktabvm-prompttype-glyph",
                  "path": "c:/Dev/WonderBuild/src/WonderBuild.Presentation/ViewModels/Components/TaskTabViewModel.cs",
                  "desc": "Expose CollapsedTypeGlyph and IsTask properties",
                  "symbol": "TaskTabViewModel",
                  "action": "Replace",
                  "anchor": "    public bool IsRunning => Status == TaskRunStatus.Running;\n    public bool HasMutations => PromptType == PromptType.Task && MutationSummary.TotalMutations > 0;",
                  "replaces_entire_symbol": false,
                  "level": "Low",
                  "order": 1,
                  "needs": null,
                  "file_level": false
                },
                {
                  "id": "taskstrip-collapsed-pill-distinction",
                  "path": "c:/Dev/WonderBuild/src/WonderBuild.Brain.Wpf/Views/TaskStripView.xaml",
                  "desc": "Update CollapsedNodeGrid CompactPillBorder in TaskStripView.xaml",
                  "symbol": "",
                  "action": "Replace",
                  "anchor": "                                                <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">\n                                                    <!-- Sequence Number (Increased font) -->\n                                                    <TextBlock FontFamily=""Consolas"\n" FontSize=""12.5"\n" FontWeight=""Bold"\n" Foreground=""#FFFFFF"\n" Sequence, StringFormat="{}{0:D2}" Text=""{Binding" VerticalAlignment=""Center"" }\"\n/>\n\n                                                    <!-- Bullet Separator -->\n                                                    <TextBlock FontSize=""10"\n" Foreground=""#64748B"\n" Margin=""5,0"\n" Text=""•"\n" VerticalAlignment=""Center""/>\n\n                                                    <!-- Status Glyph (Increased font) -->\n                                                    <TextBlock FontSize=""13"\n" FontWeight=""Bold"\n" Foreground=""{Binding" Margin=""0,0,5,0"" StatusColorHex}\"\n StatusGlyph}\"\n Text=""{Binding" VerticalAlignment=""Center"\n"/>\n\n                                                    <!-- Progress Badge (Increased font) -->\n                                                    <TextBlock Amiri, Arabic, ArabicAbjadProgress}\"\n Arial\"\n FontFamily=""Traditional" FontSize=""12"\n" FontWeight=""Bold"\n" Foreground=""{DynamicResource" Text=""{Binding" TextBrightBrush}\"\n VerticalAlignment=""Center""/>\n                                                </StackPanel>",
                  "replaces_entire_symbol": false,
                  "level": "Low",
                  "order": 2,
                  "needs": [
                    "tasktabvm-prompttype-glyph"
                  ],
                  "file_level": false
                }
              ]
            }
          ],
          "changes": [
            {
              "id": "tasktabvm-prompttype-glyph",
              "path": "c:/Dev/WonderBuild/src/WonderBuild.Presentation/ViewModels/Components/TaskTabViewModel.cs",
              "desc": "Expose CollapsedTypeGlyph and IsTask properties",
              "symbol": "TaskTabViewModel",
              "action": "Replace",
              "anchor": "    public bool IsRunning => Status == TaskRunStatus.Running;\n    public bool HasMutations => PromptType == PromptType.Task && MutationSummary.TotalMutations > 0;",
              "replaces_entire_symbol": false,
              "level": "Low",
              "order": 1,
              "needs": null,
              "file_level": false
            },
            {
              "id": "taskstrip-collapsed-pill-distinction",
              "path": "c:/Dev/WonderBuild/src/WonderBuild.Brain.Wpf/Views/TaskStripView.xaml",
              "desc": "Update CollapsedNodeGrid CompactPillBorder in TaskStripView.xaml",
              "symbol": "",
              "action": "Replace",
              "anchor": "                                                <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">\n                                                    <!-- Sequence Number (Increased font) -->\n                                                    <TextBlock FontFamily=""Consolas"\n" FontSize=""12.5"\n" FontWeight=""Bold"\n" Foreground=""#FFFFFF"\n" Sequence, StringFormat="{}{0:D2}" Text=""{Binding" VerticalAlignment=""Center"" }\"\n/>\n\n                                                    <!-- Bullet Separator -->\n                                                    <TextBlock FontSize=""10"\n" Foreground=""#64748B"\n" Margin=""5,0"\n" Text=""•"\n" VerticalAlignment=""Center""/>\n\n                                                    <!-- Status Glyph (Increased font) -->\n                                                    <TextBlock FontSize=""13"\n" FontWeight=""Bold"\n" Foreground=""{Binding" Margin=""0,0,5,0"" StatusColorHex}\"\n StatusGlyph}\"\n Text=""{Binding" VerticalAlignment=""Center"\n"/>\n\n                                                    <!-- Progress Badge (Increased font) -->\n                                                    <TextBlock Amiri, Arabic, ArabicAbjadProgress}\"\n Arial\"\n FontFamily=""Traditional" FontSize=""12"\n" FontWeight=""Bold"\n" Foreground=""{DynamicResource" Text=""{Binding" TextBrightBrush}\"\n VerticalAlignment=""Center""/>\n                                                </StackPanel>",
              "replaces_entire_symbol": false,
              "level": "Low",
              "order": 2,
              "needs": [
                "tasktabvm-prompttype-glyph"
              ],
              "file_level": false
            }
          ],
          "missing_files": null,
          "context_status": "Complete"
        }
        """;

        bool success = JsonExtraction.TryDeserializeBalancedJson(
            raw,
            OrchestrationJsonContext.Default.TaskOutlineSchema,
            _ => 1,
            out var outline,
            out var error);

        Assert.True(success, error);
        Assert.NotNull(outline);
        var allTargets = TaskPlanningPhase.ResolveAllTargets(outline);
        Assert.Equal(2, allTargets.Count);
        Assert.Equal(MutationAction.ReplaceBlock, allTargets[0].Action);
        Assert.Equal(MutationAction.ReplaceBlock, allTargets[1].Action);
        Assert.NotNull(allTargets[1].DependsOn);
        Assert.Equal("tasktabvm-prompttype-glyph", allTargets[1].DependsOn![0]);
    }

    // A real Phase 2 answer: the anchor copies C# test code with its quotes unescaped, including "...}, x" after a string.
    private const string StrayQuoteResponse = """
{"target_id":"c3","code":"","anchor":"    [InlineData("int a = 1;", 1)]\n    var lines = result.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);\n    Assert.StartsWith("0001 | ", lines[0]);\n    }"}
""";

    [Fact]
    public void UnescapedQuotesInCode_FollowedByBraceAndComma_StillParseWithTheExactAnchor()
    {
        bool ok = JsonExtraction.TryDeserializeBalancedJson(StrayQuoteResponse, OrchestrationJsonContext.Default.MutationCodeResult,
            r => string.IsNullOrEmpty(r.TargetId) ? 0 : 1, out var parsed, out var error);

        Assert.True(ok, error);
        Assert.Equal("c3", parsed!.TargetId);
        Assert.Contains("new[] { \"\r\n\", \"\n\" }, StringSplitOptions.None);", parsed.SearchAnchor);
        Assert.EndsWith("lines[0]);\n    }", parsed.SearchAnchor);
    }
}

[Collection("JsonExtractionTests")]
public sealed class JsonExtractionScanTests(ITestOutputHelper output)
{
    [Fact]
    public void TryDeserializeBalancedJson_CodeWithBracesInsideStrings_ParsesWithoutInternalParseFailures()
    {
        // Regression: the balanced-slice scan must skip '{' inside JSON string values.
        // Before the fix, every inner '{' in a code payload produced 2 failed parse
        // attempts (4 first-chance JsonException log events) per response.
        var content = "{\"mutations\":[{\"target_id\":\"c1\",\"code\":\"    public int GetFailureCount()\\n    {\\n        return _consecutiveFailures;\\n    }\",\"anchor\":null,\"succeeded\":true,\"error\":null}]}";

        // FirstChanceException is process-wide: only count exceptions raised on this thread (the extraction is synchronous),
        // so JsonExceptions from tests running in parallel do not fail this one.
        int testThread = Environment.CurrentManagedThreadId;
        int jsonErrors = 0;
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        try
        {
            bool ok = JsonExtraction.TryDeserializeBalancedJson(
                content,
                OrchestrationJsonContext.Default.BatchMutationCodeResultSchema,
                b => b.Mutations?.Count ?? 0,
                out var parsed,
                out var error);

            Assert.True(ok, error);
            Assert.Single(parsed!.Mutations!);
            Assert.Equal("c1", parsed.Mutations![0].TargetId);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        }

        Assert.Equal(0, jsonErrors);

        void OnFirstChance(object? s, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is JsonException && Environment.CurrentManagedThreadId == testThread)
            {
                jsonErrors++;
                output.WriteLine("[FC] " + args.Exception.Message.Replace("\n", " "));
            }
        }
    }

    [Fact]
    public void TryDeserializeBalancedJson_MalformedContent_StillRecoversViaRepair()
    {
        // Unescaped quotes + trailing comma + prose wrapper: repair ladder must still work.
        var content = "Result: {\"intent\": \"fix\", \"required_files\": [\"A.ts\",]} end";

        bool ok = JsonExtraction.TryDeserializeBalancedJson(
            content,
            OrchestrationJsonContext.Default.FileRequisitionSchema,
            f => f.RequiredFiles.Count,
            out var parsed,
            out var error);

        Assert.True(ok, error);
        Assert.Equal("fix", parsed!.Intent);
    }

    [Fact]
    public void TryParseOutline_TruncatedAtOutputLimit_IsRejectedInsteadOfAcceptingPartialPlan()
    {
        // Cut off cleanly after the first target inside target_changes (multiple unclosed delimiters).
        var truncated = """
        {
          "challenge_level": "Moderate",
          "architectural_notes": "Partial plan",
          "target_changes": [
            {
              "id": "m1",
              "file_path": "src/App.cs",
              "action": "Modify",
              "target_symbol": "Run",
              "rationale": "First edit"
            },
        """;

        bool ok = TaskPlanningPhase.TryParseOutline(truncated, out var outline, out var error);

        Assert.False(ok);
        Assert.Null(outline);
        Assert.Contains("truncated", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryParseOutline_StoppedAtTheOutputLimit_IsRejectedEvenWhenTheJsonLooksWhole()
    {
        // The provider said max_tokens: the list may have lost its last entries at a point where the JSON still closes
        // (a tool call whose arguments the provider completed, or a cut between two entries that a repair closes).
        const string looksWhole = """
        {
          "changes": [
            { "id": "m1", "path": "src/App.cs", "desc": "First edit", "symbol": "Run", "action": "ReplaceSymbol", "anchor": "void Run(" }
          ]
        }
        """;

        Assert.True(TaskPlanningPhase.TryParseOutline(looksWhole, out var whole, out var wholeError), wholeError);
        Assert.NotNull(whole);

        bool ok = TaskPlanningPhase.TryParseOutline(looksWhole, out var outline, out var error, cutAtOutputLimit: true);

        Assert.False(ok);
        Assert.Null(outline);
        Assert.Equal("Phase 1 response was truncated before completing the JSON plan.", error);
    }
}
