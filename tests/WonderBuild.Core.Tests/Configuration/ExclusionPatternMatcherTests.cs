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

    [Theory]
    [InlineData("c:/dev/app/MyApp.js", false)]                     // **/app.js names the whole file
    [InlineData("c:/dev/app/myvendor.js", false)]                  // **/vendor*.js starts the file name
    [InlineData("c:/dev/app/AssemblyInfo.cs.txt", false)]
    [InlineData("vendor-bundle.js", true)]                         // a leading **/ also matches no folder
    [InlineData("app.js", true)]
    public void IsExcluded_WithDefaultPatterns_MatchesWholeFileNamesOnly(string path, bool expected)
    {
        Assert.Equal(expected, ExclusionPatternMatcher.IsExcluded(path, WorkspaceExclusionDefaults.DefaultPatterns));
    }

    [Theory]
    [InlineData("app.js", "c:/dev/src/app.js", true)]
    [InlineData("app.js", "app.js", true)]
    [InlineData("app.js", "c:/dev/src/MyApp.js", false)]
    [InlineData("app.js", "c:/dev/src/webapp.js", false)]
    [InlineData("src/app.js", "c:/dev/src/app.js", true)]
    [InlineData("src/app.js", "c:/dev/mysrc/app.js", false)]
    [InlineData(".g.cs", "c:/dev/src/Model.g.cs", true)]           // a leading '.' is a suffix
    [InlineData("*.min.js", "c:/dev/wwwroot/site.min.js", true)]   // a leading '*' matches the file name in any folder
    [InlineData("*.min.js", "c:/dev/wwwroot/site.js", false)]
    [InlineData("*bundle*.js", "c:/dev/wwwroot/vendor-bundle.js", true)]
    public void IsExcluded_WithABareUserPattern_MatchesOnlyAtAPathBoundaryUnlessItIsASuffix(string pattern, string path, bool expected)
    {
        Assert.Equal(expected, ExclusionPatternMatcher.IsExcluded(path, new[] { pattern }));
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
