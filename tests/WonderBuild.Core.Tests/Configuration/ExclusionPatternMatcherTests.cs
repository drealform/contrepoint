using System.Collections.Generic;
using WonderBuild.Core.Configuration;
using Xunit;

namespace WonderBuild.Core.Tests.Configuration;

public sealed class ExclusionPatternMatcherTests
{
    [Theory]
    [InlineData("c:/dev/app/bin/debug/net8.0/app.dll", true)]      // **/dir/**
    [InlineData("c:/dev/app/wwwroot/main.min.js", true)]           // **/*.ext
    [InlineData("c:/dev/app/vendor-bundle.js", true)]              // wildcard regex
    [InlineData("c:/dev/app/app.js", true)]                        // **/file
    [InlineData("c:/dev/app/Models/User.generated.cs", false)]
    [InlineData("c:/dev/app/src/Program.cs", false)]
    public void IsExcluded_WithDefaultPatterns_MatchesExpectedFiles(string path, bool expected)
    {
        var patterns = WorkspaceExclusionDefaults.DefaultPatterns;
        bool result = ExclusionPatternMatcher.IsExcluded(path, patterns);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsExcluded_WithCustomFilePattern_MatchesSpecificFile()
    {
        var patterns = new List<string> { "src/Legacy/OldModule.cs", "temp/**" };

        Assert.True(ExclusionPatternMatcher.IsExcluded("c:/dev/src/Legacy/OldModule.cs", patterns));
        Assert.True(ExclusionPatternMatcher.IsExcluded("temp/cache.json", patterns));
        Assert.False(ExclusionPatternMatcher.IsExcluded("src/NewModule.cs", patterns));
    }
}
