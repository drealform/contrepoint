using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.Tests.Services;

public sealed class WorkspaceFileScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wb-scanner-" + Guid.NewGuid().ToString("N"));

    public WorkspaceFileScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Touch(params string[] segments)
    {
        string path = Path.Combine(new[] { _root }.Concat(segments).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    private Task<IReadOnlyList<string>> Find(string name) => WorkspaceFileScanner.FindByNameAsync(_root, name);

    [Fact]
    public async Task FindsEveryFileWithTheExactName()
    {
        Touch("src", "a", "index.ts");
        Touch("src", "b", "index.ts");
        Touch("src", "b", "index.tsx");

        Assert.Equal(2, (await Find("index.ts")).Count);
    }

    [Fact]
    public async Task DependencyStoresToolStateAndIntermediateOutput_AreSkipped()
    {
        Touch("node_modules", "pkg", "index.ts");
        Touch(".git", "index.ts");
        Touch(".vs", "index.ts");
        Touch(".idea", "index.ts");
        Touch("src", "obj", "index.ts");
        Touch("src", "index.ts");

        Assert.Equal(new[] { Path.Combine(_root, "src", "index.ts") }, await Find("index.ts"));
    }

    [Fact]
    public async Task DotFoldersThatAreSource_AreSearched()
    {
        Touch(".github", "workflows", "ci.yml");

        Assert.Single(await Find("ci.yml"));
    }

    // Each file is a path relative to the root; Find looks for the name "target" and expects the listed paths.
    [Theory]
    [InlineData("App/App.csproj|App/bin/target|App/target", "App/target")]    // bin beside a project file: build output
    [InlineData("bin/Release/net8.0/target", "")]                             // bin with Debug/Release: build output
    [InlineData("package.json|bin/target", "bin/target")]                     // bin of scripts: searched
    public async Task ABinFolder_IsSkippedOnlyWhenItIsBuildOutput(string files, string expected)
    {
        foreach (var file in files.Split('|')) Touch(file.Split('/'));

        var expectedPaths = expected.Length == 0
            ? Array.Empty<string>()
            : new[] { Path.Combine(new[] { _root }.Concat(expected.Split('/')).ToArray()) };
        Assert.Equal(expectedPaths, await Find("target"));
    }

    [Fact]
    public async Task FoldersAndFilesTheWorkspaceExcludes_AreNotGuessed()
    {
        Touch("dist", "index.ts");
        Touch("vendor", "lib", "index.ts");
        Touch("src", "legacy", "index.ts");
        Touch("src", "index.ts");

        var found = await WorkspaceFileScanner.FindByNameAsync(_root, "index.ts", new[] { "**/dist/**", "vendor/**", "src/legacy/index.ts" });

        Assert.Equal(new[] { Path.Combine(_root, "src", "index.ts") }, found);
    }

    [Fact]
    public async Task ACancelledSearch_Stops()
    {
        Touch("src", "index.ts");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WorkspaceFileScanner.FindByNameAsync(_root, "index.ts", ct: cts.Token));
    }
}
