using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class HydrationPathMatchTests
{
    [Theory]
    [InlineData("src/a/index.ts", @"C:\ws\src\a\index.ts", true)]
    [InlineData("SRC/A/Index.ts", "C:/ws/src/a/index.ts", true)]
    [InlineData("index.ts", @"C:\ws\src\a\index.ts", false)]
    [InlineData("a/index.ts", @"C:\ws\src\data\index.ts", false)]
    [InlineData("./.github/workflows/ci.yml", @"C:\ws\.github\workflows\ci.yml", true)]
    [InlineData("github/workflows/ci.yml", @"C:\ws\.github\workflows\ci.yml", false)]
    public void IsSameFile_MatchesWholePathSegmentsOnly(string required, string active, bool expected)
    {
        Assert.Equal(expected, WorkspaceHydrationPhase.IsSameFile(required, active));
    }
}
