using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed partial class ArchTabViewModelTests
{
    [Fact]
    public async Task A_mapped_subsystem_shows_its_coverage_and_the_mapped_files_no_step_covers()
    {
        // Mapped over Engine, Models and Wiring; the one step anchors Engine; Helper is new since mapping. Each has a
        // method, so none is plumbing (a file with no behavior is counted, not listed).
        var map = new WorkspaceSymbolMapPayload(new[] { "Engine", "Models", "Wiring", "Extra/Helper" }
            .Select(n => new FileSymbolOutline($"src/Core/{n}.cs", new[] { new OutlineSymbol(n.Split('/')[^1], "class", 1, 10, new[] { new OutlineSymbol("Do()", "method", 2, 5) }) }))
            .ToList());
        var (repo, coreId) = await SeedAsync(map, (record, core) => WithLevel1(record, core, new ArchLevel1Graph(
            core,
            new[] { new ArchStepNode("step:run", core, "Run", "Runs.", Anchors: new[] { new ArchAnchor("src/Core/Engine.cs", string.Empty, "file", string.Empty) }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Engine.cs", "src/Core/Models.cs", "src/Core/Wiring.cs" })));
        var harness = CreateHarness(enableArchDag: true, repo: repo);
        using var vm = harness.ViewModel;
        await vm.RefreshWithSymbolMapAsync(map);

        vm.SelectNode(coreId);

        Assert.Contains(vm.Inspector.Details, d => d == "Flow: 1 step · anchor 1 of 4 files");
        // One Coverage section, collapsed behind its summary; its files grouped by what to do about them.
        var coverage = Assert.Single(vm.Inspector.Sections, s => s.Title == ArchInspectorBuilder.CoverageSectionTitle);
        Assert.True(coverage.IsCollapsible);
        Assert.Equal("1 new · 2 not covered", coverage.Note);
        Assert.StartsWith("Steps anchor 1 of 4 files.", coverage.NoteToolTip);
        Assert.Equal(new[] { "Helper.cs" }, CoverageGroup(vm.Inspector, ArchInspectorBuilder.NewFilesGroup).Select(l => l.Label));
        Assert.Equal(new[] { "Models.cs", "Wiring.cs" }, CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup).Select(l => l.Label));
        // A file in the project's own folder needs no second line; one in a subfolder names only the subfolder.
        Assert.Null(CoverageGroup(vm.Inspector, ArchInspectorBuilder.OtherFilesGroup)[0].Detail);
        Assert.Equal("Extra", CoverageGroup(vm.Inspector, ArchInspectorBuilder.NewFilesGroup)[0].Detail);
    }

    /// <summary>The rows of one group of the inspector's Coverage section (from its heading to the next).</summary>
    private static IReadOnlyList<ArchInspectorLink> CoverageGroup(ArchInspectorModel inspector, string group)
    {
        var rows = new List<ArchInspectorLink>();
        string? current = null;
        foreach (var link in inspector.Sections.Single(s => s.Title == ArchInspectorBuilder.CoverageSectionTitle).Links)
        {
            current = link.GroupHeading ?? current;
            if (current == group) rows.Add(link);
        }
        return rows;
    }

    [Theory]
    [InlineData("src/Core/Engine.cs", "src/Core", null)]
    [InlineData("src/Core/Llm/Prompt.cs", "src/Core", "Llm")]
    [InlineData("src/Other/X.cs", "src/Core", "src/Other")]
    [InlineData("src/Core/X.cs", ".", "src/Core")]
    [InlineData("Root.cs", ".", null)]
    public void A_coverage_row_names_only_the_folder_within_the_project(string file, string root, string? expected) =>
        Assert.Equal(expected, ArchInspectorBuilder.FolderWithin(file, root));
}
