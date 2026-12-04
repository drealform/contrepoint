using System;
using System.IO;
using System.Linq;

namespace WonderBuild.Presentation.Staging.Services;

/// <summary>
/// Which folders a search for a file by name skips: dependency stores, tool state and build output, which hold copies or
/// generated files rather than the source a plan means. A "bin" folder is skipped only when it is .NET build output, since
/// elsewhere (Node, Ruby, scripts) "bin" holds real source.
/// </summary>
public static class ScanFolderRules
{
    private static readonly string[] AlwaysSkipped = { "node_modules", ".git", ".vs", ".idea", "obj" };

    private static readonly string[] ProjectFilePatterns = { "*.csproj", "*.fsproj", "*.vbproj", "*.vcxproj", "*.sln", "*.slnx" };

    private static readonly string[] BuildConfigurationFolders = { "Debug", "Release" };

    public static bool ShouldSkip(DirectoryInfo directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        if (AlwaysSkipped.Contains(directory.Name, StringComparer.OrdinalIgnoreCase)) return true;
        return string.Equals(directory.Name, "bin", StringComparison.OrdinalIgnoreCase) && IsBuildOutput(directory);
    }

    /// <summary>A "bin" folder beside a project file, or one holding Debug/Release configuration folders.</summary>
    private static bool IsBuildOutput(DirectoryInfo bin)
    {
        try
        {
            if (bin.Parent is { } parent && ProjectFilePatterns.Any(pattern => parent.EnumerateFiles(pattern).Any())) return true;
            return BuildConfigurationFolders.Any(name => Directory.Exists(Path.Combine(bin.FullName, name)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
