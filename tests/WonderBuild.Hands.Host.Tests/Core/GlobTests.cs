using WonderBuild.Hands.Host.Core;

namespace WonderBuild.Hands.Host.Tests.Core;

/// <summary>VS Code globs matched in code (glob.test.ts in WonderBuild.Hands).</summary>
public sealed class GlobTests
{
    private static ICompiledGlob G(string pattern) => Glob.CompileGlob(pattern, ignoreCase: false);

    [Fact]
    public void MatchesTheScansIncludePatternsAtAnyDepthWithAlternatives()
    {
        var sources = G("**/*.{cs,ts,tscn}");
        Assert.True(sources.Matches("A.cs"));
        Assert.True(sources.Matches("src/Core/A.cs"));
        Assert.True(sources.Matches("scenes/Main.tscn"));
        Assert.False(sources.Matches("src/A.csproj"));
        Assert.False(sources.Matches("src/A.cs.bak"));
        Assert.True(G("**/*.csproj").Matches("src/App/App.csproj"));
    }

    [Fact]
    public void KeepsStarAndQuestionMarkWithinOneFolderAndDoubleStarAcrossAnyNumberOfThem()
    {
        Assert.True(G("src/*.cs").Matches("src/A.cs"));
        Assert.False(G("src/*.cs").Matches("src/Core/A.cs"));
        Assert.True(G("src/**/*.cs").Matches("src/A.cs"));
        Assert.True(G("src/**/*.cs").Matches("src/a/b/A.cs"));
        Assert.True(G("**/?d.ts").Matches("x/id.ts"));
        Assert.False(G("**/?d.ts").Matches("x/i/d.ts"));
    }

    [Fact]
    public void DropsAFoldersFilesWhenAnExcludeNamesTheFolderNestedAlternativesIncluded()
    {
        var exclude = G("{**/node_modules/**,**/{bin,obj}/**,**/.git}");
        Assert.True(exclude.MatchesPathOrFolder("src/App/bin/Debug/App.dll"));
        Assert.True(exclude.MatchesPathOrFolder("web/node_modules/x/index.js"));
        Assert.True(exclude.MatchesPathOrFolder(".git/config"));
        Assert.False(exclude.MatchesPathOrFolder("src/binary/A.cs"));
        Assert.True(G("**/.claude").MatchesPathOrFolder(".claude/worktrees/a/src/A.cs"));
    }

    [Fact]
    public void ReadsCharacterClassesAndTreatsRegexCharactersAsPlainText()
    {
        Assert.True(G("**/[abc].ts").Matches("src/b.ts"));
        Assert.False(G("**/[!abc].ts").Matches("src/b.ts"));
        Assert.True(G("**/a+b(1).cs").Matches("x/a+b(1).cs"));
        Assert.False(G("**/a+b(1).cs").Matches("x/aab(1).cs"));
    }

    [Fact]
    public void ReadsABracketThatIsNoClassAsPlainTextAndKeepsNegatedClassesInsideOneFolder()
    {
        Assert.True(G("**/[my-id].tsx").Matches("app/[my-id].tsx")); // y-i is no range: not a class
        Assert.True(G("**/[post-slug].ts").Matches("app/[post-slug].ts"));
        Assert.False(G("a/[!b]c").Matches("a//c"));
        Assert.True(G("a/[!b]c").Matches("a/xc"));
        Assert.True(G("x[]]y").Matches("x]y")); // a ']' first belongs to the class
        Assert.False(G("x[!]]y").Matches("x]y"));
        Assert.True(G("x[!]]y").Matches("xay"));
        Assert.True(G("a[!-z]b").Matches("aqb")); // a leading '-' is a character, not a range from '/'
        Assert.False(G("a[!-z]b").Matches("a-b"));
        Assert.True(G("a[!-.]b").Matches("axb"));
        Assert.False(G("a[!-.]b").Matches("a.b"));
    }

    [Fact]
    public void EscapesAFileNameSoItMatchesOnlyItself()
    {
        var named = G($"**/{Glob.EscapeGlob("[id].tsx")}");
        Assert.True(named.Matches("app/[id].tsx"));
        Assert.False(named.Matches("app/i.tsx"));
        Assert.True(G($"**/{Glob.EscapeGlob("a{1,2}*?.cs")}").Matches("src/a{1,2}*?.cs"));
        Assert.False(G($"**/{Glob.EscapeGlob("a{1,2}*?.cs")}").Matches("src/a1xy.cs"));
    }

    [Fact]
    public void IgnoresCaseWhenAskedAsOnWindowsAndMacOS()
    {
        Assert.True(Glob.CompileGlob("**/*.CS", ignoreCase: true).Matches("src/a.cs"));
        Assert.False(Glob.CompileGlob("**/*.CS", ignoreCase: false).Matches("src/a.cs"));
    }

    [Fact]
    public void IgnoresCaseAsAJavaScriptRegexDoesWithoutTheUnicodeFlag()
    {
        // The Kelvin sign, the long s and the dotless i upper-case to ASCII letters: a /i regex keeps them apart.
        Assert.False(Glob.CompileGlob("**/\u212A.cs", ignoreCase: true).Matches("k.cs"));
        Assert.False(Glob.CompileGlob("**/s.cs", ignoreCase: true).Matches("\u017F.cs"));
        Assert.False(Glob.CompileGlob("**/i.cs", ignoreCase: true).Matches("\u0131.cs"));
        // Final and medial sigma share their capital; ÿ's capital is outside the class's range.
        Assert.True(Glob.CompileGlob("**/\u03C3.cs", ignoreCase: true).Matches("\u03C2.cs"));
        Assert.True(Glob.CompileGlob("[\u00E0-\u00FF]", ignoreCase: true).Matches("\u0178"));
    }

    [Fact]
    public void WritesTheCoresRegularExpressionSource()
    {
        Assert.Equal(@"(?:.*/)?[^/]*\.(?:cs|ts)", Glob.GlobToRegExpSource("**/*.{cs,ts}"));
        Assert.Equal(@"a[^/\-z]b", Glob.GlobToRegExpSource("a[!-z]b"));
        Assert.Equal(@"\[my-id\]\.tsx", Glob.GlobToRegExpSource("[my-id].tsx"));
    }
}
