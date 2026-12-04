using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Core.Attributes;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.ViewModels;

[GenViewModel]
public sealed partial class HydrationFilesViewModel : ViewModelBase
{
    private readonly IClipboardService _clipboard;

    public event Action? RequestClose;

    public IReadOnlyList<string> Files { get; }

    public int FileCount => Files.Count;

    public bool HasFiles => Files.Count > 0;

    public string WindowTitle { get; }

    public string HeaderTitle { get; }

    public string HeaderSubtitle { get; }

    public string EmptyStateMessage { get; }

    public HydrationFilesViewModel(
        IReadOnlyList<string> files,
        IClipboardService clipboard,
        string? title = null,
        string? headerTitle = null,
        string? subtitle = null,
        string? emptyMessage = null)
    {
        Files = files ?? throw new ArgumentNullException(nameof(files));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));

        WindowTitle = !string.IsNullOrWhiteSpace(title) ? title : "Phase 0 Hydration Files";
        HeaderTitle = !string.IsNullOrWhiteSpace(headerTitle) ? headerTitle : WindowTitle;

        HeaderSubtitle = !string.IsNullOrWhiteSpace(subtitle)
            ? subtitle
            : (Files.Count == 1
                ? "1 file requested during Phase 0 discovery"
                : $"{Files.Count} files requested during Phase 0 discovery");

        EmptyStateMessage = !string.IsNullOrWhiteSpace(emptyMessage)
            ? emptyMessage
            : "No workspace files were requested for hydration in this run.";
    }

    [GenCommand(Name = "CopyAllCommand")]
    public async Task CopyAllAsync()
    {
        if (Files.Count == 0) return;
        var text = string.Join(Environment.NewLine, Files);
        await _clipboard.SetTextAsync(text);
    }

    [GenCommand(Name = "CopyFileCommand")]
    public async Task CopyFileAsync(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;
        await _clipboard.SetTextAsync(filePath);
    }

    [GenCommand(Name = "CloseCommand")]
    public void Close()
    {
        RequestClose?.Invoke();
    }
}
