using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class BlockingMainThreadCallTests : IDisposable
{
    /// <summary>A stand-in main thread that runs queued work in order, like Godot's deferred calls.</summary>
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _mainThread;

    public BlockingMainThreadCallTests()
    {
        _mainThread = new Thread(() =>
        {
            foreach (var work in _queue.GetConsumingEnumerable()) work();
        }) { IsBackground = true };
        _mainThread.Start();
    }

    public void Dispose() => _queue.CompleteAdding();

    private void Schedule(Action work) => _queue.Add(work);

    [Fact]
    public void Run_ReturnsOnlyAfterTheWorkRan()
    {
        int ranOn = -1;

        bool finished = BlockingMainThreadCall.Run(() => { ranOn = Environment.CurrentManagedThreadId; }, Schedule, TimeSpan.FromSeconds(5));

        Assert.True(finished);
        Assert.Equal(_mainThread.ManagedThreadId, ranOn);
    }

    [Fact]
    public void RunWithResult_ReturnsTheMainThreadsResult()
    {
        Assert.Equal(42, BlockingMainThreadCall.Run(() => 42, Schedule, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void AnExceptionInTheWork_ReachesTheCallerUnwrapped()
    {
        Assert.Throws<InvalidOperationException>(() =>
            BlockingMainThreadCall.Run(() => throw new InvalidOperationException("boom"), Schedule, TimeSpan.FromSeconds(5)));
        Assert.Throws<InvalidOperationException>(() =>
            BlockingMainThreadCall.Run<int>(() => throw new InvalidOperationException("boom"), Schedule, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void AMainThreadThatNeverRunsTheWork_ReleasesTheCaller()
    {
        static void Never(Action _) { }

        var started = DateTime.UtcNow;
        Assert.False(BlockingMainThreadCall.Run(() => { }, Never, TimeSpan.FromMilliseconds(100)));
        Assert.Throws<TimeoutException>(() => BlockingMainThreadCall.Run(() => 1, Never, TimeSpan.FromMilliseconds(100)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CallsFromSeveralThreads_EachRunExactlyOnceOnTheMainThread()
    {
        int count = 0;

        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
            BlockingMainThreadCall.Run(() => { count++; }, Schedule, TimeSpan.FromSeconds(5)))));

        Assert.Equal(20, count);
    }
}
