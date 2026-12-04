using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// False Level 0 dependencies: a file a scene loads by path is not a type, and a type name a project cannot reference
/// (no ProjectReference path) is another type of that name.
/// </summary>
public sealed class ArchProjectVisibilityTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "wb-visibility")).Replace('\\', '/');

    private static string Full(string rel) => Path.GetFullPath(Path.Combine(Root, rel)).Replace('\\', '/');

    /// <summary>Project files in memory, by full path.</summary>
    private sealed class FakeProjectFiles : ArchProjectVisibility.IProjectFiles
    {
        public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

        public FakeProjectFiles With(string rel, string text)
        {
            Texts[Full(rel)] = text;
            return this;
        }

        public IReadOnlyList<string> ProjectFilesIn(string fullDirectory)
        {
            string dir = Path.GetFullPath(fullDirectory).Replace('\\', '/').TrimEnd('/');
            return Texts.Keys
                .Where(k => k.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Path.GetDirectoryName(k)!.Replace('\\', '/'), dir, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public string? ReadText(string fullPath) =>
            Texts.TryGetValue(Path.GetFullPath(fullPath).Replace('\\', '/'), out var text) ? text : null;
    }

    private sealed class AllExist : DeterministicLevel0Builder.IProjectMarkerProbe
    {
        public bool DirectoryExists(string fullPath) => true;
        public bool HasProjectMarker(string fullDirectory) => false;
    }

    private static string Project(params string[] references) =>
        "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>" +
        string.Concat(references.Select(r => $"<ProjectReference Include=\"{r}\" />")) +
        "</ItemGroup></Project>";

    private static OutlineSymbol Class(string name, params OutlineSymbol[] members) => new(name, "class", 1, 50, members);

    private static IReadOnlyList<ArchSubsystemEdge> EdgesOf(WorkspaceSymbolMapPayload map, FakeProjectFiles files)
    {
        // Each top folder under src/ is a project.
        var builder = new DeterministicLevel0Builder((rel, _) => string.Join('/', rel.Split('/').Take(2)), new AllExist(), files);
        var record = builder.Build("ws", map);
        string Root(string id) => record.Subsystems.Single(s => s.Id == id).RootPath;
        return record.SubsystemEdges.Select(e => e with { SourceId = Root(e.SourceId), TargetId = Root(e.TargetId) }).ToList();
    }

    [Theory]
    [InlineData("ref scripts: SessionBarView.tscn", "SessionBarView.tscn")]
    [InlineData("ref styles: Colors.xaml", "Colors.xaml")]
    [InlineData("ref SessionBarViewNode.cs", "SessionBarViewNode.cs")]
    [InlineData("ref views: PromptBarView", null)]
    [InlineData("ref vm: UserPrompt", null)]
    public void A_reference_hint_names_a_file_only_when_it_has_an_extension(string hint, string? expected) =>
        Assert.Equal(expected, ArchSymbolUtilities.ReferencedFileName(hint));

    [Fact]
    public void A_scene_named_after_a_type_elsewhere_is_a_file_of_its_own_project_not_that_type()
    {
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Godot/Main.tscn", new[]
            {
                new OutlineSymbol("ref scripts: SessionBarView.tscn", "reference", 1, 1),
                new OutlineSymbol("ref scripts: MainNode.cs", "reference", 1, 1)
            }),
            new FileSymbolOutline("src/Godot/Scenes/SessionBarView.tscn", new[] { new OutlineSymbol("ref scripts: SessionBarViewNode.cs", "reference", 1, 1) }),
            new FileSymbolOutline("src/Godot/Views/SessionBarViewNode.cs", new[] { Class("SessionBarViewNode") }),
            new FileSymbolOutline("src/Godot/MainNode.cs", new[] { Class("MainNode") }),
            new FileSymbolOutline("src/Wpf/SessionBarView.xaml.cs", new[] { Class("SessionBarView") })
        }, WorkspaceRoot: Root);

        // No dependency on the project declaring a type of the scene's name.
        Assert.Empty(EdgesOf(map, new FakeProjectFiles()));

        // Within the project, the scene loads the other scene and its script, each by its file.
        var graph = ArchFileReferenceGraph.From(map.Outlines.Where(o => o.FilePath.StartsWith("src/Godot/", StringComparison.Ordinal)).Select(o => (o.FilePath, o)));
        Assert.Equal(new[] { "src/Godot/MainNode.cs", "src/Godot/Scenes/SessionBarView.tscn" }, graph.TargetsOf("src/Godot/Main.tscn").Keys);
        Assert.Equal(new[] { "src/Godot/Views/SessionBarViewNode.cs" }, graph.TargetsOf("src/Godot/Scenes/SessionBarView.tscn").Keys);
    }

    private static WorkspaceSymbolMapPayload UsesView() => new(new[]
    {
        // A method of the Godot project takes a PromptBarView: a type the WPF project declares (and a framework's too).
        new FileSymbolOutline("src/Godot/Bar.cs", new[] { Class("Bar", new OutlineSymbol("Show(PromptBarView view)", "method", 2, 5)) }),
        new FileSymbolOutline("src/Wpf/PromptBarView.cs", new[] { Class("PromptBarView") }),
        new FileSymbolOutline("src/Core/Engine.cs", new[] { Class("Engine") })
    }, WorkspaceRoot: Root);

    [Fact]
    public void A_type_name_a_project_cannot_reference_draws_no_dependency()
    {
        var files = new FakeProjectFiles()
            .With("src/Godot/Godot.csproj", Project("../Core/Core.csproj"))
            .With("src/Wpf/Wpf.csproj", Project("../Core/Core.csproj"))
            .With("src/Core/Core.csproj", Project());
        Assert.Empty(EdgesOf(UsesView(), files));
    }

    [Fact]
    public void A_reference_direct_or_through_another_project_keeps_the_dependency()
    {
        // Godot → Core → Wpf: SDK projects pass references on.
        var files = new FakeProjectFiles()
            .With("src/Godot/Godot.csproj", Project("../Core/Core.csproj"))
            .With("src/Core/Core.csproj", Project("..\\Wpf\\Wpf.csproj"))
            .With("src/Wpf/Wpf.csproj", Project());
        var edge = Assert.Single(EdgesOf(UsesView(), files));
        Assert.Equal(("src/Godot", "src/Wpf"), (edge.SourceId, edge.TargetId));
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><Import Project=\"shared.props\" /></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"$(Shared)/Core.csproj\" /></ItemGroup></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Reference Include=\"Wpf\"><HintPath>../bin/Wpf.dll</HintPath></Reference></ItemGroup></Project>")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Wpf\" Version=\"1.0.0\" /></ItemGroup></Project>")]
    [InlineData("not xml")]
    public void When_the_references_are_not_fully_known_the_dependency_stays(string godotProject)
    {
        var files = new FakeProjectFiles()
            .With("src/Godot/Godot.csproj", godotProject)
            .With("src/Wpf/Wpf.csproj", Project())
            .With("src/Core/Core.csproj", Project());
        Assert.Single(EdgesOf(UsesView(), files));
    }

    [Fact]
    public void A_shared_build_file_that_adds_references_or_a_project_without_a_csproj_keeps_the_dependency()
    {
        var props = new FakeProjectFiles()
            .With("src/Godot/Godot.csproj", Project())
            .With("src/Wpf/Wpf.csproj", Project())
            .With("src/Directory.Build.props", "<Project><ItemGroup><ProjectReference Include=\"Wpf/Wpf.csproj\" /></ItemGroup></Project>");
        Assert.Single(EdgesOf(UsesView(), props));

        // A package the shared build file adds, named like the target project, references it.
        var package = new FakeProjectFiles()
            .With("src/Godot/Godot.csproj", Project())
            .With("src/Wpf/Wpf.csproj", Project())
            .With("src/Directory.Build.props", "<Project><ItemGroup><PackageReference Include=\"Wpf\" Version=\"1.0.0\" /></ItemGroup></Project>");
        Assert.Single(EdgesOf(UsesView(), package));

        // Any other shared package (an analyzer) leaves the projects' references known.
        var analyzer = new FakeProjectFiles()
            .With("src/Godot/Godot.csproj", Project())
            .With("src/Wpf/Wpf.csproj", Project())
            .With("src/Core/Core.csproj", Project())
            .With("src/Directory.Build.props", "<Project><ItemGroup><PackageReference Include=\"StyleCop.Analyzers\" Version=\"1.1.118\" /></ItemGroup></Project>");
        Assert.Empty(EdgesOf(UsesView(), analyzer));

        // The target is not a C# project (no .csproj): nothing to check against.
        var noProject = new FakeProjectFiles().With("src/Godot/Godot.csproj", Project());
        Assert.Single(EdgesOf(UsesView(), noProject));
    }
}
