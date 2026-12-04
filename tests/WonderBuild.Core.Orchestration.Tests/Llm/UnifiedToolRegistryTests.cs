using System.Text.Json;
using Microsoft.Extensions.AI;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Tests.Llm.Schemas;

public class UnifiedToolRegistryTests
{
    public UnifiedToolRegistryTests()
    {
        OrchestrationToolInitializer.Register(TestPrompts.Catalog);
    }

    [Fact]
    public void AllSpecs_ContainsExpectedFiveToolsInFixedSequence()
    {
        // Assert
        Assert.NotNull(UnifiedToolRegistry.AllSpecs);
        Assert.Equal(5, UnifiedToolRegistry.AllSpecs.Count);

        Assert.Equal("request_workspace_files", UnifiedToolRegistry.AllSpecs[0].ToolName);
        Assert.Equal(typeof(FileRequisitionSchema), UnifiedToolRegistry.AllSpecs[0].SchemaType);

        Assert.Equal("submit_change_set", UnifiedToolRegistry.AllSpecs[1].ToolName);
        Assert.Equal(typeof(TaskOutlineSchema), UnifiedToolRegistry.AllSpecs[1].SchemaType);

        Assert.Equal("stage_synthesized_code", UnifiedToolRegistry.AllSpecs[2].ToolName);
        Assert.Equal(typeof(MutationCodeResult), UnifiedToolRegistry.AllSpecs[2].SchemaType);

        Assert.Equal("stage_batch_synthesized_code", UnifiedToolRegistry.AllSpecs[3].ToolName);
        Assert.Equal(typeof(BatchMutationCodeResultSchema), UnifiedToolRegistry.AllSpecs[3].SchemaType);

        Assert.Equal("submit_task_plan", UnifiedToolRegistry.AllSpecs[4].ToolName);
        Assert.Equal(typeof(PlanDraftSchema), UnifiedToolRegistry.AllSpecs[4].SchemaType);
    }

    [Fact]
    public void ApplyUnifiedTools_ConfiguresChatOptionsCorrectly()
    {
        const string targetTool = "stage_synthesized_code";
        var options = new ChatOptions();

        // Act
        UnifiedToolRegistry.ApplyUnifiedTools(options, targetTool);

        // Assert
        Assert.NotNull(options.Tools);
        Assert.Equal(5, options.Tools.Count);
        Assert.False(options.AllowMultipleToolCalls);

        // Verify specific tool mode is required
        Assert.NotNull(options.ToolMode);
        Assert.IsType<RequiredChatToolMode>(options.ToolMode);
        var requiredMode = (RequiredChatToolMode)options.ToolMode;
        Assert.Equal(targetTool, requiredMode.RequiredFunctionName);

        // The advertised tools are the registered specs, in order (names are pinned in AllSpecs_Contains...)
        Assert.Equal(UnifiedToolRegistry.AllSpecs.Select(s => s.ToolName), options.Tools.Select(t => t.Name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void ApplyUnifiedTools_WithNullOrWhitespaceTargetTool_SetsToolModeNone(string? targetToolName)
    {
        var options = new ChatOptions();
        UnifiedToolRegistry.ApplyUnifiedTools(options, targetToolName);

        Assert.NotNull(options.Tools);
        Assert.Equal(ChatToolMode.None, options.ToolMode);
    }

    [Fact]
    public void ApplyUnifiedToolsGemini_ConfiguresPayloadCorrectly()
    {
        const string targetTool = "stage_batch_synthesized_code";
        var payload = new Dictionary<string, object>();

        // Act
        UnifiedToolRegistry.ApplyUnifiedToolsGemini(payload, targetTool);

        // Assert
        Assert.True(payload.ContainsKey("tools"));
        Assert.True(payload.ContainsKey("toolConfig"));

        var toolsObj = payload["tools"] as IReadOnlyList<object>;
        Assert.NotNull(toolsObj);
        Assert.Single(toolsObj);

        var firstToolEntry = toolsObj[0] as Dictionary<string, object>;
        Assert.NotNull(firstToolEntry);
        Assert.True(firstToolEntry.ContainsKey("functionDeclarations"));

        var declarations = firstToolEntry["functionDeclarations"] as IReadOnlyList<object>;
        Assert.NotNull(declarations);
        Assert.Equal(5, declarations.Count);

        // Verify toolConfig serialization shape
        var toolConfig = payload["toolConfig"];
        Assert.NotNull(toolConfig);

        var configJson = JsonSerializer.Serialize(toolConfig);
        using var doc = JsonDocument.Parse(configJson);
        var root = doc.RootElement;

        Assert.True(root.TryGetProperty("functionCallingConfig", out var fnConfig));
        Assert.Equal("ANY", fnConfig.GetProperty("mode").GetString());

        var allowedNames = fnConfig.GetProperty("allowedFunctionNames");
        Assert.Equal(JsonValueKind.Array, allowedNames.ValueKind);
        Assert.Equal(1, allowedNames.GetArrayLength());
        Assert.Equal(targetTool, allowedNames[0].GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void ApplyUnifiedToolsGemini_WithoutATargetRequiresAnyTool(string? noName)
    {
        // No name: a call to any of the tools is required and the prompt names the one (LlmRequest.AnyTool).
        var payload = new Dictionary<string, object>();
        UnifiedToolRegistry.ApplyUnifiedToolsGemini(payload, noName);

        var fnConfig = JsonDocument.Parse(JsonSerializer.Serialize(payload["toolConfig"])).RootElement.GetProperty("functionCallingConfig");
        Assert.Equal("ANY", fnConfig.GetProperty("mode").GetString());
        Assert.False(fnConfig.TryGetProperty("allowedFunctionNames", out _));
    }

    [Fact]
    public async Task PrecompiledAiTools_InvokeCoreAsync_ThrowsNotSupportedException()
    {
        // Arrange
        var options = new ChatOptions();
        UnifiedToolRegistry.ApplyUnifiedTools(options, "submit_change_set");
        var tool = Assert.IsAssignableFrom<AIFunction>(options.Tools![0]);

        // Act & Assert: Schema carriers must refuse direct client execution
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            await tool.InvokeAsync(new AIFunctionArguments(), CancellationToken.None);
        });
    }

    [Fact]
    public void ConvertToGeminiResponseSchema_ConvertsObjectSchemaWithProperties()
    {
        // Arrange: valid JSON schema representing an object with properties
        const string rawSchema = """
        {
            "type": "object",
            "properties": {
                "id": { "type": "string" },
                "count": { "type": "integer" }
            },
            "required": ["id"]
        }
        """;

        using var doc = JsonDocument.Parse(rawSchema);

        // Act
        var result = UnifiedToolRegistry.ConvertToGeminiResponseSchema(doc.RootElement);

        // Assert
        Assert.NotNull(result);
        var dict = Assert.IsAssignableFrom<IDictionary<string, object?>>(result);
        Assert.Equal("object", dict["type"]);
        Assert.True(dict.ContainsKey("properties"));
        Assert.True(dict.ContainsKey("required"));

        var requiredList = Assert.IsAssignableFrom<IList<string>>(dict["required"]);
        Assert.Contains("id", requiredList);
    }

    [Fact]
    public void ToolsManifestJson_IsMinifiedAndContainsEveryRegisteredTool()
    {
        var manifest = UnifiedToolRegistry.ToolsManifestJson;

        Assert.NotNull(manifest);
        Assert.DoesNotContain("\n", manifest);
        Assert.DoesNotContain("  ", manifest);
        foreach (var spec in UnifiedToolRegistry.AllSpecs)
        {
            Assert.Contains(spec.ToolName, manifest);
        }
        Assert.Contains("submit_task_plan", manifest);
    }
}
