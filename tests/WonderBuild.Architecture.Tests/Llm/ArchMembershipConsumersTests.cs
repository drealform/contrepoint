using WonderBuild.Architecture;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Anchors;
using WonderBuild.Architecture.Level0;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Architecture.Tests.Llm;

/// <summary>Root-level and nested projects resolve to exactly one subsystem in the reverse index and the extraction prompt.</summary>
public sealed class ArchMembershipConsumersTests
{
    private static readonly ModelProviderConfig TestProfile = new()
    {
        ProfileName = "TestArchProfile",
        ProviderId = "openai",
        ModelName = "gpt-4o",
        ApiKey = "test-key"
    };

    private static WorkspaceArchitectureRecord RootAndNested() => new(
        "ws-nested", null,
        new[]
        {
            new ArchSubsystemNode("sub:root", "Workspace Root", "Root project", new[] { "**" }, "."),
            new ArchSubsystemNode("sub:app", "App", "App project", new[] { "src/App/**" }, "src/App")
        },
        Array.Empty<ArchSubsystemEdge>());

    [Fact]
    public void ReverseAnchorIndex_ResolvesOneChip_ForFilesUnderRootAndNestedProjects()
    {
        var index = new ReverseAnchorIndex(RootAndNested());

        var appChip = Assert.Single(index.ResolveChipsForFile("src/App/Service.cs"));
        Assert.Equal("sub:app", appChip.SubsystemId);

        var rootChip = Assert.Single(index.ResolveChipsForFile("build/Tool.cs"));
        Assert.Equal("sub:root", rootChip.SubsystemId);
    }

    [Fact]
    public async Task ExtractionPrompt_ForRootLevelSubsystem_LeavesOutNestedProjectFiles()
    {
        var arch = RootAndNested();
        var map = new WorkspaceSymbolMapPayload(new[]
        {
            new FileSymbolOutline("Program.cs", new[] { new OutlineSymbol("RootProgramMarker", "class", 1, 10) }),
            new FileSymbolOutline("src/App/AppService.cs", new[] { new OutlineSymbol("NestedAppServiceMarker", "class", 1, 10) })
        });
        var membership = ArchSubsystemMembership.For(arch, map);

        string? userPrompt = null;
        var service = new ArchLevel1ExtractionService((_, _, messages, _, _) =>
        {
            userPrompt = messages[1].Content;
            return Task.FromResult<(string, TokenUsageInfo?)>(("{\"steps\":[{\"id\":\"step:run\",\"title\":\"Run\",\"behaviorSummary\":\"Runs.\",\"kind\":\"Step\",\"anchors\":[]}],\"edges\":[]}", null));
        }, TestPrompts.Catalog);

        var root = arch.Subsystems[0];
        int withMembership = service.EstimateExtractionTokens(root, map, membership);
        int withoutMembership = service.EstimateExtractionTokens(root, map, ArchSubsystemMembership.Build(new[] { root }, map));
        Assert.True(withMembership < withoutMembership);

        await service.ExtractAsync(root, map, membership, TestProfile, reasoningEffort: null);

        Assert.NotNull(userPrompt);
        Assert.Contains("RootProgramMarker", userPrompt);
        Assert.DoesNotContain("NestedAppServiceMarker", userPrompt);
    }
}
