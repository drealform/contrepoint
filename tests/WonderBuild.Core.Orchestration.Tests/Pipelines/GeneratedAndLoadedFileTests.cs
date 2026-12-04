using WonderBuild.Core.Ipc;
using WonderBuild.Core.Orchestration.Pipelines.Stages;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

public sealed class GeneratedAndLoadedFileTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "wb-gen-root");

    [Fact]
    public void AlreadyLoadedNote_NamesTheFilesWorkspaceRelative()
    {
        var map = new WorkspaceSymbolMapPayload(Array.Empty<FileSymbolOutline>(), Root);

        string note = PlanningStage.AlreadyLoadedNote(TestPrompts.Catalog, new[] { Path.Combine(Root, "src", "ipc", "types.generated.ts") }, map);

        Assert.Contains("src/ipc/types.generated.ts", note);
        Assert.DoesNotContain(Root.Replace('\\', '/'), note.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }
}
