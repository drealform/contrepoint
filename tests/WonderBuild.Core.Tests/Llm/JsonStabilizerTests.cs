using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Tests.Llm;

public sealed class JsonStabilizerTests
{
    [Fact]
    public void Repair_ValidJson_ReturnsSameAndReportsNoIssues()
    {
        string json = "{\"name\": \"WonderBuild\", \"version\": 1}";

        string result = JsonStabilizer.Repair(json, out var issues);

        Assert.Equal(json, result);
        Assert.Empty(issues);
    }

    [Theory]
    // Markdown fences
    [InlineData("```json\n{\"task\": \"build\"}\n```", new[] { "{\"task\": \"build\"}" }, new[] { "```" })]
    // Doubled XML attribute quotes heal to a single escaped quote
    [InlineData(
        "{\"code\": \"<ComboBox FontSize=\"\"11\"\" Height=\"\"26\"\" />\"}",
        new[] { "FontSize=\\\"11\\\"", "Height=\\\"26\\\"" },
        new[] { "FontSize=\\\"\\\"11" })]
    // Line and block comments
    [InlineData(
        "{\n  // Single line comment\n  \"key\": \"value\" /* inline comment */\n}",
        new[] { "\"key\": \"value\"" },
        new[] { "// Single line comment", "/* inline comment */" })]
    public void Repair_MalformedInput_FixesAndReportsIssue(string raw, string[] mustContain, string[] mustNotContain)
    {
        string result = JsonStabilizer.Repair(raw, out var issues);

        foreach (var fragment in mustContain) Assert.Contains(fragment, result);
        foreach (var fragment in mustNotContain) Assert.DoesNotContain(fragment, result);
        Assert.NotEmpty(issues);
    }

    [Fact]
    public void Repair_UnescapedQuotesAndTrailingCommas_FixesAndReportsBoth()
    {
        string raw = "{\n  \"message\": \"He said \"hello\" to me\",\n  \"count\": 5,\n}";

        string result = JsonStabilizer.Repair(raw, out var issues);

        Assert.Contains("\\\"hello\\\"", result);
        Assert.DoesNotContain("5,", result);
        Assert.True(issues.Count >= 2, string.Join("; ", issues));
    }

    [Fact]
    public void Repair_UnclosedBrackets_BalancesStructureAndReportsIssue()
    {
        string raw = "{\"items\": [{\"id\": 1}, {\"id\": 2";

        string result = JsonStabilizer.Repair(raw, out var issues);

        Assert.EndsWith("}]}", result);
        Assert.NotEmpty(issues);
    }

    [Fact]
    public void Repair_InvalidEscapeInWindowsPath_ReEscapesBackslashAndParses()
    {
        string raw = "{\"changes\":[{\"id\":\"change-1\",\"path\":\"src\\Orders\\Service.cs\"}]}";

        string result = JsonStabilizer.Repair(raw, out var issues);

        Assert.Contains("src\\\\Orders\\\\Service.cs", result);
        using var doc = System.Text.Json.JsonDocument.Parse(result);
        Assert.Equal("src\\Orders\\Service.cs", doc.RootElement.GetProperty("changes")[0].GetProperty("path").GetString());
        Assert.NotEmpty(issues);
    }

    [Fact]
    public void Repair_ValidEscapeSequences_AreUntouched()
    {
        string json = "{\"code\":\"a\\tb\\nc\\\"d\\\\e\\/f\\u0041\",\"bold\":\"\\b\\f\\r\"}";

        string result = JsonStabilizer.Repair(json, out var issues);

        Assert.Equal(json, result);
        Assert.Empty(issues);
        using var doc = System.Text.Json.JsonDocument.Parse(result);
        Assert.Equal("a\tb\nc\"d\\e/fA", doc.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public void Repair_InvalidRegexEscape_PreservesLiteralSequence()
    {
        string raw = "{\"pattern\":\"\\d+\\s\"}";

        string result = JsonStabilizer.Repair(raw, out _);

        using var doc = System.Text.Json.JsonDocument.Parse(result);
        Assert.Equal("\\d+\\s", doc.RootElement.GetProperty("pattern").GetString());
    }

    [Fact]
    public void Repair_TrailingBackslashBeforeClosingQuote_KeepsExistingBehavior()
    {
        // The backslash escapes the closing quote (valid escape), the string stays
        // unterminated, and BalanceBrackets closes it at EOF with quote + brace.
        string raw = "{\"path\":\"C:\\dir\\\"";

        string result = JsonStabilizer.Repair(raw, out _);

        Assert.EndsWith("\"}", result);
        using var doc = System.Text.Json.JsonDocument.Parse(result);
        Assert.Equal("C:\\dir\"", doc.RootElement.GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("{\"a\":\"x\\", "x")]
    [InlineData("{\"a\":\"x\\u12", "x")]
    [InlineData("{\"a\":\"x\\u", "x")]
    [InlineData("{\"a\":\"menu", "menu")]
    [InlineData("{\"a\":\"a\\\\u12", "a\\u12")]
    public void Repair_CutInsideString_ClosesIntoValidJson(string raw, string expected)
    {
        string result = JsonStabilizer.Repair(raw, out _);

        using var doc = System.Text.Json.JsonDocument.Parse(result);
        Assert.Equal(expected, doc.RootElement.GetProperty("a").GetString());
    }

    [Theory]
    [InlineData("{\"target_changes\":[{\"id\":\"m1\",\"rationale\":\"cut mid-str", true)]
    [InlineData("{\"target_changes\":[{\"id\":\"m1\",\"file_path\":\"A.cs\"},", true)]
    [InlineData("{\"target_changes\":[{\"id\":\"m1\",\"file_path\":\"A.cs\"}]", false)]
    [InlineData("{\"target_changes\":[{\"id\":\"m1\",\"file_path\":\"A.cs\"}]}", false)]
    public void AppearsTruncated_DetectsOutputLimitCutWithoutFlaggingSingleMissingOuterBrace(string raw, bool expected)
    {
        Assert.Equal(expected, JsonStabilizer.AppearsTruncated(raw));
    }

    [Theory]
    // Prose around complete JSON: an odd quote or an open bracket in it says nothing about the JSON.
    [InlineData("Here is the \"plan:\n{\"target_changes\":[{\"id\":\"m1\",\"file_path\":\"A.cs\"}]}", false)]
    [InlineData("{\"target_changes\":[{\"id\":\"m1\",\"file_path\":\"A.cs\"}]}\nNote: the 5\" screen case is not covered.", false)]
    [InlineData("The plan (see [1 below):\n{\"target_changes\":[{\"id\":\"m1\"}]}\nIt covers the \"happy path only.", false)]
    // Prose first, then JSON that really is cut off.
    [InlineData("Here is the \"plan\":\n{\"target_changes\":[{\"id\":\"m1\",\"rationale\":\"cut mid-str", true)]
    [InlineData("Here is the plan:\n{\"target_changes\":[{\"id\":\"m1\",\"file_path\":\"A.cs\"},", true)]
    // No JSON at all.
    [InlineData("I could not produce a \"plan for this request.", false)]
    public void AppearsTruncated_JudgesOnlyTheJsonNotTheProseAroundIt(string raw, bool expected)
    {
        Assert.Equal(expected, JsonStabilizer.AppearsTruncated(raw));
    }
}
