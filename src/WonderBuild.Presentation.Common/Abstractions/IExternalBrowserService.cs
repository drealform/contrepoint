namespace WonderBuild.Presentation.Abstractions;

/// <summary>Opens things outside the app: web pages in the browser, folders in the file manager, text documents.</summary>
public interface IExternalBrowserService
{
    void OpenUrl(string url);

    /// <summary>
    /// Opens an existing text document (.md, .txt) in its default app. Throws when the file does not exist or has
    /// another extension.
    /// </summary>
    void OpenDocument(string path);

    /// <summary>Opens an existing folder in the system file manager (Explorer). Throws when the folder does not exist.</summary>
    void OpenFolder(string path);
}
