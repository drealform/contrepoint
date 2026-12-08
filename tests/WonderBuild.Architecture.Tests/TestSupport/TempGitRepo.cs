using System.Diagnostics;

namespace WonderBuild.Architecture.Tests.TestSupport;

/// <summary>
/// Disposable temporary git repository for real-git tests. Writes test user/signing settings directly to
/// <c>.git/config</c> after <c>git init</c> to avoid spawning extra <c>git config</c> subprocesses.
/// </summary>
public sealed class TempGitRepo : IDisposable
{
    public string Root { get; }

    public TempGitRepo(string prefix = "WB_ArchGit_")
    {
        Root = Path.Combine(Path.GetTempPath(), $"{prefix}{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
        Run("init");
        AppendConfig("[user]\n\tname = Test\n\temail = test@example.invalid\n[commit]\n\tgpgsign = false\n");
    }

    public void AppendConfig(string configSection) =>
        File.AppendAllText(Path.Combine(Root, ".git", "config"), "\n" + configSection);

    public string WriteFile(string relativePath, string content)
    {
        string fullPath = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void CommitAll(string message, bool amend = false)
    {
        Run("add -A");
        string amendFlag = amend ? "--amend " : string.Empty;
        Run($"commit {amendFlag}-m \"{message}\"");
    }

    public string Run(string arguments) => RunIn(Root, arguments);

    public static string RunIn(string workDir, string arguments)
    {
        var psi = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15_000);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {arguments} failed ({proc.ExitCode}): {stderr}\n{stdout}");
        }
        return stdout.Trim();
    }

    public void Dispose() => TryDeleteDirectory(Root);

    public static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}
