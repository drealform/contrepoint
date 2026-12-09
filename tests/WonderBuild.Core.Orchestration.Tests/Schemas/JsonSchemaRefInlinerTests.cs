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

    [Fact]
    public void Inline_PointerToAReusedInlineType_InlinesItsSchema()
    {
        // The schema generator writes a reused type in full at its first occurrence and points there afterwards.
        const string schemaJson = """
        {
          "type": "object",
          "properties": {
            "options": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "changes": {
                    "type": "array",
                    "items": {
                      "type": "object",
                      "properties": { "path": { "type": "string" } },
                      "required": ["path"]
                    }
                  }
                }
              }
            },
            "extraChanges": {
              "type": "array",
              "items": { "$ref": "#/properties/options/items/properties/changes/items" }
            }
          }
        }
        """;

        using var doc = JsonDocument.Parse(schemaJson);
        var inlined = JsonSchemaRefInliner.Inline(doc.RootElement);

        var item = inlined.GetProperty("properties").GetProperty("extraChanges").GetProperty("items");
        Assert.False(item.TryGetProperty("$ref", out _));
        Assert.Equal("object", item.GetProperty("type").GetString());
        Assert.Equal("string", item.GetProperty("properties").GetProperty("path").GetProperty("type").GetString());
        Assert.Equal("path", item.GetProperty("required")[0].GetString());
    }

    [Fact]
    public void Inline_PointerWithEscapedSegments_ResolvesTheEscapedNames()
    {
        const string schemaJson = """
        {
          "type": "object",
          "properties": {
            "a/b": { "type": "string" },
            "c~d": { "type": "integer" },
            "first": { "$ref": "#/properties/a~1b" },
            "second": { "$ref": "#/properties/c~0d" }
          }
        }
        """;

        using var doc = JsonDocument.Parse(schemaJson);
        var props = JsonSchemaRefInliner.Inline(doc.RootElement).GetProperty("properties");

        Assert.Equal("string", props.GetProperty("first").GetProperty("type").GetString());
        Assert.Equal("integer", props.GetProperty("second").GetProperty("type").GetString());
    }

    [Fact]
    public void Inline_CyclicPointerReference_EndsInAnOpenSchema()
    {
        const string schemaJson = """
        {
          "type": "object",
          "properties": {
            "node": {
              "type": "object",
              "properties": {
                "value": { "type": "string" },
                "next": { "$ref": "#/properties/node" }
              }
            }
          }
        }
        """;

        using var doc = JsonDocument.Parse(schemaJson);
        var inlined = JsonSchemaRefInliner.Inline(doc.RootElement);

        var next = inlined.GetProperty("properties").GetProperty("node").GetProperty("properties").GetProperty("next");
        // One level is expanded; the reference inside that copy is the cycle and ends as {}.
        Assert.Equal("string", next.GetProperty("properties").GetProperty("value").GetProperty("type").GetString());
        var innerNext = next.GetProperty("properties").GetProperty("next");
        Assert.Equal(JsonValueKind.Object, innerNext.ValueKind);
        Assert.Empty(innerNext.EnumerateObject());
    }
}
