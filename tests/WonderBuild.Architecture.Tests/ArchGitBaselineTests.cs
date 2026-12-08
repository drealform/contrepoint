using System.Diagnostics;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Architecture.Tests.TestSupport;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

namespace WonderBuild.Architecture.Tests;

/// <summary>
/// Real-git integration tests for <see cref="GitCliWorkspace"/> baseline detection.
/// Split across three test classes so xUnit executes the real-git subprocess scenarios in parallel.
/// Excluded from default local runs via <c>Category=Git</c>; run on demand with
/// <c>dotnet test tests/WonderBuild.Architecture.Tests --filter Category=Git</c> (CI runs all tests).
/// </summary>
[Trait("Category", "Git")]
public sealed class ArchGitBaselineTests
{
    [Fact]
    public async Task AmendedAndUnreachableBaseCommits_ReportHistoryRewritten_AndStillDetectDirtyFiles()
    {
        using var repo = new TempGitRepo("WB_ArchRebase_");
        repo.WriteFile("src/Core/Worker.cs", "public class Worker { public void Run() { int x = 1; } }\n");
        repo.CommitAll("Initial");

        repo.WriteFile("src/Core/Worker.cs", "public class Worker { public void Run() { int x = 2; } }\n");
        repo.CommitAll("Second");

        var git = new GitCliWorkspace();
        string syncedSha = (await git.GetHeadShaAsync(repo.Root))!;
        Assert.True(await git.IsAncestorOfHeadAsync(repo.Root, syncedSha));

        // 1. Amend the synced commit: the old SHA still resolves (reflog) but left HEAD's history.
        repo.WriteFile("src/Core/Worker.cs", "public class Worker { public void Run() { int x = 3; } }\n");
        repo.CommitAll("Second (amended)", amend: true);
        repo.WriteFile("src/Core/Dirty.cs", "public class Dirty { }\n");

        Assert.False(await git.IsAncestorOfHeadAsync(repo.Root, syncedSha));
        var detailed = await git.GetChangedFilesDetailedAsync(repo.Root, syncedSha);
        Assert.False(detailed.BaseCommitUnreachable);
        Assert.True(detailed.BaseCommitNotInHistory);
        Assert.True(detailed.IsHistoryRewritten);
        Assert.Contains("src/Core/Worker.cs", detailed.Files);
        Assert.Contains("src/Core/Dirty.cs", detailed.Files);

        var runMethod = new OutlineSymbol("Run()", "method", 1, 1);
        var outline = new FileSymbolOutline("src/Core/Worker.cs", new[] { new OutlineSymbol("Worker", "class", 1, 1, new[] { runMethod }) });
        string sigHash = ArchSymbolUtilities.ComputeSignatureHash(outline, runMethod);
        string? branch = await git.GetCurrentBranchAsync(repo.Root);
        var map = new WorkspaceSymbolMapPayload(new[] { outline }, repo.Root);
        var evaluator = new ArchStalenessEvaluator(git);

        var amendedArch = BuildSingleStepArch("ws-rebase", repo.Root, syncedSha, recordBranch: branch, level1Branch: branch, sigHash);
        var amendedReport = await evaluator.EvaluateAsync(true, amendedArch, map, repo.Root);

        Assert.True(amendedReport.HasUnreachableBaseCommit);
        Assert.Equal(new[] { "sub:core" }, amendedReport.HistoryRewrittenSubsystemIds);
        Assert.True(amendedReport.SubsystemResults["sub:core"].IsHistoryRewritten);
        Assert.Equal("History rewritten · Re-sync baseline", amendedReport.GitBaselineNotice);
        Assert.Equal(ArchNodeStaleness.Edited, amendedReport.SubsystemResults["sub:core"].StepResults["step:run"].Staleness);

        // 2. Nonexistent/GC'd base commit SHA still flags history rewritten and reports dirty tracked files.
        repo.WriteFile("src/Core/Worker.cs", "public class Worker { public void Run() { int x = 99; } }\n");
        const string nonexistentSha = "deadbeefdeadbeefdeadbeefdeadbeefdeadbeef";
        var unreachDetailed = await git.GetChangedFilesDetailedAsync(repo.Root, nonexistentSha);
        Assert.True(unreachDetailed.BaseCommitUnreachable);
        Assert.Contains("src/Core/Worker.cs", unreachDetailed.Files);

        var unreachArch = BuildSingleStepArch("ws-unreach", repo.Root, nonexistentSha, recordBranch: "other-branch", level1Branch: null, sigHash);
        var unreachReport = await evaluator.EvaluateAsync(true, unreachArch, map, repo.Root);
        Assert.True(unreachReport.HasUnreachableBaseCommit);
        Assert.Equal("History rewritten · Re-sync baseline", unreachReport.GitBaselineNotice);
        Assert.Equal(ArchNodeStaleness.Edited, unreachReport.SubsystemResults["sub:core"].StepResults["step:run"].Staleness);
    }

    internal static WorkspaceArchitectureRecord BuildSingleStepArch(
        string workspaceKey,
        string rootPath,
        string syncedSha,
        string? recordBranch,
        string? level1Branch,
        string sigHash)
    {
        var level1 = new ArchLevel1Graph(
            "sub:core",
            new[]
            {
                new ArchStepNode("step:run", "sub:core", "Run", "Runs", ArchStepKind.Step,
                    new[] { new ArchAnchor("src/Core/Worker.cs", "Worker.Run", "method", sigHash, 1, 1, syncedSha) })
            },
            Array.Empty<ArchStepEdge>(),
            MappedFiles: new[] { "src/Core/Worker.cs" },
            SyncedCommitSha: syncedSha,
            SyncedBranch: level1Branch);

        return new WorkspaceArchitectureRecord(
            workspaceKey,
            rootPath,
            new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
            Array.Empty<ArchSubsystemEdge>(),
            SyncedBranch: recordBranch);
    }
}

[Trait("Category", "Git")]
public sealed class ArchGitRevertTests
{
    [Fact]
    public async Task GitRevert_ClearsEditedBadgeAutomatically_WithZeroTokens()
    {
        using var repo = new TempGitRepo("WB_ArchRevert_");
        repo.WriteFile("src/Core/Worker.cs", "public class Worker { public void Run() { int x = 1; } }\n");
        repo.CommitAll("Initial commit");

        var git = new GitCliWorkspace();
        string? syncedSha = await git.GetHeadShaAsync(repo.Root);
        Assert.NotNull(syncedSha);

        var runMethod = new OutlineSymbol("Run()", "method", 1, 1);
        var workerOutline = new FileSymbolOutline("src/Core/Worker.cs", new[] { new OutlineSymbol("Worker", "class", 1, 1, new[] { runMethod }) });
        string sigHash = ArchSymbolUtilities.ComputeSignatureHash(workerOutline, runMethod);

        var arch = ArchGitBaselineTests.BuildSingleStepArch("ws-git", repo.Root, syncedSha!, recordBranch: null, level1Branch: null, sigHash);
        var map = new WorkspaceSymbolMapPayload(new[] { workerOutline }, repo.Root);
        var evaluator = new ArchStalenessEvaluator(git);

        // Initially Clean
        var initialReport = await evaluator.EvaluateAsync(true, arch, map, repo.Root);
        Assert.Equal(ArchNodeStaleness.Clean, initialReport.SubsystemResults["sub:core"].StepResults["step:run"].Staleness);

        // Body edit + commit -> Edited (signature matches, file changed in git diff)
        repo.WriteFile("src/Core/Worker.cs", "public class Worker { public void Run() { int x = 42; } }\n");
        var editCommit = await git.CommitAllAsync(repo.Root, "Change body");

        var editedReport = await evaluator.EvaluateAsync(true, arch, map, repo.Root);
        Assert.Equal(ArchNodeStaleness.Edited, editedReport.SubsystemResults["sub:core"].StepResults["step:run"].Staleness);

        // Git revert -> working tree matches syncedSha again -> Clean automatically!
        var revertResult = await git.RevertAsync(repo.Root, editCommit.Sha);
        Assert.True(revertResult.Succeeded, revertResult.Error);

        var revertedReport = await evaluator.EvaluateAsync(true, arch, map, repo.Root);
        Assert.Equal(ArchNodeStaleness.Clean, revertedReport.SubsystemResults["sub:core"].StepResults["step:run"].Staleness);
    }
}

[Trait("Category", "Git")]
public sealed class ArchGitSubfolderTests
{
    [Fact]
    public async Task ChangedFiles_InWorkspaceSubfolder_StayWorkspaceRelative_ThroughLinkAndWithDiffRelative()
    {
        // git names the repository by its real path; a workspace opened through a link (macOS's /var for /private/var,
        // a junction, a Windows short name) or with diff.relative=true must still lose the "ws/" prefix.
        using var repo = new TempGitRepo("WB_ArchSub_");
        string link = repo.Root + "_link";
        try
        {
            repo.WriteFile("ws/src/A.cs", "class A { }\n");
            repo.CommitAll("Initial");

            if (OperatingSystem.IsWindows()) RunProcess("cmd", $"/c mklink /J \"{link}\" \"{repo.Root}\"");
            else Directory.CreateSymbolicLink(link, repo.Root);

            string linkedWorkspace = Path.Combine(link, "ws");
            string directWorkspace = Path.Combine(repo.Root, "ws");
            var git = new GitCliWorkspace();
            string sha = (await git.GetHeadShaAsync(linkedWorkspace))!;
            repo.WriteFile("ws/src/A.cs", "class A { int x; }\n");

            var linkedResult = await git.GetChangedFilesDetailedAsync(linkedWorkspace, sha);
            Assert.Equal(new[] { "src/A.cs" }, linkedResult.Files);

            repo.AppendConfig("[diff]\n\trelative = true\n");
            var diffRelResult = await git.GetChangedFilesDetailedAsync(directWorkspace, sha);
            Assert.False(diffRelResult.IsHistoryRewritten);
            Assert.Equal(new[] { "src/A.cs" }, diffRelResult.Files);
        }
        finally
        {
            // The link first: deleting it removes only the link, never what it points to.
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    private static void RunProcess(string file, string args)
    {
        using var proc = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new InvalidOperationException($"{file} {args} failed with exit code {proc.ExitCode}.");
    }
}
