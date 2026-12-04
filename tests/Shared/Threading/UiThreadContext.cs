using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Tests.Shared;

/// <summary>
/// A single-threaded <see cref="SynchronizationContext"/> like a UI dispatcher: everything posted to it runs, in order,
/// on its own thread. Code started through <see cref="RunAsync{T}"/> captures it, so a test can tell whether work
/// resumes on the "UI thread" (<see cref="ThreadId"/>) or leaves it.
/// </summary>
internal sealed class UiThreadContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;

    public UiThreadContext()
    {
        _thread = new Thread(Pump) { IsBackground = true, Name = "Test UI thread" };
        _thread.Start();
    }

    public int ThreadId => _thread.ManagedThreadId;

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("The test UI context only queues work.");

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Starts <paramref name="body"/> on the context's thread, as a UI event handler would.</summary>
    public Task<T> RunAsync<T>(Func<Task<T>> body)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try
            {
                done.SetResult(await body());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, null);
        return done.Task;
    }

    public void Dispose() => _queue.CompleteAdding();

    private void Pump()
    {
        SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable()) callback(state);
    }
}
