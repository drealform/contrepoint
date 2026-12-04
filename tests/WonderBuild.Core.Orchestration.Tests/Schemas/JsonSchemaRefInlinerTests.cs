using System.Text.Json;
using WonderBuild.Core.Llm.Schemas;
using Xunit;

namespace WonderBuild.Core.Tests.Schemas;

public sealed class JsonSchemaRefInlinerTests
{
    [Fact]
    public void Inline_SimpleRef_ReplacesWithDefinitionAndStripsDefs()
    {
        const string schemaJson = """
        {
          "type": "object",
          "properties": {
            "user": {
              "$ref": "#/$defs/User"
            }
          },
          "$defs": {
            "User": {
              "type": "object",
              "properties": {
                "name": { "type": "string" }
              }
            }
          }
        }
        """;

        using var doc = JsonDocument.Parse(schemaJson);
        var inlined = JsonSchemaRefInliner.Inline(doc.RootElement);

        Assert.False(inlined.TryGetProperty("$defs", out _));
        Assert.True(inlined.TryGetProperty("properties", out var props));
        Assert.True(props.TryGetProperty("user", out var userProp));
        Assert.False(userProp.TryGetProperty("$ref", out _));
        Assert.True(userProp.TryGetProperty("properties", out var userSubProps));
        Assert.True(userSubProps.TryGetProperty("name", out var nameProp));
        Assert.Equal("string", nameProp.GetProperty("type").GetString());
    }

    [Fact]
    public void Inline_LegacyDefinitions_InlinesCorrectly()
    {
        const string schemaJson = """
        {
          "type": "object",
          "properties": {
            "status": {
              "$ref": "#/definitions/StatusEnum"
            }
          },
          "definitions": {
            "StatusEnum": {
              "type": "string",
              "enum": ["Active", "Inactive"]
            }
          }
        }
        """;

        using var doc = JsonDocument.Parse(schemaJson);
        var inlined = JsonSchemaRefInliner.Inline(doc.RootElement);

        Assert.False(inlined.TryGetProperty("definitions", out _));
        var statusProp = inlined.GetProperty("properties").GetProperty("status");
        Assert.Equal("string", statusProp.GetProperty("type").GetString());
        Assert.Equal(2, statusProp.GetProperty("enum").GetArrayLength());
    }

    [Fact]
    public void Inline_CircularReference_BreaksRecursionGracefully()
    {
        const string schemaJson = """
        {
          "type": "object",
          "properties": {
            "node": {
              "$ref": "#/$defs/Node"
            }
          },
          "$defs": {
            "Node": {
              "type": "object",
              "properties": {
                "next": {
                  "$ref": "#/$defs/Node"
                }
              }
            }
          }
        }
        """;

        using var doc = JsonDocument.Parse(schemaJson);
        var inlined = JsonSchemaRefInliner.Inline(doc.RootElement);

        Assert.True(inlined.TryGetProperty("properties", out var props));
        Assert.True(props.TryGetProperty("node", out var node));
        Assert.True(node.TryGetProperty("properties", out var nodeProps));
        Assert.True(nodeProps.TryGetProperty("next", out var nextNode));
        // Circular ref should be safely terminated
        Assert.Equal(JsonValueKind.Object, nextNode.ValueKind);
    }
}
