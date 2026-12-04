using System;
using System.Collections.Generic;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Brain.Godot.Adapters;

/// <summary>
/// Opens the Context &amp; Hydration Files modal overlay inside the Godot 4.7 scene tree.
/// </summary>
public sealed class GodotHydrationFilesDialogService : IHydrationFilesDialogService
{
    private readonly IClipboardService _clipboard;
    private Action<HydrationFilesViewModel>? _openModalAction;

    public GodotHydrationFilesDialogService(IClipboardService clipboard)
    {
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    public void RegisterModalHost(Action<HydrationFilesViewModel> openModalAction)
    {
        _openModalAction = openModalAction ?? throw new ArgumentNullException(nameof(openModalAction));
    }

    public void UnregisterModalHost()
    {
        _openModalAction = null;
    }

    public void ShowDialog(
        IReadOnlyList<string> files,
        string? title = null,
        string? headerTitle = null,
        string? subtitle = null,
        string? emptyMessage = null)
    {
        ArgumentNullException.ThrowIfNull(files);

        var viewModel = new HydrationFilesViewModel(
            files,
            _clipboard,
            title,
            headerTitle,
            subtitle,
            emptyMessage);

        _openModalAction?.Invoke(viewModel);
    }
}
