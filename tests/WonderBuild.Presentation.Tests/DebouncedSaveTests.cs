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
        }, TimeSpan.FromMilliseconds(30), _ => { });

        saver.Schedule();
        saver.Schedule();
        saver.Schedule();

        // Wait for the save itself, not a fixed time: a loaded machine may fire the timer late.
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(1));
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
}
