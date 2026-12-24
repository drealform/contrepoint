using System.Collections.Concurrent;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Terminal;

/// <summary>
/// The terminal's UI thread: one queue, run by <see cref="Run"/> on the program's main thread. Awaits started there come
/// back to it, as the shared view models expect.
/// </summary>
public sealed class TerminalDispatcher : SynchronizationContext, IUiDispatcher
{
    private readonly BlockingCollection<Action> _queue = new();
    private int _threadId;

    private bool IsUiThread => Environment.CurrentManagedThreadId == _threadId;

    /// <summary>Runs <paramref name="main"/> and everything posted meanwhile on this thread, until it completes.</summary>
    public int Run(Func<Task<int>> main)
    {
        _threadId = Environment.CurrentManagedThreadId;
        SetSynchronizationContext(this);
        var task = main();
        task.ContinueWith(_ => _queue.CompleteAdding(), TaskScheduler.Default);
        foreach (var action in _queue.GetConsumingEnumerable())
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "[Terminal] A UI action failed.");
            }
        }
        return task.GetAwaiter().GetResult();
    }

    public override void Post(SendOrPostCallback d, object? state) => Enqueue(() => d(state));

    public override void Send(SendOrPostCallback d, object? state) => Invoke(() => d(state));

    public override SynchronizationContext CreateCopy() => this;

    public void Enqueue(Action action)
    {
        try
        {
            _queue.Add(action);
        }
        catch (InvalidOperationException)
        {
            // The program is over: nothing is left to run it on.
        }
    }

    public void Invoke(Action action)
    {
        if (IsUiThread) action();
        else if (!_queue.IsAddingCompleted) BlockingMainThreadCall.Run(action, Enqueue, BlockingMainThreadCall.DefaultTimeout);
    }

    public T Invoke<T>(Func<T> callback) =>
        IsUiThread ? callback() : BlockingMainThreadCall.Run(callback, Enqueue, BlockingMainThreadCall.DefaultTimeout);

    public Task InvokeAsync(Action action) => InvokeAsync(() =>
    {
        action();
        return true;
    });

    public Task<T> InvokeAsync<T>(Func<T> callback)
    {
        if (IsUiThread) return Task.FromResult(callback());
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try
            {
                result.SetResult(callback());
            }
            catch (Exception ex)
            {
                result.SetException(ex);
            }
        });
        return result.Task;
    }
}
