using System;
using System.IO;
using WonderBuild.Core;
using Xunit;

namespace WonderBuild.Core.Tests;

public sealed class BuildInfoTests
{
    [Fact]
    public void GetBuildTimestamp_UsesTheAppAssemblyFile_WhenTheHostSetsIt()
    {
        // The Godot Brain run from source: its assembly has no Location and the process is the Godot editor.
        string file = Path.Combine(Path.GetTempPath(), $"wb-buildinfo-{Guid.NewGuid():N}.dll");
        File.WriteAllText(file, string.Empty);
        var builtAt = new DateTime(2026, 11, 20, 16, 6, 27, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, builtAt);
        try
        {
            BuildInfo.AppAssemblyFile = file;

            // The file's time in UTC, labelled: a Debug build's fallback reads like a Release build's stamp.
            Assert.Equal("2026-11-20 16:06:27 UTC", BuildInfo.GetBuildTimestamp());
        }
        finally
        {
            BuildInfo.AppAssemblyFile = null;
            File.Delete(file);
        }
    }
}
