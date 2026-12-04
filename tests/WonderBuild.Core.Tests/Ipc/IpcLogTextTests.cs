using WonderBuild.Core.Ipc;

namespace WonderBuild.Core.Tests.Ipc;

public sealed class IpcLogTextTests
{
    [Fact]
    public void Preview_KeepsTextAtOrUnderTheLimit()
    {
        string text = new('a', 1024);

        Assert.Same(text, IpcLogText.Preview(text, 1024));
    }

    [Fact]
    public void Preview_CutsLongTextAndSaysHowManyCharsWereLeftOut()
    {
        string text = new string('a', 1024) + new string('b', 2000);

        string preview = IpcLogText.Preview(text, IpcLogText.PreviewChars);

        Assert.Equal(new string('a', 1024) + "…(+2000 chars)", preview);
    }

    [Fact]
    public void Preview_DoesNotSplitASurrogatePair()
    {
        string text = "ab\U0001F600cd";

        string preview = IpcLogText.Preview(text, 3);

        Assert.Equal("ab…(+4 chars)", preview);
    }
}
