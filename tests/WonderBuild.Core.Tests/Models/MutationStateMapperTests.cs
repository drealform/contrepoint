using WonderBuild.Core.Models;
using Xunit;

namespace WonderBuild.Core.Tests.Models;

public sealed class MutationStateMapperTests
{
    [Fact]
    public void LosslessStates_RoundTripThroughTheLifecycle()
    {
        foreach (var state in new[] { MutationState.Pending, MutationState.Active, MutationState.Applied, MutationState.Skipped, MutationState.Conflict })
        {
            Assert.Equal(state, state.ToLifecycleState(isLoaded: true).ToPresentationState(isLoaded: true));
        }
    }

    [Fact]
    public void ToLifecycleState_CollapsesCopiedAndError_AndUsesIsLoadedForTheRest()
    {
        Assert.Equal(MutationLifecycleState.Armed, MutationState.Copied.ToLifecycleState());
        Assert.Equal(MutationLifecycleState.Ready, MutationState.Error.ToLifecycleState(isLoaded: true));
        Assert.Equal(MutationLifecycleState.Pending, MutationState.Pending.ToLifecycleState(isLoaded: false));
    }

    [Fact]
    public void ToPresentationState_NotLoaded_UsesTheFallback()
    {
        Assert.Equal(MutationState.Error, MutationLifecycleState.Pending.ToPresentationState(isLoaded: false, MutationState.Error));
        Assert.Equal(MutationState.Pending, MutationLifecycleState.Ready.ToPresentationState(isLoaded: true, MutationState.Error));
    }
}
