using System;
using WonderBuild.Core.History;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using Xunit;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class MutationVertexMapperTests
{
    [Fact]
    public void ToOverlay_MapsRequiredProperties()
    {
        var vertex = new MutationVertex
        {
            ScopeId = "alt-1",
            Id = "m-1",
            State = MutationState.Active,
            Action = MutationAction.ReplaceBlock,
            SearchAnchor = "void Run()",
            ReplacementCode = "new code",
            IsRejected = false,
            ErrorMessage = "err"
        };

        MutationOverlay overlay = vertex.ToOverlay();

        Assert.Equal("alt-1", overlay.ScopeId);
        Assert.Equal("m-1", overlay.MutationId);
        Assert.Equal(MutationState.Active, overlay.State);
        Assert.Equal(MutationAction.ReplaceBlock, overlay.Action);
        Assert.Equal("void Run()", overlay.SearchAnchor);
        Assert.Equal("new code", overlay.ReplacementCode);
        Assert.False(overlay.IsRejected);
        Assert.Equal("err", overlay.ErrorMessage);
    }

    [Fact]
    public void ToOverlay_KeepsHowTheChangeEnded_RejectedOrMarkedDone()
    {
        var rejected = new MutationVertex { Id = "m-2", State = MutationState.Skipped, IsRejected = true };
        var markedDone = new MutationVertex { Id = "m-3", State = MutationState.Applied, IsMarkedDone = true };

        Assert.True(rejected.ToOverlay().IsRejected);
        Assert.False(rejected.ToOverlay().IsMarkedDone);
        Assert.True(markedDone.ToOverlay().IsMarkedDone);
        Assert.False(markedDone.ToOverlay().IsRejected);
    }

    [Fact]
    public void ToDomainItem_MapsRequiredProperties()
    {
        var vertex = new MutationVertex
        {
            ScopeId = "scope-1",
            Id = "m-3",
            FilePath = "/tmp/file.cs",
            TargetSymbol = "Run",
            Action = MutationAction.ReplaceBlock,
            SearchAnchor = "void Run()",
            ReplacementCode = "new code",
            DependsOn = new[] { "m-1", "m-2" },
            State = MutationState.Active
        };

        MutationItemState item = vertex.ToDomainItem(42);

        Assert.Equal(new ScopedMutationId("scope-1", "m-3"), item.Id);
        Assert.Equal("/tmp/file.cs", item.FilePath);
        Assert.Equal("Run", item.TargetSymbol);
        Assert.Equal(MutationAction.ReplaceBlock, item.Action);
        Assert.Equal("void Run()", item.Anchor);
        Assert.Equal("new code", item.ReplacementCode);
        Assert.Equal(new[] { "m-1", "m-2" }, item.DependsOn);
        Assert.Equal(42, item.Sequence);
        Assert.Equal(MutationLifecycleState.Armed, item.State);
    }

    // The full state table is covered by Core.Tests MutationStateMapperTests; these rows check that IsLoaded is passed through.
    [Theory]
    [InlineData(MutationState.Pending, false, MutationLifecycleState.Pending)]
    [InlineData(MutationState.Pending, true, MutationLifecycleState.Ready)]
    public void ToDomainItem_MapsLifecycleState(MutationState state, bool isLoaded, MutationLifecycleState expected)
    {
        var vertex = new MutationVertex
        {
            Id = "m-4",
            State = state,
            ReplacementCode = isLoaded ? "code" : null
        };

        MutationItemState item = vertex.ToDomainItem(1);

        Assert.Equal(expected, item.State);
    }
}
