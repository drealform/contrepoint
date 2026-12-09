using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

/// <summary>
/// <see cref="ArchDiskChanges"/> against a real folder: the check rests on how the file system stamps files and
/// folders, so it is proven there and not against a table of times.
/// </summary>
public sealed class ArchDiskChangesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"WB_ArchDisk_{Guid.NewGuid():N}");

    public ArchDiskChangesTests()
    {
        Write("src/Core/Engine.cs");
        Write("src/Contracts/IDto.cs");
        AgeEverything();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), "class C { }");
    }

    /// <summary>Every file and folder was last written an hour ago, as after a quiet hour.</summary>
    private void AgeEverything()
    {
        DateTime old = DateTime.UtcNow.AddHours(-1);
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, old);
        foreach (string folder in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)) Directory.SetLastWriteTimeUtc(folder, old);
        Directory.SetLastWriteTimeUtc(_root, old);
    }

    /// <summary>Whether the disk moved on since a map of the two files read just now.</summary>
    private bool AnySince(IReadOnlyCollection<string>? files = null) => ArchDiskChanges.AnySince(
        new WorkspaceSymbolMapPayload(
            new[]
            {
                new FileSymbolOutline("src/Core/Engine.cs", Array.Empty<OutlineSymbol>()),
                new FileSymbolOutline("src/Contracts/IDto.cs", Array.Empty<OutlineSymbol>())
            },
            WorkspaceRoot: _root),
        files,
        DateTime.UtcNow,
        ArchDiskChanges.LastWriteOnDisk);

    [Fact]
    public void Nothing_written_since_the_map_was_read_is_no_change()
    {
        Assert.False(AnySince());
        Assert.False(AnySince(new[] { "src/Core/Engine.cs" }));
    }

    [Fact]
    public void A_file_written_since_is_a_change_for_the_map_and_for_that_file_only()
    {
        File.WriteAllText(Full("src/Core/Engine.cs"), "class C { void M() { } }");

        Assert.True(AnySince());
        Assert.True(AnySince(new[] { "src/Core/Engine.cs" }));
        Assert.False(AnySince(new[] { "src/Contracts/IDto.cs" }));
    }

    [Fact]
    public void A_file_added_next_to_a_listed_one_is_a_change_for_the_map()
    {
        Write("src/Core/New.cs");

        Assert.True(AnySince());
        Assert.False(AnySince(new[] { "src/Core/Engine.cs" }));
    }

    [Fact]
    public void A_file_added_in_a_new_folder_under_a_folder_with_no_listed_file_is_a_change_for_the_map()
    {
        // "src" holds only folders; the new folder moves its time.
        Write("src/Tools/Tool.cs");

        Assert.True(AnySince());
    }

    [Fact]
    public void A_listed_file_that_is_gone_is_a_change()
    {
        File.Delete(Full("src/Contracts/IDto.cs"));
        AgeEverything();

        Assert.True(AnySince());
        Assert.True(AnySince(new[] { "src/Contracts/IDto.cs" }));
    }

    [Fact]
    public void The_latest_write_after_the_read_is_found_and_a_missing_file_is_not_a_write()
    {
        var map = new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(), WorkspaceRoot: _root);
        var files = new[] { "src/Core/Engine.cs", "src/Contracts/IDto.cs", "src/Gone.cs" };
        DateTime readAt = DateTime.UtcNow.AddMinutes(-1);

        Assert.Null(ArchDiskChanges.LatestWriteAfter(map, files, readAt, ArchDiskChanges.LastWriteOnDisk));

        File.WriteAllText(Full("src/Core/Engine.cs"), "class C { void M() { } }");
        DateTime? latest = ArchDiskChanges.LatestWriteAfter(map, files, readAt, ArchDiskChanges.LastWriteOnDisk);

        Assert.Equal(File.GetLastWriteTimeUtc(Full("src/Core/Engine.cs")), latest);
    }

    [Fact]
    public void A_map_without_a_root_is_always_a_change()
    {
        var rootless = new WorkspaceSymbolMapPayload(new[] { new FileSymbolOutline("src/Core/Engine.cs", Array.Empty<OutlineSymbol>()) });

        Assert.True(ArchDiskChanges.AnySince(rootless, null, DateTime.UtcNow, ArchDiskChanges.LastWriteOnDisk));
    }
}
