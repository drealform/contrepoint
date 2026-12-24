using System;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class DebouncedSaveTests
{
    [Fact]
    public async Task A_burst_of_changes_is_saved_once()
    {
        int saves = 0;
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var saver = new DebouncedSave(() =>
        {
            Interlocked.Increment(ref saves);
            saved.TrySetResult();
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(200), _ => { }); // long enough that a stalled test thread still finishes the burst

        saver.Schedule();
        saver.Schedule();
        saver.Schedule();

        // Wait for the save itself, not a fixed time: a loaded machine may fire the timer late.
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await saver.FlushAsync(); // nothing pending: waits for any save still running

        // The two earlier waits were cancelled when the next change came, so they can never save.
        Assert.Equal(1, Volatile.Read(ref saves));
    }

    [Fact]
    public async Task Flush_saves_now_and_discard_drops_the_change()
    {
        int saves = 0;
        using var saver = new DebouncedSave(() => { saves++; return Task.CompletedTask; }, TimeSpan.FromSeconds(10), _ => { });

        saver.Schedule();
        await saver.FlushAsync();
        saver.Schedule();
        await saver.DiscardPendingAsync();

        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task A_failing_save_reports_instead_of_throwing()
    {
        Exception? reported = null;
        using var saver = new DebouncedSave(() => throw new InvalidOperationException("disk full"), TimeSpan.FromSeconds(10), ex => reported = ex);

        saver.Schedule();
        await saver.FlushAsync();

        Assert.Equal("disk full", reported?.Message);
    }

    [Fact]
    public async Task A_save_never_starts_after_DiscardPendingAsync_has_returned()
    {
        const int iterations = 500;
        var discarded = new int[iterations];
        int violations = 0;
        int escaped = 0;
        var savers = new DebouncedSave[iterations];

        for (int i = 0; i < iterations; i++)
        {
            int index = i;
            savers[i] = new DebouncedSave(() =>
            {
                if (Volatile.Read(ref discarded[index]) == 1) Interlocked.Increment(ref violations);
                return Task.CompletedTask;
            }, TimeSpan.FromMilliseconds(1), _ => { });

            savers[i].Schedule();
            // Land the discard around the moment the 1 ms wait ends, on a different thread than the timer.
            await Task.Run(async () =>
            {
                Thread.SpinWait(index % 7 * 2000);
                try { await savers[index].DiscardPendingAsync(); }
                catch { Interlocked.Increment(ref escaped); }
                Volatile.Write(ref discarded[index], 1);
            });
        }

        await Task.Delay(100); // a wrongly started save would run in this time
        foreach (var saver in savers) saver.Dispose();

        Assert.Equal(0, Volatile.Read(ref escaped));
        Assert.Equal(0, Volatile.Read(ref violations));
    }

    [Fact]
    public async Task Flush_saves_a_pending_change_once_and_waits_for_it()
    {
        int saves = 0;
        bool finished = false;
        using var saver = new DebouncedSave(async () =>
        {
            Interlocked.Increment(ref saves);
            await Task.Delay(50);
            finished = true;
        }, TimeSpan.FromSeconds(10), _ => { });

        saver.Schedule();
        await saver.FlushAsync();

        Assert.True(finished);
        Assert.Equal(1, saves);
        await saver.FlushAsync(); // nothing pending any more
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task Discard_waits_for_a_running_save_without_cancelling_it()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool finished = false;
        using var saver = new DebouncedSave(async () =>
        {
            entered.TrySetResult();
            await release.Task;
            finished = true;
        }, TimeSpan.FromMilliseconds(1), _ => { });

        saver.Schedule();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var discard = Task.Run(() => saver.DiscardPendingAsync());
        await Task.Delay(50);
        Assert.False(discard.IsCompleted); // still waiting for the save

        release.SetResult();
        await discard.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(finished);
    }

    [Fact]
    public async Task Schedule_discard_and_flush_from_many_threads_never_throw_or_overlap_saves()
    {
        int running = 0, maxRunning = 0, exceptions = 0, saves = 0;
        using var saver = new DebouncedSave(async () =>
        {
            int now = Interlocked.Increment(ref running);
            int seen;
            while (now > (seen = Volatile.Read(ref maxRunning)) && Interlocked.CompareExchange(ref maxRunning, now, seen) != seen) { }
            Interlocked.Increment(ref saves);
            await Task.Yield();
            Interlocked.Decrement(ref running);
        }, TimeSpan.FromMilliseconds(1), _ => Interlocked.Increment(ref exceptions));

        // Half a second, and on a busy machine until one save got through between the discards.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool GoOn() => clock.ElapsedMilliseconds < 500 || (Volatile.Read(ref saves) == 0 && clock.Elapsed < TimeSpan.FromSeconds(20));
        var workers = new Task[6];
        for (int w = 0; w < workers.Length; w++)
        {
            int id = w;
            workers[w] = Task.Run(async () =>
            {
                var rng = new Random(id);
                while (GoOn())
                {
                    try
                    {
                        switch (rng.Next(3))
                        {
                            case 0: saver.Schedule(); break;
                            case 1: await saver.DiscardPendingAsync(); break;
                            default: await saver.FlushAsync(); break;
                        }
                    }
                    catch { Interlocked.Increment(ref exceptions); }
                }
            });
        }

        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(30));
        await saver.FlushAsync();

        Assert.Equal(0, Volatile.Read(ref exceptions));
        Assert.True(Volatile.Read(ref saves) > 0);
        Assert.Equal(1, Volatile.Read(ref maxRunning));
    }

    [Fact]
    public async Task Discard_and_flush_wait_for_an_earlier_save_that_is_still_unfinished_when_a_newer_one_finishes()
    {
        using var saver = new DebouncedSave(() => Task.CompletedTask, TimeSpan.FromSeconds(10), _ => { });

        // An earlier save recorded as running whose turn at the gate has not come: the gate does not hand saves out in
        // order, so a newer one can start and finish before it. (Set directly: the order cannot be forced through the gate.)
        var earlierSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(DebouncedSave).GetField("_running", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(saver, earlierSave.Task);

        saver.Schedule();
        var flush = Task.Run(() => saver.FlushAsync()); // starts the newer save, which finishes at once
        await Task.Delay(100);
        Assert.False(flush.IsCompleted); // the earlier save is still waiting

        saver.Schedule();
        var discard = Task.Run(() => saver.DiscardPendingAsync());
        await Task.Delay(100);
        Assert.False(discard.IsCompleted);

        earlierSave.SetResult();
        await Task.WhenAll(flush, discard).WaitAsync(TimeSpan.FromSeconds(30));
    }
}
