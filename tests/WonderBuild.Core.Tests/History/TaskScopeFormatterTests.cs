using WonderBuild.Core.History;

namespace WonderBuild.Core.Tests.History;

public sealed class TaskScopeFormatterTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(new string[0], TaskScopeFormatter.WholeWorkspace)]
    [InlineData(new[] { "Core", "WPF+XAML" }, "Core, WPF+XAML")]
    public void DescribeNames_DistinguishesLegacyWholeWorkspaceAndNamedScopes(string[]? names, string? expected)
    {
        Assert.Equal(expected, TaskScopeFormatter.DescribeNames(names));
    }

    [Fact]
    public void Describe_ListsScopeNamesAndFolderPatterns()
    {
        string text = TaskScopeFormatter.Describe(new[] { "Core" }, new[] { "src/WonderBuild.Core/**" });

        Assert.StartsWith("Core", text);
        Assert.Contains("src/WonderBuild.Core/**", text);
    }
}
