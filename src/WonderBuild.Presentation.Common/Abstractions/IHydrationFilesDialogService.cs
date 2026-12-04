using System.Collections.Generic;

namespace WonderBuild.Presentation.Abstractions;

public interface IHydrationFilesDialogService
{
    void ShowDialog(
        IReadOnlyList<string> files,
        string? title = null,
        string? headerTitle = null,
        string? subtitle = null,
        string? emptyMessage = null);
}
