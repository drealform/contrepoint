using WonderBuild.Presentation.Architecture;

namespace WonderBuild.Architecture.Tests.Presentation;

public sealed class WriteMarkTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 21, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_write_counts_once_and_only_a_later_one_counts_again()
    {
        var mark = new WriteMark();

        Assert.True(mark.TryAdvance(Now));
        Assert.False(mark.TryAdvance(Now));
        Assert.False(mark.TryAdvance(Now.AddMinutes(-5)));
        Assert.True(mark.TryAdvance(Now.AddSeconds(1)));
    }

    [Fact]
    public void After_a_reset_a_write_older_than_a_future_stamp_counts_again()
    {
        // Workspace A held a file stamped a year ahead (a drive with another clock); workspace B's writes are of today.
        var mark = new WriteMark();
        Assert.True(mark.TryAdvance(Now.AddYears(1)));
        Assert.False(mark.TryAdvance(Now));

        mark.Reset(); // the editor linked workspace B

        Assert.True(mark.TryAdvance(Now));
    }
}
