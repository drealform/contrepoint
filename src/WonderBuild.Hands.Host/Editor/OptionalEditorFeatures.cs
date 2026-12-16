using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Editor;

/// <summary>
/// An editor that reports buffer changes in full only for the files it is told to watch (a plugin across a process
/// boundary, which would otherwise send every keystroke of every file). Other files still raise
/// <see cref="IEditorHost.DocumentChanged"/>, without edits, so the unsaved-files list stays current.
/// </summary>
public interface IDocumentWatchScope
{
    /// <summary>Replaces the set of watched files (full paths); empty watches none.</summary>
    void WatchDocuments(IReadOnlyCollection<string> filePaths);
}

/// <summary>An editor that can bring its own tab or pane forward inside the window that holds it (a terminal plugin).</summary>
public interface IEditorReveal
{
    /// <summary>True when it did; it gives up before <paramref name="deadlineMs"/>.</summary>
    Task<bool> RevealAsync(int deadlineMs, CancellationToken cancellationToken);
}
