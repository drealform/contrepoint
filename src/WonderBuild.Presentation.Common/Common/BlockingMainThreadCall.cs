using System;
using System.Threading.Tasks;

namespace WonderBuild.Presentation.Common;

/// <summary>
/// Runs work on a UI main thread from another thread and waits for it, as WPF's Dispatcher.Invoke does, for hosts whose
/// only primitive is "queue this for the main thread" (Godot's CallDeferred). The wait is bounded: if the main thread
/// never gets to the work (it is blocked, or the app is shutting down), the caller is released instead of hanging.
/// </summary>
public static class BlockingMainThreadCall
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Queues <paramref name="action"/> with <paramref name="schedule"/> and waits for it. Returns false when it did not
    /// finish within <paramref name="timeout"/>; it still runs later if the main thread gets to it. An exception thrown by
    /// the action is rethrown here, as Dispatcher.Invoke does.
    /// </summary>
    public static bool Run(Action action, Action<Action> schedule, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(schedule);

        var done = Schedule(() =>
        {
            action();
            return true;
        }, schedule);

        return Finished(done, timeout);
    }

    /// <summary>
    /// Queues <paramref name="callback"/> and waits for its result. Throws <see cref="TimeoutException"/> when it did not
    /// finish within <paramref name="timeout"/>, since there is no result to return.
    /// </summary>
    public static T Run<T>(Func<T> callback, Action<Action> schedule, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentNullException.ThrowIfNull(schedule);

        var done = Schedule(callback, schedule);
        if (!Finished(done, timeout))
        {
            throw new TimeoutException($"The main thread did not run the call within {timeout.TotalSeconds:0.#}s.");
        }

        return done.Result;
    }

    private static Task<T> Schedule<T>(Func<T> callback, Action<Action> schedule)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        schedule(() =>
        {
            try
            {
                tcs.TrySetResult(callback());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>Waits up to the timeout; a failure in the work surfaces as its own exception, not an AggregateException.</summary>
    private static bool Finished<T>(Task<T> task, TimeSpan timeout)
    {
        try
        {
            return task.Wait(timeout);
        }
        catch (AggregateException)
        {
            task.GetAwaiter().GetResult();
            throw;
        }
    }
}
