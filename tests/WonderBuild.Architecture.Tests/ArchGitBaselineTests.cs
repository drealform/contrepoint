using System.Diagnostics;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Vcs;

namespace WonderBuild.Architecture.Tests;

public sealed class ArchGitBaselineTests
{
    [Fact]
    public async Task AmendedBaseCommit_StillResolvesButIsNotAnAncestor_ReportsHistoryRewritten()
    {
        string tempRepo = Path.Combine(Path.GetTempPath(), $"WB_ArchRebase_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRepo);
        try
        {
            InitRepo(tempRepo);
            string srcDir = Path.Combine(tempRepo, "src", "Core");
            Directory.CreateDirectory(srcDir);
            string filePath = Path.Combine(srcDir, "Worker.cs");
            await File.WriteAllTextAsync(filePath, "public class Worker { public void Run() { int x = 1; } }\n");
            RunGit(tempRepo, "add -A");
            RunGit(tempRepo, "commit -m \"Initial\"");

            await File.WriteAllTextAsync(filePath, "public class Worker { public void Run() { int x = 2; } }\n");
            RunGit(tempRepo, "commit -am \"Second\"");

            var git = new GitCliWorkspace();
            string syncedSha = (await git.GetHeadShaAsync(tempRepo))!;
            Assert.True(await git.IsAncestorOfHeadAsync(tempRepo, syncedSha));

            // Amend the synced commit: the old SHA still resolves (reflog) but left HEAD's history.
            await File.WriteAllTextAsync(filePath, "public class Worker { public void Run() { int x = 3; } }\n");
            RunGit(tempRepo, "commit -a --amend -m \"Second (amended)\"");
            await File.WriteAllTextAsync(Path.Combine(srcDir, "Dirty.cs"), "public class Dirty { }\n");

            Assert.False(await git.IsAncestorOfHeadAsync(tempRepo, syncedSha));
            var detailed = await git.GetChangedFilesDetailedAsync(tempRepo, syncedSha);
            Assert.False(detailed.BaseCommitUnreachable);
            Assert.True(detailed.BaseCommitNotInHistory);
            Assert.True(detailed.IsHistoryRewritten);
            Assert.Contains("src/Core/Worker.cs", detailed.Files);
            Assert.Contains("src/Core/Dirty.cs", detailed.Files);

            var runMethod = new OutlineSymbol("Run()", "method", 1, 1);
            var outline = new FileSymbolOutline("src/Core/Worker.cs", new[] { new OutlineSymbol("Worker", "class", 1, 1, new[] { runMethod }) });
            string sigHash = ArchSymbolUtilities.ComputeSignatureHash(outline, runMethod);
            string? branch = await git.GetCurrentBranchAsync(tempRepo);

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
                SyncedBranch: branch);

            var arch = new WorkspaceArchitectureRecord(
                "ws-rebase", tempRepo,
                new[] { new ArchSubsystemNode("sub:core", "Core", "Core", new[] { "src/Core/**" }, "src/Core", Level1Graph: level1) },
                Array.Empty<ArchSubsystemEdge>(),
                SyncedBranch: branch);

            var report = await new ArchStalenessEvaluator(git).EvaluateAsync(
                true, arch, new WorkspaceSymbolMapPayload(new[] { outline }, tempRepo), tempRepo);

            Assert.True(report.HasUnreachableBaseCommit);
            Assert.Equal(new[] { "sub:core" }, report.HistoryRewrittenSubsystemIds);
            Assert.True(report.SubsystemResults["sub:core"].IsHistoryRewritten);
            Assert.Equal("History rewritten · Re-sync baseline", report.GitBaselineNotice);
            Assert.Equal(ArchNodeStaleness.Edited, report.SubsystemResults["sub:core"].StepResults["step:run"].Staleness);
        }
        finally
        {
            TryDeleteDirectory(tempRepo);
        }
    }

    [Fact]
    public async Task ChangedFiles_InWorkspaceSubfolder_StayCorrectWithDiffRelativeConfigured()
    {
        string tempRepo = Path.Combine(Path.GetTempPath(), $"WB_ArchRel_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRepo);
        try
        {
            InitRepo(tempRepo);
            RunGit(tempRepo, "config diff.relative true");
            string workspace = Path.Combine(tempRepo, "ws");
            string srcDir = Path.Combine(workspace, "src");
            Directory.CreateDirectory(srcDir);
            string filePath = Path.Combine(srcDir, "A.cs");
            await File.WriteAllTextAsync(filePath, "class A { }\n");
            RunGit(tempRepo, "add -A");
            RunGit(tempRepo, "commit -m \"Initial\"");

            var git = new GitCliWorkspace();
            string sha = (await git.GetHeadShaAsync(workspace))!;
            await File.WriteAllTextAsync(filePath, "class A { int x; }\n");

            var detailed = await git.GetChangedFilesDetailedAsync(workspace, sha);

            Assert.False(detailed.IsHistoryRewritten);
            Assert.Equal(new[] { "src/A.cs" }, detailed.Files);
        }
        finally
        {
            TryDeleteDirectory(tempRepo);
        }
    }

    [Fact]
    public async Task ChangedFiles_InWorkspaceSubfolder_OpenedThroughALink_StayWorkspaceRelative()
    {
        // git names the repository by its real path; a workspace opened through a link (macOS's /var for /private/var,
        // a junction, a Windows short name) is spelled otherwise, and its files must still lose the "ws/" prefix.
        string tempRepo = Path.Combine(Path.GetTempPath(), $"WB_ArchLink_{Guid.NewGuid():N}");
        string link = tempRepo + "_link";
        Directory.CreateDirectory(tempRepo);
        try
        {
            InitRepo(tempRepo);
            string srcDir = Path.Combine(tempRepo, "ws", "src");
            Directory.CreateDirectory(srcDir);
            string filePath = Path.Combine(srcDir, "A.cs");
            await File.WriteAllTextAsync(filePath, "class A { }\n");
            RunGit(tempRepo, "add -A");
            RunGit(tempRepo, "commit -m \"Initial\"");

            if (OperatingSystem.IsWindows()) RunProcess("cmd", $"/c mklink /J \"{link}\" \"{tempRepo}\"");
            else Directory.CreateSymbolicLink(link, tempRepo);
            string workspace = Path.Combine(link, "ws");

            var git = new GitCliWorkspace();
            string sha = (await git.GetHeadShaAsync(workspace))!;
            await File.WriteAllTextAsync(filePath, "class A { int x; }\n");

            var detailed = await git.GetChangedFilesDetailedAsync(workspace, sha);

            Assert.Equal(new[] { "src/A.cs" }, detailed.Files);
        }
        finally
        {
            // The link first: deleting it removes only the link, never what it points to.
            if (Directory.Exists(link)) Directory.Delete(link);
            TryDeleteDirectory(tempRepo);
        }
    }

    private static void RunProcess(string file, string args)
    {
        using var proc = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        proc.WaitForExit();
        if (proc.ExitCode != 0) throw new InvalidOperationException($"{file} {args} failed with exit code {proc.ExitCode}.");
    }

    private static void InitRepo(string dir)
    {
        RunGit(dir, "init");
        RunGit(dir, "config user.email test@example.invalid");
        RunGit(dir, "config user.name Test");
        RunGit(dir, "config commit.gpgsign false");
    }

    private static void RunGit(string workingDir, string args)
    {
        var psi = new ProcessStartInfo("git", args)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(15_000);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {args} failed: {proc.StandardError.ReadToEnd()}");
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
    }
}
