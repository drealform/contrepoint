using System.Runtime.CompilerServices;
using System.Text.Json;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class SynthesizedCodeGuardTests
{
    [Theory]
    [InlineData("    public LogEventLevel? LogLevel { }", "LogLevel")]
    [InlineData("    public LogEventLevel? LogLevel { me; }", "LogLevel")]
    [InlineData("    public int Count { get }", "Count")]
    [InlineData("    public int Count { get; sett; }", "Count")]
    public void FindBrokenAccessorProperty_FlagsCorruptedAccessorLists(string code, string property)
    {
        Assert.Equal(property, SynthesizedCodeGuard.FindBrokenAccessorProperty(code));
    }

    [Theory]
    [InlineData("    public string Name { get; private set; }")]
    [InlineData("    public required string Name { get; init; }")]
    [InlineData("    [JsonPropertyName(\"x\")] public int X { get; set; } = 3;")]
    [InlineData("    public string Name { get => _name; }")]
    [InlineData("    public string Name => _name;")]
    [InlineData("    public void Run() { }")]
    [InlineData("public sealed partial class Empty { }")]
    [InlineData("public enum Color : byte { Red }")]
    [InlineData("    public event Action? Changed { add { } remove { } }")]
    [InlineData("    var options = new Options { Verbose = true };")]
    public void FindBrokenAccessorProperty_IgnoresValidOrNonPropertyCode(string code)
    {
        Assert.Null(SynthesizedCodeGuard.FindBrokenAccessorProperty(code));
    }

    [Fact]
    public void FindDefect_RejectsModelReportedFailure_AndChecksAccessorsOnlyForCSharp()
    {
        var refused = new MutationCodeResult("c2", "    public int X { }", Succeeded: false, ErrorMessage: "Refused: Request touches prohibited content");
        var corrupted = new MutationCodeResult("c2", "    public int X { }");

        Assert.Contains("Refused", SynthesizedCodeGuard.FindDefect(refused, refused.ReplacementCode, "src/A.cs"));
        Assert.Contains("'X'", SynthesizedCodeGuard.FindDefect(corrupted, corrupted.ReplacementCode, "src/A.cs"));
        Assert.Null(SynthesizedCodeGuard.FindDefect(corrupted, corrupted.ReplacementCode, "src/a.ts"));
        Assert.Null(SynthesizedCodeGuard.FindDefect(corrupted with { ReplacementCode = "    public int X { get; }" }, "    public int X { get; }", "src/A.cs"));
    }

    [Fact]
    public async Task GenerateAsync_RegeneratesOnceWithRejectionReason_WhenFirstResultIsCorrupted()
    {
        var client = new ScriptedLlmClient(
            """{"target_id":"c2","code":"    public int X { }","succeeded":true}""",
            """{"target_id":"c2","code":"    public int X { get; }","succeeded":true}""");

        var result = await GenerateAsync(client);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("public int X { get; }", result.CodeSnippet.Trim());
        Assert.Equal(2, client.Requests.Count);
        // The retry carries the guard's rejection reason (computed, so the prompt wording is free to change).
        string reason = SynthesizedCodeGuard.FindDefect(new MutationCodeResult("c2", "    public int X { }"), "    public int X { }", "src/Options.cs")!;
        Assert.DoesNotContain(reason, client.Requests[0]);
        Assert.Contains(reason, client.Requests[1]);
    }

    [Fact]
    public async Task GenerateAsync_FailsMutation_WhenRegeneratedResultIsRejectedAgain()
    {
        var client = new ScriptedLlmClient(
            """{"target_id":"c2","code":"    public int X { me; }","succeeded":true}""",
            """{"target_id":"c2","code":"    public int X { }","succeeded":false,"error":"Refused: safety rules"}""");

        var result = await GenerateAsync(client);

        Assert.False(result.Succeeded);
        Assert.Equal(string.Empty, result.CodeSnippet);
        Assert.False(string.IsNullOrWhiteSpace(result.Error)); // a reason is reported; its wording is free to change
        Assert.Equal(2, client.Requests.Count);
    }

    [Fact]
    public void FindResponseDefect_FlagsPayloadInterruptedMidString_Only()
    {
        const string interrupted = "{\n  \"target_id\": \"c2\",\n  \"code\": \"public class T\\n{\\n    await\n  \"succeeded\": true\n}";
        const string escapedQuotesOnly = "{\"target_id\":\"c2\",\"code\":\"var s = \"x\";\",\"succeeded\":true}";

        Assert.NotNull(SynthesizedCodeGuard.FindResponseDefect(interrupted));
        Assert.Null(SynthesizedCodeGuard.FindResponseDefect("""{"target_id":"c2","code":"public int X { get; }","succeeded":true}"""));
        Assert.Null(SynthesizedCodeGuard.FindResponseDefect(escapedQuotesOnly));
    }

    [Fact]
    public async Task GenerateAsync_Regenerates_WhenResponseWasInterruptedMidString()
    {
        var client = new ScriptedLlmClient(
            "{\"target_id\":\"c2\",\"code\":\"    public int X { get; }\\n    public int Z\n  \"succeeded\": true\n}",
            """{"target_id":"c2","code":"    public int X { get; }","succeeded":true}""");

        var result = await GenerateAsync(client);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal("public int X { get; }", result.CodeSnippet.Trim());
        Assert.Equal(2, client.Requests.Count);
    }

    [Fact]
    public async Task GenerateAsync_CarriesPinnedInvariants_OnEveryAttempt()
    {
        const string invariants = "=== PINNED ARCHITECTURAL INVARIANTS (the changes must keep these) ===\n- Core: Never mutate L1 per task";
        var client = new ScriptedLlmClient(
            """{"target_id":"c2","code":"    public int X { }","succeeded":true}""",
            """{"target_id":"c2","code":"    public int X { get; }","succeeded":true}""");

        var result = await GenerateAsync(client, invariants);

        Assert.True(result.Succeeded, result.Error);
        Assert.All(client.Requests, request => Assert.Contains("Never mutate L1 per task", request));

        var plain = new ScriptedLlmClient("""{"target_id":"c2","code":"    public int X { get; }","succeeded":true}""");
        await GenerateAsync(plain);
        Assert.DoesNotContain("PINNED ARCHITECTURAL INVARIANTS", plain.Requests[0]);
    }

    // The editor places every line by its offset from the first, so the code reaches it with the model's indentation
    // (seen 2026-12-15: a stripped first-line indent flattened an expression-bodied member's body).
    [Theory]
    [InlineData(MutationAction.InsertBefore, "src/Options.cs", "    public bool IsNear(int d) =>\n        !Contains(d) &&\n         d > 1;")]
    [InlineData(MutationAction.ReplaceSymbol, "src/Options.cs", "    public void Run()\n    {\n        Stop();\n    }")]
    [InlineData(MutationAction.ReplaceBlock, "src/Options.cs", "        var evens = _items\n            .Where(x => x > 0)\n            .ToArray();")]
    [InlineData(MutationAction.InsertBefore, "Views/Panel.xaml", "        <Border Padding=\"4\"\n                Margin=\"2\" />")]
    public async Task GenerateAsync_KeepsTheModelsIndentation_ForEveryCodeAction(MutationAction action, string filePath, string code)
    {
        var client = new ScriptedLlmClient(JsonSerializer.Serialize(new { target_id = "c2", code = "\n" + code + "\n", succeeded = true }));
        var target = new TargetChangeItem("c2", filePath, "Change X", "X", action, "    public int Y { get; }");

        var result = await GenerateAsync(client, target: target);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(code, result.CodeSnippet);
    }

    private static Task<MutationResultData> GenerateAsync(ILlmClient client, string? architecturalScope = null, TargetChangeItem? target = null)
    {
        target ??= new TargetChangeItem("c2", "src/Options.cs", "Add X", "X", MutationAction.InsertBefore, "    public int Y { get; }");
        var profile = new ModelProviderConfig { ProfileName = "Scripted", ProviderId = "scripted", ModelName = "scripted", SupportsForcedToolChoice = false };
        var generator = new SingleMutationGenerator(new JsonSerializerOptions(), TestPrompts.Catalog);

        return generator.GenerateAsync(
            client, profile,
            new LedgerSnapshot(L0_SystemInstruction: "System", L1_WorkspaceKnowledge: string.Empty),
            new RunSegment(R0_BaseContext: string.Empty),
            "Add property X.",
            new Dictionary<string, TargetChangeItem> { ["c2"] = target },
            target, "Add X", attachments: null, cachedContentName: null, progressWriter: null, reasoningEffort: null,
            CancellationToken.None, architecturalScope: architecturalScope);
    }

    private sealed class ScriptedLlmClient : ILlmClient
    {
        private readonly Queue<string> _responses;

        public ScriptedLlmClient(params string[] responses) => _responses = new Queue<string>(responses);

        public List<string> Requests { get; } = new();
        public string ProviderId => "scripted";
        public string DefaultModel => "scripted";

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Synthesis must use the streaming transport.");

        public async IAsyncEnumerable<string> GenerateStreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(string.Join("\n", request.Messages.Select(m => m.Content)));
            await Task.Yield();
            yield return _responses.Dequeue();
        }
    }
}
