using System.Diagnostics;
using WonderBuild.Core.History;
using WonderBuild.Persistence.LiteDb;

namespace WonderBuild.Core.Tests.History;

/// <summary>The history file while another program locks it: the UI thread goes on, and a normal call is still done when it returns.</summary>
public sealed class LockedHistoryTests : IDisposable
{
    private static readonly TimeSpan HeldFor = TimeSpan.FromSeconds(3);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "WonderBuildLockedHistory_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    /// <summary>Runs <paramref name="call"/> as a UI thread does: with a synchronization context, which nothing here may need.</summary>
    private static (Task Call, TimeSpan Blocked) FromUi(Func<Task> call)
    {
        var before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        try
        {
            var watch = Stopwatch.StartNew();
            var task = call();
            return (task, watch.Elapsed);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    /// <summary>With the file and its log locked (a backup, a virus scanner), LiteDB holds a save until they are free.</summary>
    [Fact]
    public async Task A_save_from_the_ui_does_not_wait_for_a_locked_file()
    {
        if (!OperatingSystem.IsWindows()) return; // elsewhere a file lock does not stop a write

        string path = Path.Combine(_folder, "history.db");
        await using var history = (LiteDbSessionRepository)LiteDbSessionRepository.OpenOrCreate(path);
        await history.SaveSessionAsync(Session("first"));

        var locked = new[] { path, Path.Combine(_folder, "history-log.db") }
            .Select(f => new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)).ToList();
        foreach (var file in locked) file.Lock(0, long.MaxValue);
        // Freed by another thread: a call that holds this one would never let it get there.
        var freed = Task.Run(async () =>
        {
            await Task.Delay(HeldFor);
            foreach (var file in locked) file.Dispose();
        });
        var (call, blocked) = FromUi(() => history.SaveSessionAsync(Session("second")));
        bool wasStuck = !call.IsCompleted;
        await freed;

        Assert.True(blocked < HeldFor / 2, $"The UI thread was held for {blocked.TotalMilliseconds:0} ms.");
        Assert.True(wasStuck, "The lock did not hold up the call, so this test shows nothing.");
        // LiteDB gives up on the file; the caller is told, and history says so (SessionHistoryService.SaveFailed).
        await Assert.ThrowsAsync<IOException>(() => call.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task A_normal_call_from_the_ui_is_done_when_it_returns()
    {
        using var gate = new DatabaseGate();
        int uiThread = Environment.CurrentManagedThreadId, workThread = 0;

        var (call, _) = FromUi(() => gate.RunAsync(() => { workThread = Environment.CurrentManagedThreadId; }, default));

        Assert.True(call.IsCompletedSuccessfully);
        Assert.NotEqual(uiThread, workThread);
        await call;
    }

    [Fact]
    public async Task Calls_behind_a_stuck_one_do_not_wait_and_keep_their_order()
    {
        using var gate = new DatabaseGate();
        using var free = new ManualResetEventSlim();
        var done = new List<string>();

        var (stuck, _) = FromUi(() => gate.RunAsync(() => { free.Wait(HeldFor); done.Add("stuck"); }, default));
        var (second, secondBlocked) = FromUi(() => gate.RunAsync(() => done.Add("second"), default));
        var (third, _) = FromUi(() => gate.RunAsync<int>(() => throw new IOException("the file is gone"), default));
        Assert.False(stuck.IsCompleted || second.IsCompleted || third.IsCompleted);
        Assert.True(secondBlocked < DatabaseGate.UiWait);

        free.Set();
        await second;
        Assert.Equal(["stuck", "second"], done);
        // A failed call reports its error to the caller and lets the next one in.
        await Assert.ThrowsAsync<IOException>(() => third);
        await gate.RunAsync(() => done.Add("after"), default);
        Assert.Equal("after", done[^1]);
    }

    private static SessionRecord Session(string title) => new(Guid.NewGuid(), title, "k", null, DateTime.UtcNow, DateTime.UtcNow, 0, null, 1,
        SessionTokenTotals.Empty, SessionContextState.Empty);
}
