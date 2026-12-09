using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchUnsavedAndMultiRootStalenessTests
{
    private const string ProcessorText =
        "class Processor\n" +
        "{\n" +
        "    void StepA()\n" +
        "    {\n" +
        "        DoA();\n" +
        "    }\n" +
        "    void StepB()\n" +
        "    {\n" +
        "        DoB();\n" +
        "    }\n" +
        "}\n";

    [Fact]
    public async Task UnsavedAnchoredFile_IsEditedUnsaved_NeverDrifted_AndCountsAsEdited()
    {
        var symA = new OutlineSymbol("StepA", "method", 3, 6, Signature: "void StepA()");
        var symB = new OutlineSymbol("StepB", "method", 7, 10, Signature: "void StepB()");
        var outline = new FileSymbolOutline("C:/Fake/src/Core/Processor.cs", new[] { new OutlineSymbol("Processor", "class", 1, 11, new[] { symA, symB }) });
        var hashOutline = outline with { FilePath = "src/Core/Processor.cs" };

        var anchorA = new ArchAnchor("src/Core/Processor.cs", "Processor.StepA", "method",
            ArchSymbolUtilities.ComputeSignatureHash(hashOutline, symA, ProcessorText), 3, 6, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(ProcessorText, 3, 6), ArchSymbolUtilities.CurrentHashVersion);
        // Step B's baseline body differs from the disk text: it is Edited on disk whatever the editor holds.
        var anchorB = new ArchAnchor("src/Core/Processor.cs", "Processor.StepB", "method",
            ArchSymbolUtilities.ComputeSignatureHash(hashOutline, symB, ProcessorText), 7, 10, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(ProcessorText.Replace("DoB", "OldB"), 7, 10), ArchSymbolUtilities.CurrentHashVersion);
        // Step C's signature no longer matches: Drifted, and an unsaved buffer never lowers or raises that.
        var anchorC = new ArchAnchor("src/Core/Processor.cs", "Processor.StepA", "method",
            "stale-signature", 3, 6, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(ProcessorText, 3, 6), ArchSymbolUtilities.CurrentHashVersion);

        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "Step A", "Runs A", ArchStepKind.Step, new[] { anchorA }),
                new ArchStepNode("step:b", "sub:core", "Step B", "Runs B", ArchStepKind.Step, new[] { anchorB }),
                new ArchStepNode("step:c", "sub:core", "Step C", "Runs C", ArchStepKind.Step, new[] { anchorC })
            },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Processor.cs" },
            SyncedCommitSha: "1111111");
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(new[] { outline }, "C:/Fake");
        var evaluator = new ArchStalenessEvaluator(new FakeWorkspaceGit());

        var onDisk = await evaluator.EvaluateAsync(true, arch, map, fileTextProvider: _ => ProcessorText);
        var steps = onDisk.SubsystemResults["sub:core"].StepResults;
        Assert.Equal(ArchNodeStaleness.Clean, steps["step:a"].Staleness);
        Assert.Equal(ArchNodeStaleness.Edited, steps["step:b"].Staleness);
        Assert.Equal(ArchNodeStaleness.Drifted, steps["step:c"].Staleness);
        Assert.All(steps.Values, s => Assert.False(s.IsUnsaved));

        // The editor lists the file as an absolute path: it is normalized against the workspace roots.
        var unsaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "C:\\Fake\\src\\Core\\Processor.cs" };
        var report = await evaluator.EvaluateAsync(true, arch, map, fileTextProvider: _ => ProcessorText, unsavedFiles: unsaved);
        var sub = report.SubsystemResults["sub:core"];

        var stepA = sub.StepResults["step:a"];
        Assert.Equal(ArchNodeStaleness.Edited, stepA.Staleness);
        Assert.True(stepA.IsUnsaved);
        var anchorResult = Assert.Single(stepA.Anchors);
        Assert.True(anchorResult.IsUnsaved);
        Assert.Equal("Unsaved changes.", anchorResult.Reason);

        // Edited since the sync and open with unsaved changes: the unsaved work shows (never a quiet "Edited").
        Assert.Equal(ArchNodeStaleness.Edited, sub.StepResults["step:b"].Staleness);
        Assert.True(sub.StepResults["step:b"].IsUnsaved);
        Assert.Equal("Unsaved changes.", Assert.Single(sub.StepResults["step:b"].Anchors).Reason);
        Assert.Equal(ArchNodeStaleness.Drifted, sub.StepResults["step:c"].Staleness);
        Assert.False(sub.StepResults["step:c"].IsUnsaved);

        Assert.Equal(2, sub.EditedStepCount);
        Assert.Equal(1, sub.DriftedStepCount);
        Assert.Equal(ArchNodeStaleness.Drifted, sub.OverallStaleness);
        Assert.Empty(report.MultiRootCollisions!);
        Assert.Null(report.MultiRootNotice);
    }

    [Fact]
    public async Task A_step_with_an_older_edit_in_one_file_and_unsaved_changes_in_another_is_unsaved()
    {
        var symA = new OutlineSymbol("StepA", "method", 3, 6, Signature: "void StepA()");
        var symB = new OutlineSymbol("StepB", "method", 7, 10, Signature: "void StepB()");
        FileSymbolOutline Outline(string path) => new(path, new[] { new OutlineSymbol("Processor", "class", 1, 11, new[] { symA, symB }) });
        var hashProcessor = Outline("src/Core/Processor.cs");
        var hashOther = Outline("src/Core/Other.cs");
        // Processor.StepB was edited (and committed) since the sync; Other.StepA is clean on disk, open with unsaved changes.
        var edited = new ArchAnchor("src/Core/Processor.cs", "Processor.StepB", "method",
            ArchSymbolUtilities.ComputeSignatureHash(hashProcessor, symB, ProcessorText), 7, 10, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(ProcessorText.Replace("DoB", "OldB"), 7, 10), ArchSymbolUtilities.CurrentHashVersion);
        var unsavedAnchor = new ArchAnchor("src/Core/Other.cs", "Processor.StepA", "method",
            ArchSymbolUtilities.ComputeSignatureHash(hashOther, symA, ProcessorText), 3, 6, "1111111",
            ArchSymbolUtilities.ComputeSymbolBodyHash(ProcessorText, 3, 6), ArchSymbolUtilities.CurrentHashVersion);
        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[] { new ArchStepNode("step:both", "sub:core", "Both", "Runs both", ArchStepKind.Step, new[] { edited, unsavedAnchor }) },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Processor.cs", "src/Core/Other.cs" },
            SyncedCommitSha: "1111111");
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(new[] { Outline("C:/Fake/src/Core/Processor.cs"), Outline("C:/Fake/src/Core/Other.cs") }, "C:/Fake");
        var evaluator = new ArchStalenessEvaluator(new FakeWorkspaceGit());
        var unsaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "C:\\Fake\\src\\Core\\Other.cs" };

        var report = await evaluator.EvaluateAsync(true, arch, map, fileTextProvider: _ => ProcessorText, unsavedFiles: unsaved);

        // The unsaved work shows (and Still correct is not offered over it): never a quiet "Edited".
        var step = report.SubsystemResults["sub:core"].StepResults["step:both"];
        Assert.Equal(ArchNodeStaleness.Edited, step.Staleness);
        Assert.True(step.IsUnsaved);
    }

    [Fact]
    public async Task MultiRoot_ChangesCountOnlyForTheRootAnAnchorResolvesTo_AndCollidingPathsAreReportedNotGuessed()
    {
        string root1 = CreateTempDir("WB_ArchRoot1");
        string root2 = CreateTempDir("WB_ArchRoot2");
        try
        {
            WriteFile(root1, "src/A.cs");   // in both roots: collides
            WriteFile(root2, "src/A.cs");
            WriteFile(root1, "src/B.cs");   // root 1 only
            WriteFile(root2, "src/D.cs");   // root 2 only

            var git = new FakeWorkspaceGit();
            // Root 2 changed its own A.cs and a B.cs that root 1's anchor does not live in; its baseline SHA is foreign.
            git.ByRoot[FakeWorkspaceGit.NormalizeRoot(root2)] = new GitChangedFilesResult(new[] { "src/A.cs", "src/B.cs", "src/D.cs" }, BaseCommitUnreachable: true);
            git.ByRoot[FakeWorkspaceGit.NormalizeRoot(root1)] = new GitChangedFilesResult(new[] { "src/A.cs" });

            ArchStepNode Step(string id, string rel, string type) => new(
                id, "sub:core", id, id, ArchStepKind.Step,
                new[] { new ArchAnchor(rel, $"{type}.Run", "method", string.Empty, 0, 0, "1111111", HashVersion: ArchSymbolUtilities.CurrentHashVersion) });
            var level1 = new ArchLevel1Graph(
                "sub:core",
                new[] { Step("step:a", "src/A.cs", "A"), Step("step:b", "src/B.cs", "B"), Step("step:d", "src/D.cs", "D") },
                Array.Empty<ArchStepEdge>(),
                SyncedCommitSha: "1111111");
            var arch = new WorkspaceArchitectureRecord(
                "ws-multi", root1,
                new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/**" }, "src", Level1Graph: level1) },
                Array.Empty<ArchSubsystemEdge>());

            FileSymbolOutline Outline(string root, string rel, string type) => new(
                Path.Combine(root, rel).Replace('\\', '/'),
                new[] { new OutlineSymbol(type, "class", 1, 3, new[] { new OutlineSymbol("Run()", "method", 2, 2) }) });
            var map = new WorkspaceSymbolMapPayload(
                new[] { Outline(root1, "src/A.cs", "A"), Outline(root2, "src/A.cs", "A"), Outline(root1, "src/B.cs", "B"), Outline(root2, "src/D.cs", "D") },
                root1,
                new[] { root1, root2 });

            var report = await new ArchStalenessEvaluator(git).EvaluateAsync(true, arch, map);
            var steps = report.SubsystemResults["sub:core"].StepResults;

            // B.cs resolves to root 1, which did not change it: root 2's B.cs change does not apply.
            Assert.Equal(ArchNodeStaleness.Clean, steps["step:b"].Staleness);
            // D.cs resolves to root 2, whose own query reports it.
            Assert.Equal(ArchNodeStaleness.Edited, steps["step:d"].Staleness);
            // A.cs is in both roots: no guess, a notice instead.
            Assert.Equal(ArchNodeStaleness.Clean, steps["step:a"].Staleness);
            Assert.Equal(new[] { "src/A.cs" }, report.MultiRootCollisions);
            Assert.Equal("1 anchored path(s) exist in several workspace roots — staleness may be inaccurate", report.MultiRootNotice);
            // A secondary root's unresolvable baseline is not "history rewritten": baselines come from the primary root.
            Assert.False(report.HasUnreachableBaseCommit);
            // One query per root and baseline.
            Assert.Equal(2, git.QueriedRoots.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(git.Queries.Count, git.Queries.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            // A colliding path is not marked unsaved either.
            var unsaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "src/A.cs" };
            var withUnsaved = await new ArchStalenessEvaluator(git).EvaluateAsync(true, arch, map, unsavedFiles: unsaved);
            Assert.Equal(ArchNodeStaleness.Clean, withUnsaved.SubsystemResults["sub:core"].StepResults["step:a"].Staleness);
        }
        finally
        {
            TryDeleteDirectory(root1);
            TryDeleteDirectory(root2);
        }
    }

    [Fact]
    public async Task MultiRoot_APathInTwoRootsWithDifferentOutlines_IsJudgedByTheOutlineOfTheRootItsTextIsReadFrom()
    {
        string root1 = CreateTempDir("WB_ArchRoot1");
        string root2 = CreateTempDir("WB_ArchRoot2");
        try
        {
            // Program.cs: the same method, moved two lines down (and re-typed) in root 2.
            const string program1 = "class Program\n{\n    void Run()\n    {\n    }\n}\n";
            const string program2 = "class Program\n{\n    // one\n    // two\n    int Run(int x)\n    {\n    }\n}\n";
            // Other.cs: a different class in each root.
            const string other1 = "class Alpha\n{\n    void Go()\n    {\n    }\n}\n";
            const string other2 = "class Beta\n{\n    void Stop()\n    {\n    }\n}\n";
            WriteFile(root1, "src/Program.cs", program1);
            WriteFile(root2, "src/Program.cs", program2);
            WriteFile(root1, "src/Other.cs", other1);
            WriteFile(root2, "src/Other.cs", other2);

            var run1 = new OutlineSymbol("Run()", "method", 3, 5);
            var go1 = new OutlineSymbol("Go()", "method", 3, 5);
            FileSymbolOutline Outline(string root, string rel, OutlineSymbol type) => new(Path.Combine(root, rel).Replace('\\', '/'), new[] { type });
            var program1Outline = Outline(root1, "src/Program.cs", new OutlineSymbol("Program", "class", 1, 6, new[] { run1 }));
            var program2Outline = Outline(root2, "src/Program.cs", new OutlineSymbol("Program", "class", 1, 8, new[] { new OutlineSymbol("Run(int)", "method", 5, 7) }));
            var other1Outline = Outline(root1, "src/Other.cs", new OutlineSymbol("Alpha", "class", 1, 6, new[] { go1 }));
            var other2Outline = Outline(root2, "src/Other.cs", new OutlineSymbol("Beta", "class", 1, 6, new[] { new OutlineSymbol("Stop()", "method", 3, 5) }));

            // Both anchors were synced against root 1, the root whose file is read (the first holding it).
            var runAnchor = new ArchAnchor("src/Program.cs", "Program.Run", "method",
                ArchSymbolUtilities.ComputeSignatureHash(program1Outline, run1, program1), 3, 5, "1111111", HashVersion: ArchSymbolUtilities.CurrentHashVersion);
            var goAnchor = new ArchAnchor("src/Other.cs", "Alpha.Go", "method",
                ArchSymbolUtilities.ComputeSignatureHash(other1Outline, go1, other1), 3, 5, "1111111", HashVersion: ArchSymbolUtilities.CurrentHashVersion);
            var level1 = new ArchLevel1Graph(
                "sub:core",
                new[]
                {
                    new ArchStepNode("step:run", "sub:core", "Run", "Runs", ArchStepKind.Step, new[] { runAnchor }),
                    new ArchStepNode("step:go", "sub:core", "Go", "Goes", ArchStepKind.Step, new[] { goAnchor })
                },
                Array.Empty<ArchStepEdge>(),
                SyncedCommitSha: "1111111");
            var arch = new WorkspaceArchitectureRecord(
                "ws-multi", root1,
                new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/**" }, "src", Level1Graph: level1) },
                Array.Empty<ArchSubsystemEdge>());
            // Root 2's outlines come last.
            var map = new WorkspaceSymbolMapPayload(
                new[] { program1Outline, other1Outline, program2Outline, other2Outline },
                root1,
                new[] { root1, root2 });

            var report = await new ArchStalenessEvaluator(new FakeWorkspaceGit()).EvaluateAsync(true, arch, map);
            var steps = report.SubsystemResults["sub:core"].StepResults;

            // Root 1's text read against root 1's outline: unchanged, never Drifted or a missing symbol.
            Assert.Equal(ArchNodeStaleness.Clean, steps["step:run"].Staleness);
            Assert.Equal(ArchNodeStaleness.Clean, steps["step:go"].Staleness);
            Assert.Equal(new[] { "src/Other.cs", "src/Program.cs" }, report.MultiRootCollisions);

            // The order the outlines are listed in does not matter.
            var reversed = map with { Outlines = map.Outlines.Reverse().ToList() };
            var again = (await new ArchStalenessEvaluator(new FakeWorkspaceGit()).EvaluateAsync(true, arch, reversed)).SubsystemResults["sub:core"].StepResults;
            Assert.Equal(ArchNodeStaleness.Clean, again["step:run"].Staleness);
            Assert.Equal(ArchNodeStaleness.Clean, again["step:go"].Staleness);
        }
        finally
        {
            TryDeleteDirectory(root1);
            TryDeleteDirectory(root2);
        }
    }

    [Fact]
    public async Task SingleRoot_QueriesOnlyThePrimaryRoot_AndReportsNoCollisions()
    {
        var git = new FakeWorkspaceGit();
        git.ByRoot["C:/Fake"] = new GitChangedFilesResult(new[] { "src/A.cs" });

        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:a", "sub:core", "A", "A", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/A.cs", "A.Run", "method", string.Empty, 0, 0, "1111111", HashVersion: ArchSymbolUtilities.CurrentHashVersion) })
            },
            Array.Empty<ArchStepEdge>(),
            SyncedCommitSha: "1111111");
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/**" }, "src", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        var map = new WorkspaceSymbolMapPayload(
            new[] { new FileSymbolOutline("C:/Fake/src/A.cs", new[] { new OutlineSymbol("A", "class", 1, 3, new[] { new OutlineSymbol("Run()", "method", 2, 2) }) }) },
            "C:/Fake",
            new[] { "C:/Fake" });

        var report = await new ArchStalenessEvaluator(git).EvaluateAsync(true, arch, map, fileTextProvider: _ => null);

        Assert.Equal(ArchNodeStaleness.Edited, report.SubsystemResults["sub:core"].StepResults["step:a"].Staleness);
        Assert.False(report.SubsystemResults["sub:core"].StepResults["step:a"].IsUnsaved);
        Assert.All(git.QueriedRoots, r => Assert.Equal("C:/Fake", r));
        Assert.Empty(report.MultiRootCollisions!);
        Assert.Null(report.MultiRootNotice);
    }

    [Fact]
    public async Task EditedStep_IsWorkInProgressWhileAnyEditedAnchorsFileIsDirtyOrUnsaved()
    {
        ArchAnchor Anchor(string rel, string type) =>
            new(rel, $"{type}.Run", "method", string.Empty, 0, 0, "1111111", HashVersion: ArchSymbolUtilities.CurrentHashVersion);
        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                // A.cs changed since the sync and is still dirty: work in progress.
                new ArchStepNode("step:a", "sub:core", "A", "A", ArchStepKind.Step, new[] { Anchor("src/A.cs", "A") }),
                // B.cs changed since the sync and was committed.
                new ArchStepNode("step:b", "sub:core", "B", "B", ArchStepKind.Step, new[] { Anchor("src/B.cs", "B") }),
                // One dirty, one committed: the work in progress shows (an older committed edit never hides it).
                new ArchStepNode("step:ab", "sub:core", "AB", "AB", ArchStepKind.Step, new[] { Anchor("src/A.cs", "A"), Anchor("src/B.cs", "B") }),
                // One dirty, one only unsaved in the editor: unsaved, the louder of the two.
                new ArchStepNode("step:ac", "sub:core", "AC", "AC", ArchStepKind.Step, new[] { Anchor("src/A.cs", "A"), Anchor("src/C.cs", "C") }),
                // Dirty but unchanged since the sync (synced while dirty): Clean, never Uncommitted.
                new ArchStepNode("step:d", "sub:core", "D", "D", ArchStepKind.Step, new[] { Anchor("src/D.cs", "D") })
            },
            Array.Empty<ArchStepEdge>(),
            SyncedCommitSha: "1111111");
        var arch = new WorkspaceArchitectureRecord(
            "ws-1", "C:/Fake",
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/**" }, "src", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>());
        FileSymbolOutline Outline(string rel, string type) =>
            new($"C:/Fake/{rel}", new[] { new OutlineSymbol(type, "class", 1, 3, new[] { new OutlineSymbol("Run()", "method", 2, 2) }) });
        var map = new WorkspaceSymbolMapPayload(
            new[] { Outline("src/A.cs", "A"), Outline("src/B.cs", "B"), Outline("src/C.cs", "C"), Outline("src/D.cs", "D") },
            "C:/Fake");

        var git = new FakeWorkspaceGit();
        git.ByRoot["C:/Fake"] = new GitChangedFilesResult(new[] { "src/A.cs", "src/B.cs" });
        git.DirtyByRoot["C:/Fake"] = new[] { "src/A.cs", "src/D.cs" };
        var unsaved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "src/C.cs" };

        var report = await new ArchStalenessEvaluator(git).EvaluateAsync(true, arch, map, fileTextProvider: _ => null, unsavedFiles: unsaved);
        var steps = report.SubsystemResults["sub:core"].StepResults;

        Assert.Equal(ArchNodeStaleness.Edited, steps["step:a"].Staleness);
        Assert.True(steps["step:a"].IsUncommitted);
        Assert.True(Assert.Single(steps["step:a"].Anchors).IsUncommitted);

        Assert.Equal(ArchNodeStaleness.Edited, steps["step:b"].Staleness);
        Assert.False(steps["step:b"].IsUncommitted);

        Assert.Equal(ArchNodeStaleness.Edited, steps["step:ab"].Staleness);
        Assert.True(steps["step:ab"].IsUncommitted);

        Assert.Equal(ArchNodeStaleness.Edited, steps["step:ac"].Staleness);
        Assert.True(steps["step:ac"].IsUnsaved);
        Assert.False(steps["step:ac"].IsUncommitted);

        Assert.Equal(ArchNodeStaleness.Clean, steps["step:d"].Staleness);
        Assert.False(steps["step:d"].IsUncommitted);

        // The dirty set is asked once per root and pass.
        Assert.Single(git.Queries, q => q == "C:/Fake|<dirty>");

        // An unsaved-only step is Unsaved, never also Uncommitted.
        var onlyUnsaved = await new ArchStalenessEvaluator(git).EvaluateAsync(true, arch, map, fileTextProvider: _ => null,
            unsavedFiles: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "src/D.cs" });
        var d = onlyUnsaved.SubsystemResults["sub:core"].StepResults["step:d"];
        Assert.True(d.IsUnsaved);
        Assert.False(d.IsUncommitted);
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteFile(string root, string rel, string text = "class X { void Run() { } }\n")
    {
        string full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
    }
}
