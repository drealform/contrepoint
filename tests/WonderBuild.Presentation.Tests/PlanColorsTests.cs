using WonderBuild.Core.History;

namespace WonderBuild.Presentation.Tests;

public sealed class PlanColorsTests
{
    [Theory]
    [InlineData(PlanTaskStatus.Applied, false, "#4EC9B0")]  // green: done
    [InlineData(PlanTaskStatus.Failed, false, "#F14C4C")]
    [InlineData(PlanTaskStatus.Rejected, false, "#F14C4C")]
    [InlineData(PlanTaskStatus.Staged, false, "#E5C07B")]   // amber: waits on the user
    [InlineData(PlanTaskStatus.Completed, false, "#E5C07B")] // as staged: its changes still wait to be applied
    [InlineData(PlanTaskStatus.Applied, true, "#E5C07B")]   // applied with new errors: the plan waits
    [InlineData(PlanTaskStatus.Pending, false, "#858585")]
    [InlineData(PlanTaskStatus.Cancelled, false, "#858585")]
    [InlineData(PlanTaskStatus.Dropped, false, "#858585")]  // muted, as cancelled
    public void A_task_status_has_the_colour_of_what_it_means(PlanTaskStatus status, bool holdsPlan, string hex)
    {
        Assert.Equal(hex, PlanColors.StatusText(status, holdsPlan));
    }
}
