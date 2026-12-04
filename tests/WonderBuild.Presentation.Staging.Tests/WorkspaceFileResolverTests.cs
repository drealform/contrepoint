using System;
using System.IO;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Tests.Shared;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class WorkspaceFileResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-resolver-" + Guid.NewGuid().ToString("N"));

    public WorkspaceFileResolverTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src", "a"));
        Directory.CreateDirectory(Path.Combine(_root, "src", "b"));
        File.WriteAllText(Path.Combine(_root, "src", "a", "index.ts"), "a");
        File.WriteAllText(Path.Combine(_root, "src", "b", "index.ts"), "b");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static FakeEditorPeripheral Peripheral(WorkspaceInfoPayload? workspace) => new() { WorkspaceInfo = workspace };

    private Task<string?> Resolve(string path, FileResolutionMode mode, bool create = false) =>
        WorkspaceFileResolver.ResolveAsync(path, Peripheral(new WorkspaceInfoPayload(true, _root, "test")), create, mode);

    [Fact]
    public async Task APathUnderTheWorkspaceRoot_ResolvesInBothModes()
    {
        string expected = Path.Combine(_root, "src", "b", "index.ts");
        Assert.Equal(expected, await Resolve("src/b/index.ts", FileResolutionMode.Exact));
        Assert.Equal(expected, await Resolve("src/b/index.ts", FileResolutionMode.AllowNameGuess));
    }

    [Fact]
    public async Task AWrongFolder_IsNotGuessedForExact_ButFoundByNameForLocating()
    {
        Assert.Null(await Resolve("lib/index.ts", FileResolutionMode.Exact));
        Assert.NotNull(await Resolve("lib/index.ts", FileResolutionMode.AllowNameGuess));
    }

    [Fact]
    public async Task NameGuessing_PrefersTheFileWhosePathEndsWithTheRequestedOne()
    {
        Assert.Equal(Path.Combine(_root, "src", "b", "index.ts"), await Resolve("other/src/b/index.ts", FileResolutionMode.AllowNameGuess));
    }

    [Fact]
    public async Task ANewFile_ResolvesUnderTheRoot()
    {
        Assert.Equal(Path.Combine(_root, "src", "c.ts"), await Resolve("src/c.ts", FileResolutionMode.Exact, create: true));
    }

    [Fact]
    public async Task NoAnswerFromTheIde_IsReportedAsUnavailable_NotAsAMissingFile()
    {
        var silent = Peripheral(workspace: null);

        await Assert.ThrowsAsync<WorkspaceUnavailableException>(() =>
            WorkspaceFileResolver.ResolveAsync("src/a/index.ts", silent, false, FileResolutionMode.Exact));
    }

    [Fact]
    public async Task NoOpenWorkspace_IsAMissingFile()
    {
        var empty = Peripheral(new WorkspaceInfoPayload(false, null, "none"));

        Assert.Null(await WorkspaceFileResolver.ResolveAsync("src/a/index.ts", empty, false, FileResolutionMode.Exact));
    }

    [Fact]
    public async Task AnAbsolutePath_NeedsNoAnswerFromTheIde()
    {
        string file = Path.Combine(_root, "src", "a", "index.ts");

        Assert.Equal(file, await WorkspaceFileResolver.ResolveAsync(file, Peripheral(workspace: null), false, FileResolutionMode.Exact));
    }

    [Fact]
    public async Task NameGuessing_TreatsWildcardCharactersLiterally()
    {
        Assert.Null(await Resolve("lib/*.ts", FileResolutionMode.AllowNameGuess));
        Assert.Null(await Resolve("lib/index.t?", FileResolutionMode.AllowNameGuess));
    }
}
