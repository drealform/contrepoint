using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace WonderBuild.Presentation.Common;

public class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => _execute();

    public event EventHandler? CanExecuteChanged;

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private readonly Func<bool>? _canExecute;
    private bool _isExecuting;

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter) => !_isExecuting && (_canExecute?.Invoke() ?? true);

    public async Task ExecuteAsync()
    {
        _isExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await _execute();
        }
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// ICommand.Execute cannot return a Task, so failures are caught here and reported instead of escaping an async void
    /// (which would crash the process). Callers that await ExecuteAsync still receive the exception.
    /// </summary>
    public async void Execute(object? parameter)
    {
        try
        {
            await ExecuteAsync();
        }
        catch (Exception ex) when (CommandErrors.TryReport(ex))
        {
        }
    }

    public event EventHandler? CanExecuteChanged;

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public class AsyncRelayCommand<T> : ICommand
{
    private readonly Func<T?, Task> _execute;
    private readonly Func<T?, bool>? _canExecute;
    private bool _isExecuting;

    public AsyncRelayCommand(Func<T?, Task> execute, Func<T?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter)
    {
        if (_isExecuting) return false;
        if (_canExecute == null) return true;
        return parameter is T typedParam ? _canExecute(typedParam) : _canExecute(default);
    }

    public async Task ExecuteAsync(T? parameter = default)
    {
        _isExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await _execute(parameter);
        }
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    /// <inheritdoc cref="AsyncRelayCommand.Execute"/>
    public async void Execute(object? parameter)
    {
        T? typedParam = parameter is T p ? p : default;
        try
        {
            await ExecuteAsync(typedParam);
        }
        catch (Exception ex) when (CommandErrors.TryReport(ex))
        {
        }
    }

    public event EventHandler? CanExecuteChanged;

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public class RelayCommand<T> : ICommand
{
    private readonly Action<T?> _execute;
    private readonly Func<T?, bool>? _canExecute;

    public RelayCommand(Action<T?> execute, Func<T?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public bool CanExecute(object? parameter)
    {
        if (_canExecute == null) return true;
        return parameter is T typedParam ? _canExecute(typedParam) : _canExecute(default);
    }

    public void Execute(object? parameter)
    {
        T? typedParam = parameter is T p ? p : default;
        _execute(typedParam);
    }

    public event EventHandler? CanExecuteChanged;

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// Where exceptions from async commands go. The host sets <see cref="UnhandledError"/> at startup; without a handler an
/// exception is not swallowed and propagates as before. Cancellation is not an error and is dropped.
/// </summary>
public static class CommandErrors
{
    public static Action<Exception>? UnhandledError { get; set; }

    internal static bool TryReport(Exception ex)
    {
        if (ex is OperationCanceledException) return true;
        var handler = UnhandledError;
        if (handler == null) return false;
        handler(ex);
        return true;
    }
}
