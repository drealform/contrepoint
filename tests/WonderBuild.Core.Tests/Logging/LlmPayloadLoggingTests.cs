using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Logging;
using WonderBuild.Core.Logging;
using Xunit;

namespace WonderBuild.Core.Tests.Logging;

[Collection(GlobalSerilogLoggerCollection.Name)]
public sealed class LlmPayloadLoggingTests : IDisposable
{
    private readonly string _testLogDir;

    public LlmPayloadLoggingTests()
    {
        _testLogDir = Path.Combine(Path.GetTempPath(), $"WB_LogTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_testLogDir);
        AppLogger.OverrideLogPath = _testLogDir;
        AppLogger.Initialize();
    }

    public void Dispose()
    {
        AppLogger.Shutdown();
        AppLogger.OverrideLogPath = null;
        try
        {
            if (Directory.Exists(_testLogDir))
            {
                Directory.Delete(_testLogDir, recursive: true);
            }
        }
        catch { }
    }

    [Fact]
    public void LlmPayloadLogger_WritesPromptAndResponseToSeparatePromptsLog()
    {
        var profile = new ModelProviderConfig
        {
            ProfileName = "TestProfile",
            ModelName = "test-model-v1"
        };

        var messages = new List<LlmChatMessage>
        {
            new(LlmRole.System, "You are a specialized architectural assistant with Lean AST access."),
            new(LlmRole.User, "=== AST CONTEXT ===\nclass Foo { void Bar(); }\n=== FILE SOURCE ===\nvoid Bar() { Console.WriteLine(); }\nUSER PROMPT: Implement auth")
        };

        string correlationId = "test_corr_123";

        LlmPayloadLogger.LogPromptDispatched(
            correlationId,
            profile,
            "https://api.test.com/v1",
            "TestSchema",
            1500,
            2400,
            messages);

        string rawResponse = "{\"notes\":\"Auth implemented\",\"changes\":[]}";
        LlmPayloadLogger.LogResponseReceived(
            correlationId,
            profile.ProfileName,
            profile.ModelName,
            TimeSpan.FromSeconds(2.5),
            12,
            new TokenUsageInfo(1500, 100, 1600, 0),
            rawResponse);

        // Flush logger
        AppLogger.Shutdown();

        var promptLogFile = Directory.GetFiles(_testLogDir, "prompts-*.log").FirstOrDefault();
        Assert.NotNull(promptLogFile);

        string promptLogContent = File.ReadAllText(promptLogFile!);

        // Verify AST and full source are in the separate prompts log
        Assert.Contains("=== AST CONTEXT ===", promptLogContent);
        Assert.Contains("class Foo { void Bar(); }", promptLogContent);
        Assert.Contains("=== FILE SOURCE ===", promptLogContent);
        Assert.Contains("{\"notes\":\"Auth implemented\",\"changes\":[]}", promptLogContent);
        Assert.Contains("test_corr_123", promptLogContent);
    }

    private sealed record TestAnswer(string Notes);

    private static readonly ModelProviderConfig Profile = new() { ProfileName = "TestProfile", ModelName = "test-model-v1" };

    private static readonly List<LlmChatMessage> Messages = new() { new(LlmRole.User, "Do the thing.") };

    private static StructuredOutputSpec Spec(string description) => new(
        typeof(TestAnswer),
        System.Text.Json.JsonDocument.Parse("""{"type":"object","properties":{"notes":{"type":"string","description":"The answer's notes field."}}}""").RootElement,
        "submit_test_answer",
        description);

    private string ReadPromptsLog()
    {
        AppLogger.Shutdown();
        return File.ReadAllText(Directory.GetFiles(_testLogDir, "prompts-*.log").Single());
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

    [Fact]
    public void Offered_tools_are_written_in_full_once_then_referred_to_by_hash()
    {
        var spec = Spec("Submits the test answer.");
        WonderBuild.Core.Llm.Schemas.UnifiedToolRegistry.RegisterSpecs(new[] { spec });

        LlmPayloadLogger.LogPromptDispatched("first", Profile, "https://api.test", "TestAnswer", 10, 10, Messages, spec, toolsOffered: true);
        LlmPayloadLogger.LogPromptDispatched("second", Profile, "https://api.test", "TestAnswer", 10, 10, Messages, spec, toolsOffered: true);

        string log = ReadPromptsLog();
        Assert.Contains(">>> TOOLS (call required: submit_test_answer), sha256 ", log);
        Assert.Equal(1, Count(log, "Submits the test answer."));
        Assert.Equal(1, Count(log, "The answer's notes field."));
        Assert.Contains("<<< END TOOLS <<<", log);
        Assert.Contains(": as written in full at ", log);
    }

    [Fact]
    public void Without_tools_the_answer_schema_is_written_and_a_plain_call_writes_neither()
    {
        LlmPayloadLogger.LogPromptDispatched("schema", Profile, "https://api.test", "TestAnswer", 10, 10, Messages, Spec("unused"), toolsOffered: false);
        LlmPayloadLogger.LogPromptDispatched("plain", Profile, "https://api.test", null, 10, 10, Messages);

        string log = ReadPromptsLog();
        Assert.Contains(">>> ANSWER SCHEMA (TestAnswer), sha256 ", log);
        Assert.Contains("The answer's notes field.", log);
        Assert.Contains("<<< END ANSWER <<<", log);
        Assert.DoesNotContain(">>> TOOLS", log);
        Assert.Equal(1, Count(log, ">>> ANSWER SCHEMA"));
    }
}
