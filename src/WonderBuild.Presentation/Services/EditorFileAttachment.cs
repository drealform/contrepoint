using System;
using System.Text;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// The editor's open file as a prompt attachment, taken from the editor buffer (unsaved edits included): the selection
/// when text is selected, else the whole file. Named by its workspace-relative path so the model knows where it lives.
/// </summary>
public static class EditorFileAttachment
{
    public const string SelectionSuffix = " (selection)";

    /// <summary>The attachment, or null when the editor gave no file or no text.</summary>
    /// <exception cref="InvalidOperationException">The text is larger than one attachment may be.</exception>
    public static PromptAttachment? Create(ActiveFileData? editor, string? workspaceRoot)
    {
        if (editor == null || string.IsNullOrWhiteSpace(editor.FilePath)) return null;

        bool selection = !string.IsNullOrWhiteSpace(editor.SelectedText);
        string text = selection ? editor.SelectedText : editor.Content;
        if (string.IsNullOrWhiteSpace(text)) return null;

        string path = WorkspaceSymbolFormatter.ToDisplayPath(editor.FilePath, workspaceRoot);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > IAttachmentIngestionService.MaxSingleFileSizeBytes)
        {
            throw new InvalidOperationException(
                $"'{path}' exceeds the maximum attachment size of {IAttachmentIngestionService.MaxSingleFileSizeBytes / (1024 * 1024)} MB.");
        }

        // INVARIANT: always TextFile, whatever the extension: the editor gave text, and WonderBuild serves every language.
        return PromptAttachment.FromBytes(selection ? path + SelectionSuffix : path, "text/plain", bytes, AttachmentKind.TextFile);
    }
}
