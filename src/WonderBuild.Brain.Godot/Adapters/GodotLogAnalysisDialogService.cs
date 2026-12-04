using System;
using WonderBuild.Core.Logging;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Opens the Log Tail Analysis modal overlay inside the Godot 4.7 scene tree.
/// </summary>
public sealed class GodotLogAnalysisDialogService : ILogAnalysisDialogService
{
    private readonly IClipboardService _clipboard;
    private Action<LogAnalysisViewModel>? _openModalAction;

    public GodotLogAnalysisDialogService(IClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public void RegisterModalHost(Action<LogAnalysisViewModel> openModalAction)
    {
        _openModalAction = openModalAction ?? throw new ArgumentNullException(nameof(openModalAction));
    }

    public void UnregisterModalHost()
    {
        _openModalAction = null;
    }

    public void ShowDialog(LogAnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var viewModel = new LogAnalysisViewModel(result, _clipboard);
        _openModalAction?.Invoke(viewModel);
    }
}
