using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Architecture.Graph;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class ArchFileGridLayoutTests
{
    private static ArchStructuralFileVertex File(string path) => new()
    {
        NodeId = $"file:{path}",
        RelativeFilePath = path,
        FileName = System.IO.Path.GetFileName(path),
        CardMetaText = "1 type"
    };

    private static StagingEdge Link(ArchStructuralFileVertex from, ArchStructuralFileVertex to, int weight = 1) =>
        new(from, to, "#888888") { Kind = StagingEdgeKind.Dependency, Weight = weight };

    [Fact]
    public void Unlinked_files_go_into_a_grid_by_folder_with_a_heading_each_and_the_project_folder_first()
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
    public void Connected_files_lay_out_left_to_right_and_unlinked_files_sit_below_them()
    {
        var graph = new StagingGraph();
        var client = File("src/Llm/Providers/GeminiClient.cs");
        var factory = File("src/Llm/LlmServiceFactory.cs");
        var models = File("src/Llm/LlmModels.cs");
        var isolatedA = File("src/Llm/JsonUtilities.cs");
        var isolatedB = File("src/Llm/PromptCacheMarkers.cs");
        foreach (var f in new[] { client, factory, models, isolatedA, isolatedB }) graph.AddVertex(f);
        graph.AddEdge(Link(factory, client));
        graph.AddEdge(Link(factory, models));
        graph.AddEdge(Link(client, models));

        Assert.False(ArchFileGridLayout.ShouldUseFolderGrid(graph));
        ArchFileGridLayout.Arrange(graph, "src/Llm");

        // Connected files run left to right along their references, and carry their folder in CardMetaText.
        Assert.True(factory.SavedX < client.SavedX);
        Assert.True(client.SavedX < models.SavedX);
        Assert.Equal("Providers · 1 type", client.CardMetaText);
        Assert.Equal("1 type", factory.CardMetaText);

        // Unlinked files sit in their own shelf strictly below the connected graph, never over edges.
        var heading = Assert.Single(graph.Vertices.OfType<ArchFolderLabelVertex>());
        Assert.Equal($"{ArchFileGridLayout.UnlinkedHeading} · 2 files", heading.Label);
        double connectedBottom = new[] { factory, client, models }.Max(f => f.SavedY!.Value + ArchFileGridLayout.CardSize(f).H);
        Assert.True(heading.SavedY > connectedBottom);
        Assert.True(isolatedA.SavedY > heading.SavedY);
        Assert.True(isolatedB.SavedY > heading.SavedY);
    }

    [Fact]
    public void Unlinked_files_across_multiple_folders_group_under_folder_headings_without_repeating_folder_on_cards()
    {
        var graph = new StagingGraph();
        var a = File("src/Llm/A.cs");
        var b = File("src/Llm/B.cs");
        var u1 = File("src/Llm/Logging/LogA.cs");
        var u2 = File("src/Llm/Schemas/SchemaA.cs");
        foreach (var f in new[] { a, b, u1, u2 }) graph.AddVertex(f);
        graph.AddEdge(Link(a, b));

        ArchFileGridLayout.Arrange(graph, "src/Llm", ArchFileGridLayout.StepUnlinkedHeading);

        var headings = graph.Vertices.OfType<ArchFolderLabelVertex>().ToList();
        Assert.Equal(new[] { $"{ArchFileGridLayout.StepUnlinkedHeading} · 2 files", "Logging/ · 1 file", "Schemas/ · 1 file" },
            headings.Select(h => h.Label));
        Assert.Equal("1 type", u1.CardMetaText);
        Assert.Equal("1 type", u2.CardMetaText);
    }

    [Fact]
    public void Large_connected_projects_switch_to_dependency_ordered_folder_grid_with_hover_only_links()
    {
        var graph = new StagingGraph();
        // 22 callers in Api/ reference 22 callees in Core/ (44 connected files > LayeredLimit), plus 2 unlinked files.
        var api = Enumerable.Range(1, 22).Select(i => File($"src/App/Api/Endpoint{i:00}.cs")).ToList();
        var core = Enumerable.Range(1, 22).Select(i => File($"src/App/Core/Service{i:00}.cs")).ToList();
        var unlinked = new[] { File("src/App/Misc/Orphan1.cs"), File("src/App/Misc/Orphan2.cs") };
        foreach (var f in api.Concat(core).Concat(unlinked)) graph.AddVertex(f);
        for (int i = 0; i < 22; i++) graph.AddEdge(Link(api[i], core[i]));

        Assert.True(ArchFileGridLayout.ShouldUseFolderGrid(graph));
        ArchBusyLinks.Apply(graph, enabled: true, hideAll: true);
        ArchFileGridLayout.Arrange(graph, "src/App");

        // Every dependency link waits for hover/select, and every connected file shows a badge.
        Assert.All(graph.Edges.OfType<StagingEdge>(), e =>
        {
            Assert.True(e.IsCollapsible);
            Assert.True(e.IsHidden);
        });
        Assert.All(api, f => Assert.Equal("→1", f.HiddenLinksText));
        Assert.All(core, f => Assert.Equal("←1", f.HiddenLinksText));
        Assert.All(unlinked, f => Assert.Null(f.HiddenLinksText));

        // Caller folder (Api/) comes before callee folder (Core/), and unlinked files sit below both.
        var headings = graph.Vertices.OfType<ArchFolderLabelVertex>().ToList();
        Assert.Equal(new[] { "Api/ · 22 files", "Core/ · 22 files", $"{ArchFileGridLayout.UnlinkedHeading} · 2 files" },
            headings.Select(h => h.Label));
        // Folder-grid cards do not repeat the folder name already shown in their heading.
        Assert.All(api.Concat(core), f => Assert.Equal("1 type", f.CardMetaText));
        double connectedBottom = api.Concat(core).Max(f => f.SavedY!.Value + ArchFileGridLayout.CardSize(f).H);
        Assert.True(headings[2].SavedY > connectedBottom);
        Assert.All(unlinked, f => Assert.True(f.SavedY > headings[2].SavedY));
    }

    [Fact]
    public void Badges_beside_the_title_account_for_extra_wrapping_height()
    {
        var plain = File("src/Llm/PromptCacheLedger.cs"); // 20 chars: fits 1 line without badges
        var badged = File("src/Llm/PromptCacheLedger.cs");
        badged.HiddenLinksText = "←3 →2";

        Assert.True(ArchFileGridLayout.CardSize(badged).H > ArchFileGridLayout.CardSize(plain).H);
    }

    [Fact]
    public void Long_filenames_get_extra_row_height_so_cards_in_a_column_do_not_overlap()
    {
        // 4 files in one folder (ColumnsFor(4) == 3) puts f4 directly under f1.
        var graph = new StagingGraph();
        var f1 = File("src/Llm/A_ExtensionAiChatClientAdapter.cs");
        var f2 = File("src/Llm/B.cs");
        var f3 = File("src/Llm/C.cs");
        var f4 = File("src/Llm/D_UnreadableKeyClient.cs");
        foreach (var f in new[] { f1, f2, f3, f4 }) graph.AddVertex(f);

        ArchFileGridLayout.Arrange(graph, "src/Llm");

        Assert.Equal(f1.SavedX, f4.SavedX);
        double needed = ArchFileGridLayout.CardSize(f1).H + ArchFileGridLayout.RowGap;
        Assert.True(f4.SavedY!.Value - f1.SavedY!.Value >= needed - 0.1);
    }

    [Fact]
    public void Two_way_file_links_merge_without_a_refs_pill_and_count_both_ways_when_hidden()
    {
        var graph = new StagingGraph();
        var a = File("src/Llm/A.cs");
        var b = File("src/Llm/B.cs");
        graph.AddVertex(a);
        graph.AddVertex(b);
        graph.AddEdge(new StagingEdge(a, b, "#888888") { Kind = StagingEdgeKind.Dependency, Weight = 2, Reason = "TypeB" });
        graph.AddEdge(new StagingEdge(b, a, "#888888") { Kind = StagingEdgeKind.Dependency, Weight = 1, Reason = "TypeA" });

        ArchTwoWayLinks.Merge(graph);
        var merged = Assert.Single(graph.Edges.OfType<StagingEdge>());
        Assert.True(merged.IsTwoWay);
        Assert.Equal(string.Empty, merged.ConditionLabel);

        ArchBusyLinks.Apply(graph, enabled: true, hideAll: true);
        Assert.Equal("←1 →1", a.HiddenLinksText);
        Assert.Equal("←1 →1", b.HiddenLinksText);
    }
}
