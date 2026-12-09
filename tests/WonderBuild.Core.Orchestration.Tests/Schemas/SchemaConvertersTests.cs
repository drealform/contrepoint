using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using WonderBuild.Core.Llm.Schemas;
using Xunit;

namespace WonderBuild.Core.Tests.Schemas;

public sealed class SchemaConvertersTests
{
    private sealed record CategoryContainer(
        [property: JsonPropertyName("category"), JsonConverter(typeof(FlexibleChallengeCategoryConverter))]
        ChallengeCategory Category
    );

    private sealed record StringOrArrayContainer(
        [property: JsonPropertyName("description"), JsonConverter(typeof(StringOrStringArrayConverter))]
        string Description
    );

    private sealed record TolerantIntContainer(
        [property: JsonPropertyName("lineNumber"), JsonConverter(typeof(TolerantNullableIntConverter))]
        int? LineNumber
    );

    [Theory]
    [InlineData("\"concurrency\"", ChallengeCategory.Concurrency)]
    [InlineData("\"thread_safety\"", ChallengeCategory.Concurrency)]
    [InlineData("\"exception_handling\"", ChallengeCategory.ExceptionHandling)]
    [InlineData("\"logic_flaw\"", ChallengeCategory.Logic)]
    [InlineData("\"security_flaw\"", ChallengeCategory.Security)]
    [InlineData("\"performance_overhead\"", ChallengeCategory.Performance)]
    [InlineData("\"edge_case\"", ChallengeCategory.EdgeCase)]
    [InlineData("\"unknown_category\"", ChallengeCategory.Architecture)]
    [InlineData("\"\"", ChallengeCategory.Architecture)]
    public void FlexibleChallengeCategoryConverter_DeserializesExpectedCategory(string jsonSnippet, ChallengeCategory expected)
    {
        var json = $"{{\"category\":{jsonSnippet}}}";
        var result = JsonSerializer.Deserialize<CategoryContainer>(json);

        Assert.NotNull(result);
        Assert.Equal(expected, result.Category);
    }

    private sealed record ChallengeContainer(
        [property: JsonPropertyName("category"), JsonConverter(typeof(FlexibleChallengeCategoryConverter))]
        ChallengeCategory Category,
        [property: JsonPropertyName("level"), JsonConverter(typeof(FlexibleChallengeLevelConverter))]
        ChallengeLevel Level,
        [property: JsonPropertyName("note")]
        string? Note
    );

    [Theory]
    [InlineData("{\"category\":{\"name\":\"logic\"},\"level\":\"high\",\"note\":\"kept\"}", ChallengeCategory.Architecture, ChallengeLevel.High)]
    [InlineData("{\"category\":[\"logic\",\"race\"],\"level\":\"high\",\"note\":\"kept\"}", ChallengeCategory.Architecture, ChallengeLevel.High)]
    [InlineData("{\"category\":\"logic\",\"level\":{\"value\":\"high\"},\"note\":\"kept\"}", ChallengeCategory.Logic, ChallengeLevel.Moderate)]
    [InlineData("{\"category\":\"logic\",\"level\":[1,[2]],\"note\":\"kept\"}", ChallengeCategory.Logic, ChallengeLevel.Moderate)]
    [InlineData("{\"category\":7,\"level\":null,\"note\":\"kept\"}", ChallengeCategory.Architecture, ChallengeLevel.Moderate)]
    public void FlexibleChallengeConverters_ObjectOrArrayValue_FallsBackToTheDefaultAndKeepsParsing(string json, ChallengeCategory category, ChallengeLevel level)
    {
        var result = JsonSerializer.Deserialize<ChallengeContainer>(json);

        Assert.NotNull(result);
        Assert.Equal(category, result.Category);
        Assert.Equal(level, result.Level);
        Assert.Equal("kept", result.Note);
    }

    [Fact]
    public void FlexibleChallengeCategoryConverter_SerializesToLowercaseString()
    {
        var container = new CategoryContainer(ChallengeCategory.ExceptionHandling);
        var json = JsonSerializer.Serialize(container);

        Assert.Contains("\"category\":\"exceptionhandling\"", json);
    }

    [Theory]
    [InlineData("\"Simple description\"", "Simple description")]
    [InlineData("null", "")]
    [InlineData("123.45", "123.45")]
    [InlineData("true", "True")]
    public void StringOrStringArrayConverter_ScalarValues_ReadAsString(string jsonValue, string expected)
    {
        var result = JsonSerializer.Deserialize<StringOrArrayContainer>($"{{\"description\":{jsonValue}}}");

        Assert.NotNull(result);
        Assert.Equal(expected, result.Description);
    }

    [Fact]
    public void StringOrStringArrayConverter_ArrayOfStrings_JoinsWithNewlines()
    {
        const string json = "{\"description\":[\"Line 1\",\"Line 2\",\"Line 3\"]}";
        var result = JsonSerializer.Deserialize<StringOrArrayContainer>(json);

        Assert.NotNull(result);
        Assert.Equal($"Line 1{Environment.NewLine}Line 2{Environment.NewLine}Line 3", result.Description);
    }

    private sealed record CodeContainer(
        [property: JsonPropertyName("code"), JsonConverter(typeof(EscapedCodeStringConverter))]
        string Code
    );

    [Theory]
    [InlineData("{\"code\":\"var x = 10;\"}", "var x = 10;")]
    [InlineData("{\"code\":\"```csharp\\nvar x = 10;\\nreturn x;\\n```\"}", "var x = 10;\nreturn x;\n")]
    [InlineData("{\"code\":\"<![CDATA[var x = 10;]]>\"}", "var x = 10;")]
    [InlineData("{\"code\":\"\"}", "")]
    public void EscapedCodeStringConverter_DeserializesFencesAndCData(string json, string expectedCode)
    {
        var result = JsonSerializer.Deserialize<CodeContainer>(json);
        Assert.NotNull(result);
        Assert.Equal(expectedCode, result.Code);
    }

    [Theory]
    [InlineData("10", 10)]
    [InlineData("\"25\"", 25)]
    [InlineData("null", null)]
    [InlineData("-5", null)]
    [InlineData("\"abc\"", null)]
    public void TolerantNullableIntConverter_DeserializesTolerantly(string jsonVal, int? expected)
    {
        var json = $"{{\"lineNumber\":{jsonVal}}}";
        var result = JsonSerializer.Deserialize<TolerantIntContainer>(json);

        Assert.NotNull(result);
        Assert.Equal(expected, result.LineNumber);
    }

    [Fact]
    public void TolerantNullableIntConverter_SerializesCorrectly()
    {
        var withVal = new TolerantIntContainer(42);
        Assert.Contains("\"lineNumber\":42", JsonSerializer.Serialize(withVal));

        var nullVal = new TolerantIntContainer(null);
        Assert.Contains("\"lineNumber\":null", JsonSerializer.Serialize(nullVal));
    }

    [Theory]
    [InlineData("New", MutationAction.InsertBefore)]
    [InlineData("insert_before", MutationAction.InsertBefore)]
    [InlineData("delete_file", MutationAction.DeleteFile)]
    [InlineData("Replace", MutationAction.ReplaceBlock)]
    [InlineData("Delete", MutationAction.DeleteBlock)]
    [InlineData("ReplaceSymbol", MutationAction.ReplaceSymbol)]
    [InlineData("delete_symbol", MutationAction.DeleteSymbol)]
    [InlineData("ReplaceBlock", MutationAction.ReplaceBlock)]
    [InlineData("replace_file", MutationAction.ReplaceFile)]
    [InlineData("rewrite-file", MutationAction.ReplaceFile)]
    public void FlexibleMutationActionConverter_TryParseAction_KnownOrLegacyValue_Maps(string raw, MutationAction expected)
    {
        Assert.True(FlexibleMutationActionConverter.TryParseAction(raw, out var action));
        Assert.Equal(expected, action);
    }

    [Theory]
    [InlineData("")]
    [InlineData("frobnicate")]
    [InlineData("1")]
    public void FlexibleMutationActionConverter_TryParseAction_UnknownOrNumeric_ReturnsFalse(string raw)
    {
        Assert.False(FlexibleMutationActionConverter.TryParseAction(raw, out _));
    }
}
