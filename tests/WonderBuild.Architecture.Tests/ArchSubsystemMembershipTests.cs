using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Architecture.Runs;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchSubsystemMembershipTests
{
    private static OutlineSymbol StatefulClass(string name, params string[] methodSignatures) =>
        new(name, "class", 1, 80, methodSignatures.Select((m, i) => new OutlineSymbol(m, "method", 10 + i * 10, 18 + i * 10)).ToList());

    private static ArchSubsystemNode Sub(string id, string pattern, string root, ArchSubsystemTier tier = ArchSubsystemTier.Primary) =>
        new(id, id, id, new[] { pattern }, root, tier);

    /// <summary>Resolves project roots the way disk markers would for a repo with a root project and a nested one.</summary>
    private static string ResolveRoot(string relPath, string? _)
    {
        if (relPath.StartsWith("src/App/Plugins/", StringComparison.OrdinalIgnoreCase)) return "src/App/Plugins";
        if (relPath.StartsWith("src/App/", StringComparison.OrdinalIgnoreCase)) return "src/App";
        if (relPath.StartsWith("src/Lib/", StringComparison.OrdinalIgnoreCase)) return "src/Lib";
        if (relPath.StartsWith("tests/App.Tests/", StringComparison.OrdinalIgnoreCase)) return "tests/App.Tests";
        return ".";
    }

    [Fact]
    public void RootLevelAndNestedProjects_EachFileHasExactlyOneOwner_TheMostSpecific()
    {
        var subsystems = new[]
        {
            Sub("sub:root", "**", "."),
            Sub("sub:app", "src/App/**", "src/App"),
            Sub("sub:plugins", "src/App/Plugins/**", "src/App/Plugins"),
            Sub("sub:tests", "tests/App.Tests/**", "tests/App.Tests", ArchSubsystemTier.TestSuite)
        };
        var files = new[]
        {
            "Program.cs", "tools/Gen.cs", "src/App/App.cs", "src/App/Plugins/Plugin.cs", "src/App/Plugins/Deep/X.cs", "tests/App.Tests/AppTests.cs"
        };

        var membership = ArchSubsystemMembership.Build(subsystems, files);

        Assert.Equal("sub:root", membership.OwnerOf("Program.cs"));
        Assert.Equal("sub:root", membership.OwnerOf("tools/Gen.cs"));
        Assert.Equal("sub:app", membership.OwnerOf("src/App/App.cs"));
        Assert.Equal("sub:plugins", membership.OwnerOf("src/App/Plugins/Plugin.cs"));
        Assert.Equal("sub:plugins", membership.OwnerOf("src/App/Plugins/Deep/X.cs"));
        Assert.Equal("sub:tests", membership.OwnerOf("tests/App.Tests/AppTests.cs"));

        // A partition: the subsystems' file lists add up to the workspace, with no file listed twice.
        var all = subsystems.SelectMany(s => membership.FilesOf(s.Id)).ToList();
        Assert.Equal(files.Length, all.Count);
        Assert.Equal(files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase), all.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));

        // Unindexed paths still resolve.
        Assert.Equal("sub:app", membership.OwnerOf("src/App/New/Planned.cs"));
        Assert.Equal("sub:app", membership.OwnerOf(@"src\App\Other.cs"));
    }

    [Fact]
    public void EqualSpecificity_TieBreaksOnSubsystemId_AndGlobPatternsCompeteByLiteralPrefix()
    {
        var subsystems = new[]
        {
            Sub("sub:b", "src/Shared/**", "src/Shared"),
            Sub("sub:a", "src/Shared/**", "src/Shared"),
            Sub("sub:cs", "src/Shared/Gen/*.g.cs", "src/Shared/Gen")
        };
        var membership = ArchSubsystemMembership.Build(subsystems, new[] { "src/Shared/X.cs", "src/Shared/Gen/Y.g.cs", "src/Shared/Gen/Z.cs" });

        Assert.Equal("sub:a", membership.OwnerOf("src/Shared/X.cs"));
        Assert.Equal("sub:cs", membership.OwnerOf("src/Shared/Gen/Y.g.cs"));
        Assert.Equal("sub:a", membership.OwnerOf("src/Shared/Gen/Z.cs"));
        Assert.Empty(membership.FilesOf("sub:b"));
    }

    [Fact]
    public void Builder_WithRootAndNestedProjects_CountsMatchTheSharedMembership()
    {
        var outlines = new[]
        {
            new FileSymbolOutline("Program.cs", new[] { StatefulClass("Program", "Main()") }),
            new FileSymbolOutline("tools/Gen.cs", new[] { StatefulClass("Generator", "Run()") }),
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start()") }),
            new FileSymbolOutline("src/App/Plugins/Plugin.cs", new[] { StatefulClass("PluginHost", "Load()") }),
            new FileSymbolOutline("tests/App.Tests/AppTests.cs", new[] { StatefulClass("AppTests", "Run(AppHost h)") })
        };
        var map = new WorkspaceSymbolMapPayload(outlines);

        var record = new DeterministicLevel0Builder(ResolveRoot).Build("ws-nested", map);
        var membership = ArchSubsystemMembership.For(record, map);

        Assert.Contains(record.Subsystems, s => s.RootPath == "." && s.FolderPatterns.SequenceEqual(new[] { "**" }));
        foreach (var sub in record.Subsystems)
        {
            Assert.Equal(membership.FilesOf(sub.Id).Count, sub.FileCount);
        }
        Assert.Equal(outlines.Length, record.Subsystems.Sum(s => s.FileCount));
        Assert.Equal(2, record.Subsystems.Single(s => s.RootPath == ".").FileCount);

        // Built once per pass: the same snapshot and map give the same instance.
        Assert.Same(membership, ArchSubsystemMembership.For(record, map));
    }

    [Fact]
    public async Task RootProjectPresent_NewDependencyIsDrawn_AndAnAvoidRuleOnItStillFires()
    {
        var builder = new DeterministicLevel0Builder(ResolveRoot);
        var initial = new[]
        {
            new FileSymbolOutline("Program.cs", new[] { StatefulClass("Program", "Main()") }),
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start()") }),
            new FileSymbolOutline("src/Lib/Engine.cs", new[] { StatefulClass("Engine", "Run()") })
        };
        var baseline = builder.Build("ws-root", new WorkspaceSymbolMapPayload(initial));

        var mutatedMap = new WorkspaceSymbolMapPayload(new[]
        {
            initial[0],
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start(Engine engine)") }),
            initial[2]
        });
        var refreshed = builder.Build("ws-root", mutatedMap, existing: baseline);

        var appId = refreshed.Subsystems.Single(s => s.RootPath == "src/App").Id;
        var libId = refreshed.Subsystems.Single(s => s.RootPath == "src/Lib").Id;

        // The root project owns no App or Lib file, so the new App -> Lib reference is drawn and allowed.
        Assert.Contains(refreshed.SubsystemEdges, e => e.SourceId == appId && e.TargetId == libId);
        Assert.Empty((await new ArchStalenessEvaluator().EvaluateAsync(true, refreshed, mutatedMap)).Level0Divergences);

        var ruled = ArchForbiddenEdges.Forbid(refreshed, appId, libId);
        var div = Assert.Single((await new ArchStalenessEvaluator().EvaluateAsync(true, ruled, mutatedMap)).Level0Divergences);
        Assert.Equal(appId, div.SourceNodeId);
        Assert.Equal(libId, div.TargetNodeId);
    }

    [Fact]
    public async Task RootProjectWithMappedLevel1_HasNoPermanentUnmappedFilesDrift()
    {
        var outlines = new[]
        {
            new FileSymbolOutline("Program.cs", new[] { StatefulClass("Program", "Main()") }),
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start()") }),
            new FileSymbolOutline("src/App/Plugins/Plugin.cs", new[] { StatefulClass("PluginHost", "Load()") })
        };
        var map = new WorkspaceSymbolMapPayload(outlines);
        var record = new DeterministicLevel0Builder(ResolveRoot).Build("ws-drift", map);
        var root = record.Subsystems.Single(s => s.RootPath == ".");
        var app = record.Subsystems.Single(s => s.RootPath == "src/App");

        var withGraphs = record with
        {
            Subsystems = record.Subsystems.Select(s =>
                s.Id == root.Id ? s with { Level1Graph = new ArchLevel1Graph(s.Id, Array.Empty<ArchStepNode>(), Array.Empty<ArchStepEdge>(), MappedFiles: new[] { "Program.cs" }) } :
                s.Id == app.Id ? s with { Level1Graph = new ArchLevel1Graph(s.Id, Array.Empty<ArchStepNode>(), Array.Empty<ArchStepEdge>(), MappedFiles: new[] { "src/App/App.cs" }) } :
                s).ToList()
        };

        var report = await new ArchStalenessEvaluator().EvaluateAsync(true, withGraphs, map);

        Assert.Empty(report.SubsystemResults[root.Id].UnmappedFiles);
        Assert.Equal(ArchNodeStaleness.Clean, report.SubsystemResults[root.Id].OverallStaleness);
        Assert.Empty(report.SubsystemResults[app.Id].UnmappedFiles);
        Assert.Equal(ArchNodeStaleness.Clean, report.SubsystemResults[app.Id].OverallStaleness);
    }

    [Fact]
    public async Task BuilderAndEvaluator_AgreeOnOwnership_WithTestSuiteDeclaringADuplicateTypeName()
    {
        // "EngineFake"-style collision: the test project declares a type with the same name as Lib's.
        var outlines = new[]
        {
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start(Engine engine)") }),
            new FileSymbolOutline("src/Lib/Engine.cs", new[] { StatefulClass("Engine", "Run()") }),
            new FileSymbolOutline("tests/App.Tests/Engine.cs", new[] { StatefulClass("Engine", "Fake()") }),
            new FileSymbolOutline("tests/App.Tests/AppTests.cs", new[] { StatefulClass("AppTests", "Run(AppHost h)") })
        };
        var map = new WorkspaceSymbolMapPayload(outlines);
        var builder = new DeterministicLevel0Builder(ResolveRoot);
        var record = builder.Build("ws-tests", map);

        var tests = record.Subsystems.Single(s => s.RootPath == "tests/App.Tests");
        var appId = record.Subsystems.Single(s => s.RootPath == "src/App").Id;
        var libId = record.Subsystems.Single(s => s.RootPath == "src/Lib").Id;
        Assert.Equal(ArchSubsystemTier.TestSuite, tests.Tier);
        Assert.Equal(2, tests.FileCount);

        // Tests take no part in Level 0 topology on either side: the App -> Lib edge is drawn...
        Assert.Contains(record.SubsystemEdges, e => e.SourceId == appId && e.TargetId == libId);
        Assert.DoesNotContain(record.SubsystemEdges, e => e.SourceId == tests.Id || e.TargetId == tests.Id);

        // ...and the evaluator resolves "Engine" to the same owner: a rule on App -> Lib is the one hint.
        var ruled = ArchForbiddenEdges.Forbid(record, appId, libId);
        var div = Assert.Single((await new ArchStalenessEvaluator().EvaluateAsync(true, ruled, map)).Level0Divergences);
        Assert.Equal((appId, libId), (div.SourceNodeId, div.TargetNodeId));
    }

    [Fact]
    public async Task BuilderAndEvaluator_AgreeOnTypeOwners_WhenANestedOrUserPinnedTestSuiteRedeclaresAPrimaryType()
    {
        // "Engine" is declared by the primary Lib project, by a test project nested inside Lib (TestSuite by its
        // ".Tests" suffix), and by a harness project the user pinned as TestSuite (computed tier would be Primary).
        static string Resolve(string rel, string? _) =>
            rel.StartsWith("src/Lib/Lib.Tests/", StringComparison.OrdinalIgnoreCase) ? "src/Lib/Lib.Tests" :
            rel.StartsWith("src/Lib/", StringComparison.OrdinalIgnoreCase) ? "src/Lib" :
            rel.StartsWith("src/Harness/", StringComparison.OrdinalIgnoreCase) ? "src/Harness" :
            "src/App";

        var outlines = new[]
        {
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start(Engine engine)") }),
            new FileSymbolOutline("src/Lib/Engine.cs", new[] { StatefulClass("Engine", "Run()") }),
            new FileSymbolOutline("src/Lib/Lib.Tests/EngineDouble.cs", new[] { StatefulClass("Engine", "Fake()") }),
            new FileSymbolOutline("src/Harness/Engine.cs", new[] { StatefulClass("Engine", "Drive(AppHost host)") })
        };
        var map = new WorkspaceSymbolMapPayload(outlines);
        var builder = new DeterministicLevel0Builder(Resolve);

        var initial = builder.Build("ws-dup", map);
        var harness = initial.Subsystems.Single(s => s.RootPath == "src/Harness");
        var pinned = initial with
        {
            Subsystems = initial.Subsystems
                .Select(s => s.Id == harness.Id ? s with { Tier = ArchSubsystemTier.TestSuite, IsUserPinned = true } : s)
                .ToList()
        };
        var record = builder.Build("ws-dup", map, existing: pinned);

        var appId = record.Subsystems.Single(s => s.RootPath == "src/App").Id;
        var libId = record.Subsystems.Single(s => s.RootPath == "src/Lib").Id;
        Assert.Equal(ArchSubsystemTier.TestSuite, record.Subsystems.Single(s => s.RootPath == "src/Lib/Lib.Tests").Tier);
        Assert.Equal(ArchSubsystemTier.TestSuite, record.Subsystems.Single(s => s.RootPath == "src/Harness").Tier);

        // The builder sees one owner for "Engine" (Lib), so App -> Lib is in the baseline and no edge touches a TestSuite...
        Assert.Contains(record.SubsystemEdges, e => e.SourceId == appId && e.TargetId == libId);
        var testIds = record.Subsystems.Where(s => s.Tier == ArchSubsystemTier.TestSuite).Select(s => s.Id).ToHashSet();
        Assert.DoesNotContain(record.SubsystemEdges, e => testIds.Contains(e.SourceId) || testIds.Contains(e.TargetId));

        // ...and the evaluator agrees on the owner, with or without the builder's cached membership: a rule on App -> Lib
        // is reported as exactly that pair, never toward a TestSuite.
        var ruled = ArchForbiddenEdges.Forbid(record, appId, libId);
        var cached = Assert.Single((await new ArchStalenessEvaluator().EvaluateAsync(true, ruled, map)).Level0Divergences);
        Assert.Equal((appId, libId), (cached.SourceNodeId, cached.TargetNodeId));
        var fresh = ArchSubsystemMembership.Build(ruled.Subsystems, map);
        var outlineByRel = outlines.ToDictionary(o => o.FilePath, StringComparer.OrdinalIgnoreCase);
        var uncached = Assert.Single(ArchStalenessEvaluator.EvaluateLevel0Divergences(ruled, outlineByRel, fresh));
        Assert.Equal((appId, libId), (uncached.SourceNodeId, uncached.TargetNodeId));
    }

    [Fact]
    public void ScopeCoverage_UsesThePartition_ForRootAndNestedProjects()
    {
        var subsystems = new[]
        {
            Sub("sub:root", "**", "."),
            Sub("sub:app", "src/App/**", "src/App")
        };
        var record = new WorkspaceArchitectureRecord("ws-scope", null, subsystems, Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("Program.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/App/A.cs", Array.Empty<OutlineSymbol>()),
            new FileSymbolOutline("src/App/B.cs", Array.Empty<OutlineSymbol>())
        });
        var scopes = new[] { new WonderBuild.Core.Models.WorkspaceScopeDefinition { Name = "App", FolderPatterns = new List<string> { "src/App/**" } } };

        var result = new ArchScopeCoverageEvaluator().EvaluateLevel0(record, map, scopes, ArchCanvasFilterMode.Scope);

        Assert.Equal(ArchScopeCoverageKind.Full, result.CoverageByNodeId["sub:app"].CoverageKind);
        Assert.Equal(2, result.CoverageByNodeId["sub:app"].TotalCount);
        Assert.Equal(ArchScopeCoverageKind.OutOfScope, result.CoverageByNodeId["sub:root"].CoverageKind);
        Assert.Equal(1, result.CoverageByNodeId["sub:root"].TotalCount);
    }

    [Fact]
    public async Task BranchSwitch_AfterLevel0Refresh_StillNoticesLevel1GraphsSyncedOnTheOldBranch()
    {
        var outlines = new[]
        {
            new FileSymbolOutline("src/App/App.cs", new[] { StatefulClass("AppHost", "Start()") }),
            new FileSymbolOutline("src/Lib/Engine.cs", new[] { StatefulClass("Engine", "Run()") })
        };
        var map = new WorkspaceSymbolMapPayload(outlines);
        var builder = new DeterministicLevel0Builder(ResolveRoot);

        var onMain = builder.Build("ws-branch", map, syncedBranch: "main");
        var appId = onMain.Subsystems.Single(s => s.RootPath == "src/App").Id;
        onMain = onMain with
        {
            Subsystems = onMain.Subsystems.Select(s => s.Id == appId
                ? s with { Level1Graph = new ArchLevel1Graph(s.Id, Array.Empty<ArchStepNode>(), Array.Empty<ArchStepEdge>(), SyncedBranch: "main") }
                : s).ToList()
        };

        // The user switches to 'feature'; the tab refreshes Level 0 (re-stamping the record) before evaluating.
        var refreshed = builder.Build("ws-branch", map, existing: onMain, syncedBranch: "feature");
        Assert.Equal("feature", refreshed.SyncedBranch);

        var git = new FakeWorkspaceGit { Branch = "feature" };
        var report = await new ArchStalenessEvaluator(git).EvaluateAsync(true, refreshed, map, workspaceRoot: "C:/Fake");

        Assert.True(report.IsBranchMismatch);
        Assert.Equal(new[] { appId }, report.BranchMismatchSubsystemIds);
        Assert.True(report.SubsystemResults[appId].IsBranchMismatch);
        Assert.Equal("main", report.SubsystemResults[appId].SyncedBranch);
        Assert.Equal("1 subsystem mapped on 'main' (now 'feature') · Re-sync baseline", report.GitBaselineNotice);

        // Back on 'main' the notice clears, although the record-level stamp still says 'feature'.
        git.Branch = "main";
        var back = await new ArchStalenessEvaluator(git).EvaluateAsync(true, refreshed, map, workspaceRoot: "C:/Fake");
        Assert.False(back.IsBranchMismatch);
        Assert.Null(back.GitBaselineNotice);
    }

    [Fact]
    public void A_mapped_subsystem_kept_while_the_editor_indexes_still_owns_new_files_in_its_folder()
    {
        var existing = new WorkspaceArchitectureRecord("ws", null, new[]
        {
            new ArchSubsystemNode("sub:gen", "Generators", "s", new[] { "src/Gen/**" }, "src/Gen",
                Level1Graph: new ArchLevel1Graph("sub:gen", new[] { new ArchStepNode("step:make", "sub:gen", "Make", "m") }, Array.Empty<ArchStepEdge>()))
        }, Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("src/Core/Engine.cs", new[] { new OutlineSymbol("Engine", "class", 1, 10) })
        });

        var record = new DeterministicLevel0Builder().Build("ws", map, existing);

        Assert.Contains(record.Subsystems, s => s.Id == "sub:gen");
        Assert.Equal("sub:gen", ArchSubsystemMembership.For(record, map).OwnerOf("src/Gen/NewGenerator.cs"));
    }

    [Fact]
    public void A_file_under_a_second_workspace_root_is_read()
    {
        string first = Directory.CreateTempSubdirectory("arch-root1-").FullName;
        string second = Directory.CreateTempSubdirectory("arch-root2-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(second, "lib"));
            File.WriteAllText(Path.Combine(second, "lib", "Tool.cs"), "class Tool { }");

            string? text = ArchAnchorFactory.ReadFileTextCached(
                "lib/Tool.cs", first, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase), provider: null, new[] { first, second });

            Assert.Equal("class Tool { }", text);
        }
        finally
        {
            Directory.Delete(first, recursive: true);
            Directory.Delete(second, recursive: true);
        }
    }
}
