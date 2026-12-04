using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchFileGridLayoutTests
{
    private static ArchStructuralFileVertex File(string path) => new()
    {
        NodeId = $"file:{path}",
        RelativeFilePath = path,
        FileName = System.IO.Path.GetFileName(path)
    };

    [Fact]
    public void Many_files_go_into_a_grid_by_folder_with_a_heading_each_and_the_project_folder_first()
    {
        var graph = new StagingGraph();
        var paths = new List<string> { "src/Hands/extension.ts", "src/Hands/package.ts" };
        paths.AddRange(Enumerable.Range(1, 9).Select(i => $"src/Hands/core/file{i:00}.ts"));
        paths.AddRange(Enumerable.Range(1, 5).Select(i => $"src/Hands/test/spec{i}.ts"));
        foreach (var p in paths) graph.AddVertex(File(p));

        ArchFileGridLayout.Arrange(graph, "src/Hands");

        var headings = graph.Vertices.OfType<ArchFolderLabelVertex>().ToList();
        Assert.Equal(new[] { "./ · 2 files", "core/ · 9 files", "test/ · 5 files" }, headings.Select(h => h.Label));
        Assert.All(graph.Vertices.OfType<IArchPositionedVertex>(), v => Assert.True(v.SavedX.HasValue && v.SavedY.HasValue));

        // A block's files sit under its heading, in rows by name, and no two cards share a place.
        var core = headings[1];
        var coreFiles = graph.Vertices.OfType<ArchStructuralFileVertex>().Where(f => f.RelativeFilePath.Contains("/core/")).OrderBy(f => f.FileName).ToList();
        Assert.All(coreFiles, f => Assert.True(f.SavedY > core.SavedY && f.SavedX >= core.SavedX));
        Assert.Equal(coreFiles[0].SavedY, coreFiles[1].SavedY);
        var places = graph.Vertices.OfType<IArchPositionedVertex>().Select(v => (v.SavedX, v.SavedY)).ToList();
        Assert.Equal(places.Count, places.Distinct().Count());
    }

    [Fact]
    public void A_few_files_keep_the_layered_layout()
    {
        var graph = new StagingGraph();
        foreach (var i in Enumerable.Range(1, ArchFileGridLayout.GridThreshold)) graph.AddVertex(File($"src/A/f{i}.cs"));

        ArchFileGridLayout.Arrange(graph, "src/A");

        Assert.Empty(graph.Vertices.OfType<ArchFolderLabelVertex>());
        Assert.All(graph.Vertices.OfType<ArchStructuralFileVertex>(), f => Assert.Null(f.SavedX));
    }
}
