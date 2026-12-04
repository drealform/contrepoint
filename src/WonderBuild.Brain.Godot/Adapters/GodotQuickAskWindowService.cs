using System;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Quick Ask in Godot: one floating panel over the shell (docs/quick-ask.md, QA-3). The root registers the panel as the
/// host; opening again brings it to the front on the new subject.
/// </summary>
public sealed class GodotQuickAskWindowService : IQuickAskWindowService
{
    private readonly IUiDispatcher _dispatcher;
    private Action<QuickAskViewModel>? _host;

    public GodotQuickAskWindowService(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public void RegisterHost(Action<QuickAskViewModel> host) => _host = host ?? throw new ArgumentNullException(nameof(host));

    public void Show(QuickAskViewModel quickAsk)
    {
        ArgumentNullException.ThrowIfNull(quickAsk);
        if (_host is { } host) _dispatcher.Invoke(() => host(quickAsk));
    }
}
