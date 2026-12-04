using System.Text.Json;
using WonderBuild.Contracts.Workspace;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>
/// The Brain's scope filter and both Hands read a scope pattern one way; the shared cases are what VS Code Hands tests
/// its own copy against too (outlineSelection.test.ts).
/// </summary>
public sealed class ScopePatternsTests
{
    public static TheoryData<string, string, bool, string> SharedCases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "scope-patterns.json")));
        var data = new TheoryData<string, string, bool, string>();
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            data.Add(c.GetProperty("pattern").GetString()!, c.GetProperty("path").GetString()!, c.GetProperty("match").GetBoolean(), c.GetProperty("why").GetString()!);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void A_pattern_reads_a_path_as_every_side_does(string pattern, string path, bool match, string why)
    {
        Assert.True(ScopePatterns.Matcher(pattern)(path) == match, $"'{pattern}' on '{path}' should be {match}: {why}");
    }

    [Fact]
    public void Any_of_several_patterns_matches_and_blank_ones_match_nothing()
    {
        var matches = ScopePatterns.MatchAny(new[] { " ", "src/Core/**", "tests/Core.Tests" });
        Assert.True(matches("src/Core/A.cs"));
        Assert.True(matches("tests/Core.Tests/ATests.cs"));
        Assert.False(matches("src/Ui/A.cs"));
        Assert.False(ScopePatterns.MatchAny(new[] { "", "  " })("src/Core/A.cs"));
    }
}
