using System;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Services;

/// <summary>Shows the Quick Ask window (one instance, non-modal); closing it calls <see cref="QuickAskViewModel.Forget"/>.</summary>
public interface IQuickAskWindowService
{
    /// <summary>Shows the window, or brings it to the front when it is open.</summary>
    void Show(QuickAskViewModel quickAsk);
}

/// <summary>A shell without a Quick Ask window yet: opening it does nothing.</summary>
public sealed class NoOpQuickAskWindowService : IQuickAskWindowService
{
    public void Show(QuickAskViewModel quickAsk) { }
}

/// <summary>
/// Opens Quick Ask (docs/quick-ask.md): from the toolbar or its shortcut with no subject, and on the staging area's
/// requests: a change's Ask about this (its card's menu, Focus View) or the task root's ask icon (the change set).
/// </summary>
public sealed class QuickAskLauncher : IDisposable
{
    private readonly QuickAskViewModel _quickAsk;
    private readonly IQuickAskWindowService _window;
    private readonly IStagingAreaCoordinator _staging;
    private readonly IArchTabCoordinator? _architecture;
    private readonly IDiagnosticsLogSink? _log;

    public QuickAskLauncher(
        QuickAskViewModel quickAsk,
        IQuickAskWindowService window,
        IStagingAreaCoordinator staging,
        IDiagnosticsLogSink? log = null,
        IArchTabCoordinator? architecture = null)
    {
        _quickAsk = quickAsk ?? throw new ArgumentNullException(nameof(quickAsk));
        _window = window ?? throw new ArgumentNullException(nameof(window));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _architecture = architecture;
        _log = log;
        _staging.QuickAskRequested += OnQuickAskRequested;
        if (_architecture != null)
        {
            _architecture.QuickAskNodeRequested += OnArchQuickAskRequested;
        }
    }

    /// <summary>Shows the window on <paramref name="subject"/> and reads its context.</summary>
    public async Task OpenAsync(QuickAskSubject subject)
    {
        _window.Show(_quickAsk);
        await _quickAsk.OpenAsync(subject);
    }

    private async void OnQuickAskRequested(ScopedMutationId? change)
    {
        try
        {
            await OpenAsync(change is { } id ? QuickAskSubject.About(id) : QuickAskSubject.WholeChangeSet);
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[Quick Ask] Could not open: {ex.Message}");
        }
    }

    private async void OnArchQuickAskRequested(string nodeId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(nodeId)) return;
            await OpenAsync(QuickAskSubject.AboutArchNode(nodeId));
        }
        catch (Exception ex)
        {
            _log?.AppendLog($"[Quick Ask] Could not open architecture node: {ex.Message}");
        }
    }

    public void Dispose()
    {
        _staging.QuickAskRequested -= OnQuickAskRequested;
        if (_architecture != null)
        {
            _architecture.QuickAskNodeRequested -= OnArchQuickAskRequested;
        }
    }
}
