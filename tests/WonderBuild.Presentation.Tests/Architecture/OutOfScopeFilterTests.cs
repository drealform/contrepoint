using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Architecture;

/// <summary>Which staged files count as outside the scope the user set (marking only, never blocking).</summary>
public sealed class OutOfScopeFilterTests
{
    private static WorkspaceArchitectureRecord Record() =>
        new("ws", null, new[]
        {
            new ArchSubsystemNode("sub:core", "Core", "s", new[] { "src/Core/**" }, "src/Core"),
            new ArchSubsystemNode("sub:ui", "Ui", "s", new[] { "src/Ui/**" }, "src/Ui")
        }, Array.Empty<ArchSubsystemEdge>());

    [Fact]
    public void A_folder_scope_flags_files_outside_it_except_attachments()
    {
        // "src/Ui/Open.cs" is how EditorFileAttachment names the editor's open file once the user attaches it.
        var outside = OutOfScopeFilter.Create(
            new[] { "src/Core/**" }, archSelection: null, "C:/Repo", attachedFileNames: new[] { "Notes.md", "src/Ui/Open.cs" })!;

        Assert.False(outside("src/Core/Engine.cs"));
        Assert.False(outside("C:/Repo/src/Core/Engine.cs"));  // absolute paths are made relative first
        Assert.True(outside("src/Ui/Main.cs"));
        Assert.False(outside("src/Ui/Open.cs"));              // an attached file is the user's choice
        Assert.False(outside("docs/Notes.md"));
        // Never judged when it cannot be made relative. Only Windows has drive letters; elsewhere "D:/…" is a relative path.
        if (OperatingSystem.IsWindows()) Assert.False(outside("D:/Elsewhere/X.cs"));
    }

    [Fact]
    public void Pinned_subsystems_add_their_folders_and_no_scope_means_no_filter()
    {
        var pinned = new ArchScopeSelection(Record(), new[] { "sub:core" }, ArchNodeScopeMode.Seeded);
        var outside = OutOfScopeFilter.Create(null, pinned, null, null)!;

        Assert.False(outside("src/Core/Engine.cs"));
        Assert.True(outside("src/Ui/Main.cs"));
        Assert.Null(OutOfScopeFilter.Create(null, null, "C:/Repo", null));
        Assert.Null(OutOfScopeFilter.Create(Array.Empty<string>(), new ArchScopeSelection(Record(), Array.Empty<string>(), ArchNodeScopeMode.Seeded), null, null));
    }
}
