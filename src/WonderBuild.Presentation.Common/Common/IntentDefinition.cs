using System;
using System.Collections.Generic;
using System.Windows.Input;

namespace WonderBuild.Presentation.Common;

public sealed class IntentDefinition
{
    public required UserIntentAction Action { get; init; }
    public required ICommand Command { get; init; }
    public Func<bool>? IsActive { get; init; }
    public IReadOnlyList<IntentShortcut> Shortcuts { get; init; } = Array.Empty<IntentShortcut>();

    public bool CanExecute(object? parameter = null)
    {
        if (IsActive != null && !IsActive())
        {
            return false;
        }

        return Command.CanExecute(parameter);
    }

    public bool TryExecute(object? parameter = null)
    {
        if (!CanExecute(parameter))
        {
            return false;
        }

        Command.Execute(parameter);
        return true;
    }
}