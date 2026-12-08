using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Abstractions;

public interface IUserIntentRouter
{
    /// <param name="textFieldFocused">A text field has the keyboard: outside Inspection Focus a typing key stays with it.</param>
    bool TryExecuteShortcut(IntentShortcut shortcut, object? parameter = null, bool textFieldFocused = false);
    bool TryExecuteIntent(UserIntentAction action, object? parameter = null);
}