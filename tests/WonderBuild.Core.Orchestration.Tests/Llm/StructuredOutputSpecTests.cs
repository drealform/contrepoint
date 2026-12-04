using System.Text.Json;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Tests.Llm;

public sealed class StructuredOutputSpecTests
{
    private static readonly JsonElement _objectSchema = JsonDocument.Parse("{\"type\":\"object\"}").RootElement;

    [Theory]
    [InlineData(null, "tool_name")]
    [InlineData(typeof(string), "   ")]
    [InlineData(typeof(string), "tool.with.dots")]
    [InlineData(typeof(string), "a_very_long_tool_name_that_exceeds_sixty_four_characters_limit_by_a_long_shot_indeed")]
    public void Constructor_InvalidArguments_ThrowsException(Type? schemaType, string? toolName)
    {
        Assert.ThrowsAny<ArgumentException>(() => new StructuredOutputSpec(schemaType!, _objectSchema, toolName!, "description"));
    }

    [Fact]
    public void Constructor_NullDescription_NormalizesToEmpty()
    {
        var spec = new StructuredOutputSpec(typeof(int), _objectSchema, "valid_name", null!);

        Assert.Equal(string.Empty, spec.ToolDescription);
    }

    [Fact]
    public void Constructor_Non_objectSchema_Throws()
    {
        Assert.Throws<ArgumentException>(() => new StructuredOutputSpec(typeof(int), default, "valid_name", "description"));
    }
}
