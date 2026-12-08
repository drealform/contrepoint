using WonderBuild.Core.Models;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Tests.Services;

/// <summary>The one "next change" Inspection Focus, Arm next and the graph's Next marker share.</summary>
public sealed class ApplyCursorTests
{
    private static MutationVertex Change(string id, MutationState state = MutationState.Pending, bool rejected = false) =>
        new() { Id = id, TargetSymbol = id, State = state, IsRejected = rejected };

    [Fact]
    public void Next_IsTheFirstOpenChangeAfterTheGivenOne()
    {
        var queue = new[] { Change("a"), Change("b", MutationState.Applied), Change("c"), Change("d") };

        Assert.Same(queue[2], ApplyCursor.Next(queue, 0));
        Assert.Same(queue[3], ApplyCursor.Next(queue, 2));
    }

    [Fact]
    public void Next_WrapsAround_AndReachesTheGivenChangeLast()
    {
        var queue = new[] { Change("a"), Change("b", MutationState.Applied), Change("c") };

        Assert.Same(queue[0], ApplyCursor.Next(queue, 2));

        var onlyOne = new[] { Change("a", MutationState.Applied), Change("b") };
        Assert.Same(onlyOne[1], ApplyCursor.Next(onlyOne, 1));
    }

    [Fact]
    public void Next_WithoutAPosition_StartsAtTheBeginning()
    {
        var queue = new[] { Change("a", MutationState.Applied), Change("b"), Change("c") };

        Assert.Same(queue[1], ApplyCursor.Next(queue, -1));
        Assert.Same(queue[1], ApplyCursor.Next(queue, 99));
    }

    [Theory]
    [InlineData(MutationState.Pending, false, true)]
    [InlineData(MutationState.Active, false, true)]
    [InlineData(MutationState.Copied, false, true)]
    [InlineData(MutationState.Conflict, false, true)]
    [InlineData(MutationState.Applied, false, false)]
    [InlineData(MutationState.Skipped, false, false)]
    [InlineData(MutationState.Error, false, false)]
    [InlineData(MutationState.Pending, true, false)]
    public void IsOpen_LeavesOutWhatIsSettledOrFailed(MutationState state, bool rejected, bool open)
    {
        Assert.Equal(open, ApplyCursor.IsOpen(Change("a", state, rejected)));
    }

    [Fact]
    public void Next_IsNullWhenNothingIsOpen()
    {
        Assert.Null(ApplyCursor.Next(Array.Empty<MutationVertex>(), -1));
        Assert.Null(ApplyCursor.Next(new[] { Change("a", MutationState.Applied), Change("b", rejected: true) }, 0));
    }

    [Fact]
    public void IndexOf_FindsByIdIgnoringCase_OrByScopedId()
    {
        var queue = new[] { Change("a"), Change("B") };

        Assert.Equal(1, ApplyCursor.IndexOf(queue, "b"));
        Assert.Equal(-1, ApplyCursor.IndexOf(queue, (string?)null));
        Assert.Equal(1, ApplyCursor.IndexOf(queue, queue[1].ScopedId));
        Assert.Equal(-1, ApplyCursor.IndexOf(queue, (ScopedMutationId?)null));
    }
}
