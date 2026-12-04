using WonderBuild.Core.Logging;

namespace WonderBuild.Core.Tests.Logging;

public sealed class StartupTimelineTests
{
    private long _nowMs = 1000;
    private readonly List<string> _lines = new();

    private StartupTimeline.Recorder CreateRecorder() => new(() => _nowMs, _lines.Add);

    [Fact]
    public void Format_ShowsTotalAndStepMilliseconds()
    {
        Assert.Equal("[Startup] ApplyTheme +120 ms (step 15 ms)", StartupTimeline.Format("ApplyTheme", 120, 15));
        Assert.Equal("[Startup] logger init +0 ms (step 0 ms), on battery", StartupTimeline.Format("logger init", 0, 0, "on battery"));
    }

    [Fact]
    public void Mark_MeasuresTheStepFromThePreviousMark()
    {
        var recorder = CreateRecorder();
        recorder.Start("logger init", "on power");
        _nowMs += 40;
        recorder.Mark("instance lock");
        _nowMs += 260;
        recorder.Mark("BuildServiceProvider");

        Assert.Equal(new[]
        {
            "[Startup] logger init +0 ms (step 0 ms), on power",
            "[Startup] instance lock +40 ms (step 40 ms)",
            "[Startup] BuildServiceProvider +300 ms (step 260 ms)",
        }, _lines);
    }

    [Fact]
    public void Marks_BeforeStartAndAfterFinish_AreIgnored()
    {
        var recorder = CreateRecorder();
        recorder.Mark("too early");
        recorder.Start("logger init");
        _nowMs += 10;
        recorder.Finish("done");
        _nowMs += 10;
        recorder.Mark("too late");
        recorder.Finish("again");
        recorder.Start("restart");

        Assert.Equal(new[]
        {
            "[Startup] logger init +0 ms (step 0 ms)",
            "[Startup] done +10 ms (step 10 ms)",
        }, _lines);
    }

    [Fact]
    public async Task Marks_FromManyThreads_KeepEveryLine()
    {
        long clock = 0;
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var recorder = new StartupTimeline.Recorder(() => Interlocked.Increment(ref clock), lines.Enqueue);
        recorder.Start("logger init");

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (int i = 0; i < 50; i++) recorder.Mark($"t{t}");
        })));

        Assert.Equal(1 + 8 * 50, lines.Count);
    }
}
