using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using WonderBuild.Presentation.Common.Abstractions;

namespace WonderBuild.Brain.Godot.Adapters;

public sealed class GodotFileFolderPickerService : IFileFolderPickerService
{
    public async Task<string?> PickFileAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default)
    {
        return await PickAsync(FileDialog.FileModeEnum.OpenFile, initialDirectory, title, ct);
    }

    public async Task<string?> PickFolderAsync(string? initialDirectory = null, string? title = null, CancellationToken ct = default)
    {
        return await PickAsync(FileDialog.FileModeEnum.OpenDir, initialDirectory, title, ct);
    }

    private static async Task<string?> PickAsync(
        FileDialog.FileModeEnum mode,
        string? initialDirectory,
        string? title,
        CancellationToken ct)
    {
        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree?.Root == null) return null;

        var tcs = new TaskCompletionSource<string?>();

        Callable.From(() =>
        {
            var dialog = new FileDialog
            {
                Title = title ?? (mode == FileDialog.FileModeEnum.OpenDir ? "Select Directory" : "Select File"),
                FileMode = mode,
                Access = FileDialog.AccessEnum.Filesystem,
                CurrentDir = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory) ? initialDirectory : "",
                UseNativeDialog = true
            };

            void Cleanup()
            {
                if (GodotObject.IsInstanceValid(dialog))
                {
                    dialog.QueueFree();
                }
            }

            dialog.FileSelected += path =>
            {
                tcs.TrySetResult(path);
                Cleanup();
            };

            dialog.DirSelected += path =>
            {
                tcs.TrySetResult(path);
                Cleanup();
            };

            dialog.Canceled += () =>
            {
                tcs.TrySetResult(null);
                Cleanup();
            };

            tree.Root.AddChild(dialog);
            dialog.PopupCentered(new Vector2I(800, 600));
        }).CallDeferred();

        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        return await tcs.Task;
    }
}
