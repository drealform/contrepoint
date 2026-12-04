using System;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfUiDispatcher : IUiDispatcher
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

        var dispatcher = Application.Current?.Dispatcher;
        if (_isShuttingDown || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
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

        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.Invoke(action);
    }

    public T Invoke<T>(Func<T> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var dispatcher = Application.Current?.Dispatcher;
        if (_isShuttingDown || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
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

        if (dispatcher.CheckAccess())
        {
            return callback();
        }

        return dispatcher.Invoke(callback);
    }

    public Task InvokeAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var dispatcher = Application.Current?.Dispatcher;
        if (_isShuttingDown || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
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

        if (dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action).Task;
    }

    public Task<T> InvokeAsync<T>(Func<T> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var dispatcher = Application.Current?.Dispatcher;
        if (_isShuttingDown || dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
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

        if (dispatcher.CheckAccess())
        {
            return Task.FromResult(callback());
        }

        return dispatcher.InvokeAsync(callback).Task;
    }
}
