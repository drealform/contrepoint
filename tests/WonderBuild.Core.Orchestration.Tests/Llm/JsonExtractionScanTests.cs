using System.Text.Json;
using WonderBuild.Core.Llm;
using Xunit.Abstractions;

namespace WonderBuild.Core.Orchestration.Tests;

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
                Schemas.OrchestrationJsonContext.Default.BatchMutationCodeResultSchema,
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
            Schemas.OrchestrationJsonContext.Default.FileRequisitionSchema,
            f => f.RequiredFiles.Count,
            out var parsed,
            out var error);

        Assert.True(ok, error);
        Assert.Equal("fix", parsed!.Intent);
    }
}
