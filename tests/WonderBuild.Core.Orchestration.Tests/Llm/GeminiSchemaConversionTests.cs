using System.Collections.Generic;
using System.Text.Json;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Orchestration.Schemas;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

public sealed class GeminiSchemaConversionTests
{
    private static JsonElement Convert(JsonElement schema) =>
        JsonSerializer.SerializeToElement(UnifiedToolRegistry.ConvertToGeminiResponseSchema(schema));

    [Fact]
    public void ReusedType_PointerReference_IsInlinedEverywhere()
    {
        var gemini = Convert(ModelSchemaFactory.Create(typeof(TaskOutlineSchema), WonderBuild.Tests.Shared.TestPrompts.Catalog));
        var props = gemini.GetProperty("properties");

        var topLevelItem = props.GetProperty("changes").GetProperty("items");
        var optionItem = props.GetProperty("options").GetProperty("items").GetProperty("properties").GetProperty("changes").GetProperty("items");

        Assert.Equal("object", topLevelItem.GetProperty("type").GetString());
        Assert.True(topLevelItem.GetProperty("properties").TryGetProperty("anchor", out _));
        Assert.Equal(optionItem.GetProperty("properties").EnumerateObject().Count(), topLevelItem.GetProperty("properties").EnumerateObject().Count());
    }

    [Fact]
    public void DefsReference_IsResolved()
    {
        var schema = JsonDocument.Parse("""
            {"type":"object","properties":{"node":{"$ref":"#/$defs/Leaf"}},"$defs":{"Leaf":{"type":"object","properties":{"name":{"type":"string"}}}}}
            """).RootElement;

        var node = Convert(schema).GetProperty("properties").GetProperty("node");

        Assert.Equal("string", node.GetProperty("properties").GetProperty("name").GetProperty("type").GetString());
    }

    [Fact]
    public void SelfReference_StopsAtAnOpenObject()
    {
        var schema = JsonDocument.Parse("""
            {"type":"object","properties":{"child":{"$ref":"#"}}}
            """).RootElement;

        var child = Convert(schema).GetProperty("properties").GetProperty("child");

        Assert.Equal("object", child.GetProperty("type").GetString());
        Assert.Equal("object", child.GetProperty("properties").GetProperty("child").GetProperty("type").GetString());
    }

    [Fact]
    public void UnresolvableReference_FailsFast()
    {
        var schema = JsonDocument.Parse("""{"type":"object","properties":{"x":{"$ref":"#/$defs/Missing"}}}""").RootElement;

        Assert.Throws<System.InvalidOperationException>(() => UnifiedToolRegistry.ConvertToGeminiResponseSchema(schema));
    }
}
