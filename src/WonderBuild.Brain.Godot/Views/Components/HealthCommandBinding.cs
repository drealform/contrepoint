using System;
using System.Windows.Input;
using Godot;

namespace WonderBuild.Brain.Godot.Views.Components;

/// <summary>
/// Mirrors an <see cref="ICommand"/>'s CanExecute state onto a Godot button's Disabled flag
/// (WPF Command binding parity, e.g. async commands disable their button while running).
/// </summary>
public sealed class HealthCommandBinding : IDisposable
{
    private readonly BaseButton _button;
    private readonly ICommand _command;
    private readonly object? _parameter;
    private bool _isDisposed;

    public HealthCommandBinding(BaseButton button, ICommand command, object? parameter)
    {
        _button = button ?? throw new ArgumentNullException(nameof(button));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _parameter = parameter;

        _command.CanExecuteChanged += OnCanExecuteChanged;
        SyncDisabledState();
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _command.CanExecuteChanged -= OnCanExecuteChanged;
    }

    private void OnCanExecuteChanged(object? sender, EventArgs e)
    {
        SyncDisabledState();
    }

    private void SyncDisabledState()
    {
        if (_isDisposed || !GodotObject.IsInstanceValid(_button)) return;
        _button.Disabled = !_command.CanExecute(_parameter);
    }
}
