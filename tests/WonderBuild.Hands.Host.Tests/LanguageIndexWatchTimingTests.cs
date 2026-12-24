using WonderBuild.Core.Ipc;
using WonderBuild.Hands.Host.Workspace;

namespace WonderBuild.Hands.Host.Tests;

// Test classes run in parallel. A test that waits for the language-index watch's real timer joins this collection,
// which runs after the others, alone: the timer's callback and the checks' continuations run on the thread pool, which
// the other test classes can keep busy for seconds (a Windows runner, 2026-12-19: a 1-second recheck had not come after
// 10 s while every test assembly ran at once).
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageIndexTimerCollection
{
    public const string Name = "LanguageIndexTimer";
}

/// <summary>The language-index watch's rechecks on its real timer (<see cref="LanguageIndexWatch"/>).</summary>
[Collection(LanguageIndexTimerCollection.Name)]
public sealed class LanguageIndexWatchTimingTests
{
    private static readonly LanguageIndexStatusPayload Complete = new("csharp", 2, Array.Empty<string>());

    [Fact]
    public async Task A_recheck_asked_for_while_a_check_runs_comes_soon_after_it()
    {
        int checks = 0;
        var firstRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watch = new LanguageIndexWatch(
            async _ =>
            {
                if (Interlocked.Increment(ref checks) == 1)
                {
                    firstRunning.TrySetResult();
                    await releaseFirst.Task;
                }
                else
                {
                    second.TrySetResult();
                }
                return Complete;
            },
            _ => firstReported.TrySetResult(), (_, _) => Task.CompletedTask, _ => { },
            new LanguageIndexTiming(TimeSpan.Zero, TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        watch.Start();
        await firstRunning.Task.WaitAsync(TimeSpan.FromSeconds(30));

        watch.RecheckSoon(); // a lookup found nothing while the check runs
        releaseFirst.TrySetResult();

        // The first check reports, then schedules the next one: soon, for the recheck asked for, not after the hour.
        // Waited for step by step, so a slow step is named by the line that fails.
        await firstReported.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await second.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
