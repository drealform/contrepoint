using System.Threading.Tasks;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Abstractions;

public interface IQuickAddModelDialogService
{
    /// <summary>
    /// Shows the Quick add dialog (a model's name and its API key). INVARIANT: the task completes when the dialog
    /// closes, with the choice, or null when it was cancelled or there is no dialog to show.
    /// </summary>
    Task<QuickAddChoice?> ShowAsync(bool isFirstStart);
}

public sealed class NoOpQuickAddModelDialogService : IQuickAddModelDialogService
{
    public Task<QuickAddChoice?> ShowAsync(bool isFirstStart) => Task.FromResult<QuickAddChoice?>(null);
}
