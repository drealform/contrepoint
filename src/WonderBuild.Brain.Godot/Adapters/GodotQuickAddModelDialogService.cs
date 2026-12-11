using System;
using System.Threading.Tasks;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Shows Quick add as an overlay inside the Godot scene tree. Without a registered host there is nobody to ask, and the
/// answer is "no choice".
/// </summary>
public sealed class GodotQuickAddModelDialogService : IQuickAddModelDialogService
{
    private readonly IUiDispatcher _dispatcher;
    private Func<bool, Task<QuickAddChoice?>>? _show;

    public GodotQuickAddModelDialogService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void RegisterModalHost(Func<bool, Task<QuickAddChoice?>> show)
    {
        _show = show ?? throw new ArgumentNullException(nameof(show));
    }

    public void UnregisterModalHost()
    {
        _show = null;
    }

    public async Task<QuickAddChoice?> ShowAsync(bool isFirstStart)
    {
        if (_show is not { } show) return null;

        Task<QuickAddChoice?>? shown = null;
        await _dispatcher.InvokeAsync(() => { shown = show(isFirstStart); });
        return shown == null ? null : await shown;
    }
}
