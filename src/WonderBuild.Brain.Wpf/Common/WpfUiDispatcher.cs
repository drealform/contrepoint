using System;
using System.Threading.Tasks;
using System.Windows;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfUiDispatcher : IUiDispatcher
{
    private static volatile bool _isShuttingDown;

    /// <summary>
    /// INVARIANT: once shutdown has started, UI work (an Action) asked for from another thread is skipped, not run there.
    /// Run on the calling pool thread it threw on every close (Application.Windows, CanExecuteChanged: "a different thread
    /// owns it"; 1.0.3 item 3): a dialog or a button state after the windows are going has nothing to show. A read (a
    /// Func) still runs inline as before: the plan draft's last save reads its record that way while the app closes
    /// (MainWindowViewModel.DisposeAsync → Plan.FlushAsync), and a read that touches a window still throws into its
    /// catch and returns the default. Work asked for on the UI thread, or with no dispatcher left, always runs.
    /// </summary>
    private static bool SkipDuringShutdown(System.Windows.Threading.Dispatcher? dispatcher, Delegate work)
    {
        if (dispatcher == null || dispatcher.CheckAccess()) return false;
        Serilog.Log.Debug("[UiDispatcher] Shutting down: skipped UI work from a background thread ({Method}).",
            $"{work.Method.DeclaringType?.Name}.{work.Method.Name}");
        return true;
    }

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
            if (SkipDuringShutdown(dispatcher, action)) return;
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
            if (SkipDuringShutdown(dispatcher, action)) return Task.CompletedTask;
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
