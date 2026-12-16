using System.Diagnostics;
using System.Text.Json;
using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Locator;
using WonderBuild.Hands.Host.Rpc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

/// <summary>A git workspace is mapped and searched from git's list, so what .gitignore ignores is left out.</summary>
public sealed class GitFileListTests : IDisposable
{
    private readonly FakeEditorHost _editor = new();
    private readonly HandsCommands _hands;
    private readonly CommandRouter _router;

    public GitFileListTests()
    {
        _hands = new HandsCommands(_editor, new CoreLocator(), new HostCapabilities(true, false, true, false, false, false, true));
        _router = _hands.CreateRouter();
    }

    public void Dispose()
    {
        _hands.Dispose();
        _editor.Dispose();
    }

    [Fact]
    public void Git_lists_tracked_files_still_on_disk_untracked_ones_it_keeps_and_checked_out_submodules()
    {
        string root = _editor.Root;
        string sub = Path.Combine(root, "libs", "Sub");
        _editor.Write("libs/Sub/.git", "gitdir: elsewhere");
        var answers = new Dictionary<string, string>
        {
            [$"{root}|ls-files -z --stage"] = string.Join("\0", "100644 a1 0\tsrc/A.cs", "100644 a2 0\tsrc/Gone.cs", "100644 c1 1\tsrc/C.cs",
                "100644 c2 2\tsrc/C.cs", "160000 s1 0\tlibs/Sub", "160000 s2 0\tlibs/NotCheckedOut") + "\0",
            [$"{root}|ls-files -z --deleted"] = "src/Gone.cs\0",
            [$"{root}|ls-files -z --others --exclude-standard"] = "src/New.cs\0nested-clone/\0",
            [$"{sub}|ls-files -z --stage"] = "100644 d1 0\tLib.cs\0",
            [$"{sub}|ls-files -z --deleted"] = "",
            [$"{sub}|ls-files -z --others --exclude-standard"] = "Draft.cs\0",
        };

        var files = GitFileList.List(root, (arguments, folder) => answers.TryGetValue($"{folder}|{arguments}", out var output) ? output : null);

        Assert.Equal(new[] { "libs/Sub/Draft.cs", "libs/Sub/Lib.cs", "src/A.cs", "src/C.cs", "src/New.cs" }, files);
        Assert.Null(GitFileList.List(root, (_, _) => null));
        Assert.Null(GitFileList.List(root, (_, _) => ""));
    }

    [Fact]
    public void A_submodule_in_a_merge_conflict_is_listed_once()
    {
        string root = _editor.Root;
        string sub = Path.Combine(root, "libs", "Sub");
        _editor.Write("libs/Sub/.git", "gitdir: elsewhere");
        int subListings = 0;

        var files = GitFileList.List(root, (arguments, folder) =>
        {
            if (folder == sub)
            {
                if (arguments == "ls-files -z --stage") subListings++;
                return arguments == "ls-files -z --stage" ? "100644 d1 0\tLib.cs\0" : "";
            }
            return arguments == "ls-files -z --stage"
                ? string.Join("\0", "100644 a1 0\tsrc/A.cs", "160000 s1 1\tlibs/Sub", "160000 s2 2\tlibs/Sub", "160000 s3 3\tlibs/Sub") + "\0"
                : "";
        });

        Assert.Equal(new[] { "libs/Sub/Lib.cs", "src/A.cs" }, files);
        Assert.Equal(1, subListings);
    }

    // Runs real git: excluded from default local runs (Category=Git), as the repository's other real-git tests.
    [Fact]
    [Trait("Category", "Git")]
    public async Task The_map_and_grep_leave_out_ignored_copies_and_untracked_clones_and_keep_submodules()
    {
        string library = Path.Combine(_editor.Root, "..", Path.GetFileName(_editor.Root) + "-library");
        try
        {
            Directory.CreateDirectory(library);
            File.WriteAllText(Path.Combine(library, "Lib.cs"), "class Lib { } // needle");
            Git(library, "init -q");
            Git(library, "add -A");
            Git(library, "commit -q -m lib");

            _editor.Write(".gitignore", ".claude/worktrees/\n");
            string app = _editor.Write("src/App.cs", "class App { } // needle");
            Git(_editor.Root, "init -q");
            Git(_editor.Root, "add -A");
            Git(_editor.Root, "commit -q -m app");
            Git(_editor.Root, $"submodule add -q \"{library}\" libs/library");
            Git(_editor.Root, "commit -q -m submodule");

            string untracked = _editor.Write("src/Untracked.cs", "class Untracked { } // needle");
            _editor.Write("src/bin/Debug/Out.cs", "class Out { } // needle");
            _editor.Write(".claude/worktrees/agent-1/src/App.cs", "class App { } // needle");
            _editor.Write("vendor/clone/V.cs", "class V { } // needle");
            Git(_editor.PathOf("vendor/clone"), "init -q");

            var map = await ResultAsync("workspace/getSymbolMap", new { maxFiles = 50 });
            var mapped = map.GetProperty("outlines").EnumerateArray().Select(o => o.GetProperty("filePath").GetString()!).OrderBy(p => p).ToList();
            string submoduleFile = _editor.PathOf("libs/library/Lib.cs");
            Assert.Equal(new[] { submoduleFile, app, untracked }.OrderBy(p => p), mapped);

            var grep = await ResultAsync("workspace/grepSearch", new { query = "needle" });
            var searched = grep.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("file").GetString()!).OrderBy(p => p).ToList();
            Assert.Equal(new[] { submoduleFile, app, untracked }.OrderBy(p => p), searched);
        }
        finally
        {
            DeleteFolder(library);
        }
    }

    private async Task<JsonElement> ResultAsync(string method, object? @params = null)
    {
        string line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method, @params });
        var response = JsonDocument.Parse((await _router.AnswerAsync(line, CancellationToken.None))!).RootElement;
        Assert.False(response.TryGetProperty("error", out var error), error.ToString());
        return response.GetProperty("result");
    }

    private static void Git(string folder, string arguments)
    {
        var start = new ProcessStartInfo("git", $"-c user.name=t -c user.email=t@example.invalid -c commit.gpgsign=false -c protocol.file.allow=always -C \"{folder}\" {arguments}")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        using var git = Process.Start(start)!;
        // Both pipes are read at once: a long stderr cannot stall git while stdout is read.
        var output = git.StandardOutput.ReadToEndAsync();
        var errorRead = git.StandardError.ReadToEndAsync();
        git.WaitForExit();
        output.Wait();
        string error = errorRead.Result;
        Assert.True(git.ExitCode == 0, $"git {arguments}: {error}");
    }

    private static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }
}
