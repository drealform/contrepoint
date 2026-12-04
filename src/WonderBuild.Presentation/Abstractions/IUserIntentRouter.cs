using WonderBuild.Presentation.Common;

namespace WonderBuild.Presentation.Abstractions;

public interface IUserIntentRouter
{
    bool TryExecuteShortcut(IntentShortcut shortcut, object? parameter = null);
    bool TryExecuteIntent(UserIntentAction action, object? parameter = null);
}