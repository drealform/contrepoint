using System;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;

namespace WonderBuild.Brain.Godot.Adapters;

public sealed class GodotUiDispatcher : IUiDispatcher
{
    private static volatile bool _isShuttingDown;

    public static bool IsShuttingDown
    {
        get => _isShuttingDown;
        set => _isShuttingDown = value;
    }

    public void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (_isShuttingDown)
        {
            try
            {
                action();
            }
            catch
            {
                // Suppress UI-thread affinity exceptions during process teardown
            }
            return;
        }

        if (OS.GetMainThreadId() == OS.GetThreadCallerId())
        {
            action();
            return;
        }

        // Shared code relies on Invoke having run when it returns (as on WPF), so a call from another thread waits for
        // the main thread, but never indefinitely.
        if (!BlockingMainThreadCall.Run(action, ScheduleOnMainThread, BlockingMainThreadCall.DefaultTimeout))
        {
            Serilog.Log.Error("[GodotUiDispatcher] The main thread did not run a call within {Seconds}s; continuing without waiting (it runs later).",
                BlockingMainThreadCall.DefaultTimeout.TotalSeconds);
        }
    }

    private static void ScheduleOnMainThread(Action work) => Callable.From(work).CallDeferred();

    public T Invoke<T>(Func<T> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (_isShuttingDown)
        {
            try
            {
                return callback();
            }
            catch
            {
                return default!;
            }
        }

        if (OS.GetMainThreadId() == OS.GetThreadCallerId())
        {
            return callback();
        }

        // Waits for the main thread, but never indefinitely: a timeout throws, since there is no result to return.
        return BlockingMainThreadCall.Run(callback, ScheduleOnMainThread, BlockingMainThreadCall.DefaultTimeout);
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (_isShuttingDown)
        {
            try
            {
                action();
            }
            catch
            {
                // Suppress UI-thread affinity exceptions during process teardown
            }
            return Task.CompletedTask;
        }

        if (OS.GetMainThreadId() == OS.GetThreadCallerId())
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource();
        Callable.From(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }).CallDeferred();

        return tcs.Task;
    }

    public Task<T> InvokeAsync<T>(Func<T> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        if (_isShuttingDown)
        {
            try
            {
                return Task.FromResult(callback());
            }
            catch
            {
                return Task.FromResult<T>(default!);
            }
        }

        if (OS.GetMainThreadId() == OS.GetThreadCallerId())
        {
            return Task.FromResult(callback());
        }

        var tcs = new TaskCompletionSource<T>();
        Callable.From(() =>
        {
            try
            {
                tcs.SetResult(callback());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        }).CallDeferred();

        return tcs.Task;
    }
}
