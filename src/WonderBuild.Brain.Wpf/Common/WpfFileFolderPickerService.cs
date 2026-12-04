using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Wpf.Common;

public sealed class WpfFileFolderPickerService : IFileFolderPickerService
{
    public Task<string?> PickFileAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default)
    {
        var dialog = new OpenFileDialog
        {
            Title = title ?? "Select File to Exclude from AST",
            InitialDirectory = Directory.Exists(initialDirectory) ? initialDirectory : string.Empty,
            CheckFileExists = true,
            Multiselect = false
        };

        bool? result = dialog.ShowDialog(Application.Current?.MainWindow);
        return Task.FromResult(result == true ? dialog.FileName : null);
    }

    public Task<string?> PickFolderAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title ?? "Select Directory to Exclude from AST",
            InitialDirectory = Directory.Exists(initialDirectory) ? initialDirectory : string.Empty,
            Multiselect = false
        };

        bool? result = dialog.ShowDialog(Application.Current?.MainWindow);
        return Task.FromResult(result == true ? dialog.FolderName : null);
    }
}
