using System.Text.RegularExpressions;
using WonderBuild.Hands.Host.Brain;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>
/// The .NET major the small WPF build needs is written in four places; Directory.Build.props decides it. The release
/// manifest still said 8 after the move to .NET 10, because nothing compared them.
/// </summary>
public sealed class RuntimeRequirementTests
{
    [Fact]
    public void EveryCopyOfTheSmallBuildRuntime_MatchesTheTargetFramework()
    {
        string root = RepositoryRoot();
        int major = TargetFrameworkMajor(File.ReadAllText(Path.Combine(root, "Directory.Build.props")));

        Assert.Equal(AppRelease.SmallBuildRuntimeMajor, major);
        Assert.Matches($@"export const SMALL_BUILD_RUNTIME_MAJOR = {major};",
            File.ReadAllText(Path.Combine(root, "WonderBuild.Hands", "src", "launcher", "appRelease.ts")));
        Assert.Matches($@"'contrepoint-wpf-win-x64-small'.*requires = 'dotnet-desktop-runtime-{major}'",
            File.ReadAllText(Path.Combine(root, "scripts", "release-manifest.ps1")));
    }

    private static int TargetFrameworkMajor(string props)
    {
        var match = Regex.Match(props, @"<ContrepointTargetFramework>net(\d+)\.\d+</ContrepointTargetFramework>");
        Assert.True(match.Success, "Directory.Build.props sets no ContrepointTargetFramework.");
        return int.Parse(match.Groups[1].Value);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Contrepoint.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException($"No Contrepoint.slnx above {AppContext.BaseDirectory}.");
    }
}
