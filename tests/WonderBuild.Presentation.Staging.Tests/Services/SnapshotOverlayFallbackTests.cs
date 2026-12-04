using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Staging.Tests.Services;

public sealed class SnapshotOverlayFallbackTests
{
    private static MutationOverlay Overlay(string scope, string id, string? code) =>
        new(scope, id, MutationState.Pending, MutationAction.ReplaceBlock, "anchor", code, false, null);

    [Fact]
    public void AnIdUsedByOneScope_IsAvailableByIdAlone()
    {
        var fallback = StagingGraphSnapshotHandler.BuildIdFallback(new[] { Overlay("A", "c1", "x = 1;") });

        Assert.Equal("A", fallback["c1"].ScopeId);
    }

    [Fact]
    public void AnIdSharedByTwoAlternatives_IsNeverGuessed()
    {
        var fallback = StagingGraphSnapshotHandler.BuildIdFallback(new[]
        {
            Overlay("A", "c1", "x = 1;"),
            Overlay("B", "c1", "y = 2;"),
            Overlay("B", "c2", "z = 3;")
        });

        Assert.False(fallback.ContainsKey("c1"));
        Assert.True(fallback.ContainsKey("c2"));
    }

    [Fact]
    public void WithinOneScope_TheOverlayWithCodeWins()
    {
        var fallback = StagingGraphSnapshotHandler.BuildIdFallback(new[]
        {
            Overlay("direct", "c1", null),
            Overlay("", "C1", "x = 1;")
        });

        Assert.Equal("x = 1;", fallback["c1"].ReplacementCode);
    }
}
