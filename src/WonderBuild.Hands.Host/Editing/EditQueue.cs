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
/// <remarks>
/// INVARIANT: the ticket is Pending, then either Committed or Expired, never both, and it never leaves either. The
/// command (<see cref="TryCommit"/>) and the queue's expiry (<see cref="TryExpire"/>) each move it with one
/// compare-and-swap on the same field, so a command that committed holds its slot to the end, and one whose slot was
/// released can no longer commit. Two separate checks (a time comparison, then a flag) let both win when the expiry
/// fired between them, and two edits ran at once.
/// </remarks>
public sealed class EditTicket
{
    private const int Pending = 0;
    private const int Committed = 1;
    private const int Expired = 2;

    private readonly TimeSpan _deadline;
    private readonly HostClock _clock;
    private int _state;

    /// <param name="deadline">On <paramref name="clock"/>, which never goes back: a wall-clock step back cannot move
    /// the limit while the queue's expiry, on the same clock, has already released the slot.</param>
    public EditTicket(TimeSpan deadline, HostClock clock, bool committed = false)
    {
        _deadline = deadline;
        _clock = clock;
        _state = committed ? Committed : Pending;
    }

    public static EditTicket Unlimited() => new(TimeSpan.MaxValue, HostClock.System);

    public bool IsCommitted => Volatile.Read(ref _state) == Committed;

    /// <summary>True while the command may still change the editor: it has committed, or its time limit has not passed.</summary>
    public bool IsLive
    {
        get
        {
            int state = Volatile.Read(ref _state);
            if (state != Pending) return state == Committed;
            return !PastDeadline() || Volatile.Read(ref _state) == Committed;
        }
    }

    public bool TryCommit()
    {
        if (PastDeadline()) return Volatile.Read(ref _state) == Committed;
        int was = Interlocked.CompareExchange(ref _state, Committed, Pending);
        return was == Pending || was == Committed;
    }

    /// <summary>
    /// Ends the ticket's time unless it has committed: true when it is now expired (by this call or an earlier one),
    /// and its slot may go to the next command.
    /// </summary>
    internal bool TryExpire()
    {
        int was = Interlocked.CompareExchange(ref _state, Expired, Pending);
        return was == Pending || was == Expired;
    }

    /// <summary>Past the limit: expired for good (unless it committed first), so a later check cannot say otherwise.</summary>
    private bool PastDeadline()
    {
        if (_clock.Now <= _deadline) return Volatile.Read(ref _state) == Expired;
        TryExpire();
        return true;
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
    private readonly HostClock _clock;
    private readonly object _gate = new();
    private Task _tail = Task.CompletedTask;

    /// <param name="clock">The deadline and its expiry both run on it (default <see cref="HostClock.System"/>, which
    /// never goes back); a test passes its own.</param>
    public EditQueue(TimeSpan? limit = null, HostClock? clock = null)
    {
        _limit = limit ?? DefaultLimit;
        _clock = clock ?? HostClock.System;
    }

    /// <param name="abortable">The command calls TryCommit before its first change; otherwise it is committed from the start.</param>
    public Task<T> RunAsync<T>(Func<EditTicket, Task<T>> command, bool abortable)
    {
        TimeSpan deadline = _clock.Now + _limit;
        var slot = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_gate)
        {
            previous = _tail;
            _tail = previous.ContinueWith(_ => slot.Task, TaskScheduler.Default).Unwrap();
        }
        return RunAfterAsync(previous, slot, deadline, command, abortable);
    }

    private async Task<T> RunAfterAsync<T>(Task previous, TaskCompletionSource<bool> slot, TimeSpan deadline, Func<EditTicket, Task<T>> command, bool abortable)
    {
        await previous.ConfigureAwait(false);
        var ticket = new EditTicket(deadline, _clock, committed: !abortable);
        CancellationTokenSource? expiry = null;
        CancellationTokenRegistration release = default;
        if (abortable)
        {
            // The slot goes to the next command only through TryExpire, which a commit that came first refuses.
            TimeSpan wait = deadline - _clock.Now;
            if (wait <= TimeSpan.Zero)
            {
                if (ticket.TryExpire()) slot.TrySetResult(true);
            }
            else
            {
                expiry = _clock.CancelAfter(wait + TimeSpan.FromMilliseconds(1));
                release = expiry.Token.Register(() => { if (ticket.TryExpire()) slot.TrySetResult(true); });
            }
        }

        try
        {
            return await command(ticket).ConfigureAwait(false);
        }
        finally
        {
            release.Dispose();
            expiry?.Dispose();
            slot.TrySetResult(true);
        }
    }
}
