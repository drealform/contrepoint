using System;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Editing;

/// <summary>
/// One edit command's permission to change the editor or a file. A command calls <see cref="TryCommit"/> once, right
/// before its edit; false means its time limit has passed and it must end without changing anything. Anything the
/// command changes before it commits (disarming, showing the file, reloading a stale buffer) is checked with
/// <see cref="IsLive"/> right before, and again after every wait: past the limit the next command may be running.
/// </summary>
public sealed class EditTicket
{
    private readonly DateTime _deadline;
    private readonly Func<DateTime> _now;
    private int _committed;

    public EditTicket(DateTime deadline, Func<DateTime> now, bool committed = false)
    {
        _deadline = deadline;
        _now = now;
        _committed = committed ? 1 : 0;
    }

    public static EditTicket Unlimited() => new(DateTime.MaxValue, () => DateTime.UtcNow);

    public bool IsCommitted => Volatile.Read(ref _committed) == 1;

    /// <summary>True while the command may still change the editor: it has committed, or its time limit has not passed.</summary>
    public bool IsLive => IsCommitted || _now() <= _deadline;

    public bool TryCommit()
    {
        if (IsCommitted) return true;
        if (_now() > _deadline) return false;
        return Interlocked.CompareExchange(ref _committed, 1, 0) == 0 || IsCommitted;
    }
}

/// <summary>
/// Runs the commands that change the editor one at a time, in arrival order (docs/hands-protocol.md, "Edit commands
/// run one at a time" and "Time limit"). The next command starts when the running one has ended, or when the running
/// one's time limit passed before it committed: it can then no longer change anything.
/// </summary>
public sealed class EditQueue
{
    /// <summary>The time an edit command may take, from its arrival, to reach its edit (EDIT_TIME_LIMIT_MS in VS Code Hands).</summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _limit;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;

    public EditQueue(TimeSpan? limit = null, Func<DateTime>? now = null)
    {
        _limit = limit ?? DefaultLimit;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <param name="abortable">The command calls TryCommit before its first change; otherwise it is committed from the start.</param>
    public Task<T> RunAsync<T>(Func<EditTicket, Task<T>> command, bool abortable)
    {
        DateTime deadline = _now() + _limit;
        var slot = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_gate)
        {
            previous = _tail;
            _tail = previous.ContinueWith(_ => slot.Task, TaskScheduler.Default).Unwrap();
        }
        return RunAfterAsync(previous, slot, deadline, command, abortable);
    }

    private async Task<T> RunAfterAsync<T>(Task previous, TaskCompletionSource<bool> slot, DateTime deadline, Func<EditTicket, Task<T>> command, bool abortable)
    {
        await previous.ConfigureAwait(false);
        var ticket = new EditTicket(deadline, _now, committed: !abortable);
        Timer? timer = null;
        if (abortable)
        {
            TimeSpan wait = deadline - _now();
            timer = new Timer(_ => { if (!ticket.IsCommitted) slot.TrySetResult(true); }, null,
                wait < TimeSpan.Zero ? TimeSpan.Zero : wait + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        }

        try
        {
            return await command(ticket).ConfigureAwait(false);
        }
        finally
        {
            timer?.Dispose();
            slot.TrySetResult(true);
        }
    }
}
