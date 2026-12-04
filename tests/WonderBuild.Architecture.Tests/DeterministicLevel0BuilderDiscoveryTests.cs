using System.Diagnostics;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;

namespace WonderBuild.Architecture.Tests;

/// <summary>Project-root discovery: each folder's marker probe runs once per build, and large workspaces stay fast.</summary>
public sealed class DeterministicLevel0BuilderDiscoveryTests
{
    /// <summary>Counts probes; answers from a fixed set of marker folders, or delegates to a real probe.</summary>
    private sealed class CountingProbe : DeterministicLevel0Builder.IProjectMarkerProbe
    {
        private readonly HashSet<string>? _markerDirs;
        private readonly DeterministicLevel0Builder.IProjectMarkerProbe? _inner;

        public CountingProbe(IEnumerable<string> markerDirs) =>
            _markerDirs = new HashSet<string>(markerDirs.Select(Normalize), StringComparer.OrdinalIgnoreCase);

        public CountingProbe(DeterministicLevel0Builder.IProjectMarkerProbe inner) => _inner = inner;

        public Dictionary<string, int> MarkerProbes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ExistsProbes { get; private set; }

        public bool DirectoryExists(string fullPath)
        {
            ExistsProbes++;
            return _inner?.DirectoryExists(fullPath) ?? true;
        }

        public bool HasProjectMarker(string fullDirectory)
        {
            MarkerProbes[fullDirectory] = MarkerProbes.GetValueOrDefault(fullDirectory) + 1;
            return _inner?.HasProjectMarker(fullDirectory) ?? _markerDirs!.Contains(Normalize(fullDirectory));
        }

        private static string Normalize(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
    }

    private static OutlineSymbol Class(string name, params string[] methods) =>
        new(name, "class", 1, 80, methods.Select((m, i) => new OutlineSymbol(m, "method", 10 + i * 10, 18 + i * 10)).ToList());

    [Fact]
    public void FakeTree_EachFolderIsProbedOnce_AndRootsResolveToTheNearestMarker()
    {
        string root = Path.Combine(Path.GetTempPath(), $"WB_FakeTree_{Guid.NewGuid():N}");
        var probe = new CountingProbe(new[]
        {
            Path.Combine(root, "src", "App"),
            Path.Combine(root, "src", "App", "Plugins"),
            Path.Combine(root, "src", "Lib")
        });

        var outlines = new List<FileSymbolOutline>();
        for (int i = 0; i < 20; i++)
        {
            outlines.Add(new FileSymbolOutline($"src/App/Ui/Views/Deep/V{i}.cs", new[] { Class($"View{i}") }));
            outlines.Add(new FileSymbolOutline($"src/App/Ui/Models/M{i}.cs", new[] { Class($"Model{i}") }));
            outlines.Add(new FileSymbolOutline($"src/App/Plugins/Pack/P{i}.cs", new[] { Class($"Plugin{i}") }));
            outlines.Add(new FileSymbolOutline($"src/Lib/L{i}.cs", new[] { Class($"Lib{i}") }));
            outlines.Add(new FileSymbolOutline($"tools/scripts/T{i}.cs", new[] { Class($"Tool{i}") }));
        }
        outlines.Add(new FileSymbolOutline("Program.cs", new[] { Class("Program") }));

        var record = new DeterministicLevel0Builder(null, probe).Build("ws-fake", new WorkspaceSymbolMapPayload(outlines, root));

        Assert.Equal(1, probe.ExistsProbes);
        Assert.NotEmpty(probe.MarkerProbes);
        Assert.All(probe.MarkerProbes, kvp => Assert.Equal(1, kvp.Value));
        // The walk stops at the first marker and never probes the workspace root or anything above it.
        Assert.DoesNotContain(probe.MarkerProbes.Keys, k => k.Length <= root.TrimEnd('/', '\\').Length);

        var roots = record.Subsystems.ToDictionary(s => s.RootPath, s => s.FileCount, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(40, roots["src/App"]);
        Assert.Equal(20, roots["src/App/Plugins"]);
        Assert.Equal(20, roots["src/Lib"]);
        Assert.Equal(20, roots["tools"]);
        Assert.Equal(1, roots["."]);
    }

    [Fact]
    public void SecondaryWorkspaceRoot_FilesGetTheirMarkerBasedRoot_NotTheConventionFallback()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"WB_MultiRoot_{Guid.NewGuid():N}");
        string root1 = Path.Combine(tmp, "one");
        string root2 = Path.Combine(tmp, "two");
        var probe = new CountingProbe(new[]
        {
            Path.Combine(root1, "Alpha", "Beta"),
            Path.Combine(root2, "Gamma", "Delta")
        });

        var outlines = new[]
        {
            new FileSymbolOutline(Path.Combine(root1, "Alpha", "Beta", "Deep", "A.cs").Replace('\\', '/'), new[] { Class("A") }),
            new FileSymbolOutline(Path.Combine(root2, "Gamma", "Delta", "Deep", "B.cs").Replace('\\', '/'), new[] { Class("B") })
        };

        var record = new DeterministicLevel0Builder(null, probe).Build(
            "ws-multi", new WorkspaceSymbolMapPayload(outlines, root1, new[] { root1, root2 }));

        var roots = record.Subsystems.Select(s => s.RootPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Alpha/Beta", roots);
        Assert.Contains("Gamma/Delta", roots);
        Assert.DoesNotContain("Gamma", roots);
    }

    [Fact]
    public void TemporaryTree_RealProbeEnumeratesEachFolderOnce_AndFindsMarkers()
    {
        string root = Path.Combine(Path.GetTempPath(), $"WB_DiskTree_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src", "App", "Views", "Deep"));
            Directory.CreateDirectory(Path.Combine(root, "src", "Web", "lib"));
            Directory.CreateDirectory(Path.Combine(root, "docs", "notes"));
            File.WriteAllText(Path.Combine(root, "src", "App", "App.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(root, "src", "Web", "package.json"), "{}");
            File.WriteAllText(Path.Combine(root, "Makefile"), "all:");

            var probe = new CountingProbe(DeterministicLevel0Builder.FileSystemProjectMarkerProbe.Instance);
            var outlines = new[]
            {
                new FileSymbolOutline("src/App/Views/Deep/A.cs", new[] { Class("A") }),
                new FileSymbolOutline("src/App/Views/B.cs", new[] { Class("B") }),
                new FileSymbolOutline("src/App/C.cs", new[] { Class("C") }),
                new FileSymbolOutline("src/Web/lib/index.ts", new[] { Class("Index") }),
                new FileSymbolOutline("docs/notes/N.cs", new[] { Class("Note") })
            };

            var record = new DeterministicLevel0Builder(null, probe).Build("ws-disk", new WorkspaceSymbolMapPayload(outlines, root));

            Assert.All(probe.MarkerProbes, kvp => Assert.Equal(1, kvp.Value));
            var roots = record.Subsystems.ToDictionary(s => s.RootPath, s => s.FileCount, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(3, roots["src/App"]);
            Assert.Equal(1, roots["src/Web"]);
            // No marker below the root (the root's Makefile resolves by folder convention).
            Assert.Equal(1, roots["docs"]);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void FiveThousandFilesAcrossFortyProjects_BuildsWellUnderASecond()
    {
        const int projects = 40;
        const int filesPerProject = 125;
        string root = Path.Combine(Path.GetTempPath(), $"WB_Perf_{Guid.NewGuid():N}");
        var markerDirs = Enumerable.Range(0, projects).Select(p => Path.Combine(root, "src", $"Project{p}")).ToList();

        var outlines = new List<FileSymbolOutline>(projects * filesPerProject);
        for (int p = 0; p < projects; p++)
        {
            for (int f = 0; f < filesPerProject; f++)
            {
                int target = (p + 1) % projects;
                outlines.Add(new FileSymbolOutline(
                    $"src/Project{p}/Area{f % 5}/Sub{f % 3}/File{f}.cs",
                    new[] { Class($"P{p}Type{f}", $"Run(P{target}Type{f} other)", "Stop()") }));
            }
        }
        var map = new WorkspaceSymbolMapPayload(outlines, root);

        // Warm up JIT on a small map so the measurement covers the algorithm, not first-call compilation.
        new DeterministicLevel0Builder(null, new CountingProbe(markerDirs))
            .Build("ws-warm", new WorkspaceSymbolMapPayload(outlines.Take(50).ToList(), root));

        var probe = new CountingProbe(markerDirs);
        var sw = Stopwatch.StartNew();
        var record = new DeterministicLevel0Builder(null, probe).Build("ws-perf", map);
        var membership = ArchSubsystemMembership.For(record, map);
        var divergences = ArchStalenessEvaluator.EvaluateLevel0Divergences(
            record, outlines.ToDictionary(o => o.FilePath, StringComparer.OrdinalIgnoreCase), membership);
        sw.Stop();

        Assert.Equal(projects, record.Subsystems.Count);
        Assert.Equal(projects * filesPerProject, record.Subsystems.Sum(s => s.FileCount));
        Assert.Empty(divergences);
        Assert.All(probe.MarkerProbes, kvp => Assert.Equal(1, kvp.Value));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Level 0 build took {sw.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void OneRefresh_BuildsTheMembershipOnce_ForBuilderEvaluatorCoverageAndReverseIndex()
    {
        var outlines = new[]
        {
            new FileSymbolOutline("src/App/App.cs", new[] { Class("AppHost", "Start(Engine engine)") }),
            new FileSymbolOutline("src/Lib/Engine.cs", new[] { Class("Engine", "Run()") })
        };
        var map = new WorkspaceSymbolMapPayload(outlines);
        var builder = new DeterministicLevel0Builder((rel, _) => rel.StartsWith("src/App/", StringComparison.Ordinal) ? "src/App" : "src/Lib");

        int before = ArchSubsystemMembership.BuildCountOnThisThread;
        var record = builder.Build("ws-cache", map);
        int afterBuilder = ArchSubsystemMembership.BuildCountOnThisThread;

        // The builder's own partition is reused by every map-backed consumer of the same refresh.
        var membership = ArchSubsystemMembership.For(record, map);
        new ArchScopeCoverageEvaluator().EvaluateLevel0(record, map, null, ArchCanvasFilterMode.All);
        ArchStalenessEvaluator.EvaluateLevel0Divergences(
            record, outlines.ToDictionary(o => o.FilePath, StringComparer.OrdinalIgnoreCase), membership);
        Assert.Equal(afterBuilder, ArchSubsystemMembership.BuildCountOnThisThread);
        Assert.Equal(1, afterBuilder - before);

        // The map-less reverse index builds its own once and does not evict the map-backed one.
        _ = new ReverseAnchorIndex(record);
        _ = new ReverseAnchorIndex(record);
        Assert.Same(membership, ArchSubsystemMembership.For(record, map));
        Assert.Equal(afterBuilder + 1, ArchSubsystemMembership.BuildCountOnThisThread);
    }
}
