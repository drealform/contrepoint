using System;
using System.Diagnostics;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

public sealed class SafeExternalBrowserService : IExternalBrowserService
{
    public void OpenUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Invalid or unsupported URL scheme: '{url}'. Only HTTP/HTTPS protocols are permitted.", nameof(url));
        }

        try
        {
            ClearElectronRunAsNode();
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "[ExternalBrowser] Failed to launch external browser for URL: {Url}", url);
        }
    }

    public void OpenDocument(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string file = System.IO.Path.GetFullPath(path);
        string extension = System.IO.Path.GetExtension(file);
        if (!extension.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
            !extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"'{file}' is not a text document (.md or .txt).", nameof(path));
        }

        if (!System.IO.File.Exists(file))
        {
            throw new System.IO.FileNotFoundException($"The document '{file}' does not exist.", file);
        }

        // Shell-executing a text document opens it in its default app; the extension check keeps anything runnable out.
        ClearElectronRunAsNode();
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
    }

    public void OpenFolder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string folder = System.IO.Path.GetFullPath(path);
        if (!System.IO.Directory.Exists(folder))
        {
            throw new System.IO.DirectoryNotFoundException($"The folder '{folder}' does not exist.");
        }

        // Shell-executing a folder path opens it in the file manager; nothing in the folder is run.
        ClearElectronRunAsNode();
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>
    /// VS Code's Extension Host sets ELECTRON_RUN_AS_NODE=1; if inherited by shell-executed Electron apps (such as VS Code
    /// opening a .md file), they run the document as a Node script and exit silently.
    /// </summary>
    internal static void ClearElectronRunAsNode()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ELECTRON_RUN_AS_NODE")))
        {
            Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", null);
        }
    }
}
