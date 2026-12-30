using System;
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

/// <summary>
/// An editor that can say a file has no diagnostic source (no language server or linter serves it), so nothing is
/// worth waiting for before its errors are read (a Neovim with no language server). Editors that cannot tell leave it
/// out, and their diagnostics are read after the usual settle.
/// </summary>
public interface IDiagnosticSourceCheck
{
    /// <summary>The file's diagnostics, as <see cref="IEditorHost.GetFileDiagnosticsAsync"/>, and whether no source serves it.</summary>
    Task<FileDiagnostics> GetFileDiagnosticsWithSourceAsync(string filePath, CancellationToken cancellationToken);
}

/// <summary>A file's diagnostics; <paramref name="NoSource"/> when the editor said no diagnostic source serves the file.</summary>
public sealed record FileDiagnostics(IReadOnlyList<EditorDiagnostic> Diagnostics, bool NoSource);

/// <summary>
/// An editor that can raise its own window when the app asks (Hands' <c>editor/activateWindow</c>), with the activation
/// token the app holds right after a click (Wayland), or without one (a command-line raise under XWayland).
/// </summary>
public interface IEditorWindowActivation
{
    /// <summary>Whether the editor can raise its window at all (Hands' <c>editor/supportsWindowActivation</c>).</summary>
    bool SupportsWindowActivation { get; }

    /// <summary>True when the window was raised; false when it could not be, or the editor cannot. Gives up before <paramref name="deadlineMs"/>.</summary>
    Task<bool> ActivateWindowAsync(string? activationToken, int deadlineMs, CancellationToken cancellationToken);
}

/// <summary>
/// An editor whose save reports say more than <see cref="IEditorHost.DocumentSaved"/>: whether the user saved with the
/// explicit "save and mark the change applied" command, and whether the editor saved by itself. A listener that needs it subscribes here instead of there.
/// </summary>
public interface IDocumentSaveDetails
{
    /// <summary>Every save <see cref="IEditorHost.DocumentSaved"/> reports, raised just before it.</summary>
    event Action<DocumentSave>? DocumentSavedWithDetails;
}

/// <summary>
/// A save: the file, the text saved, and <paramref name="Advance"/> when the user asked to mark the armed change applied
/// (whatever the editor's advance-on-save setting says). <paramref name="Automatic"/>: the editor saved by itself (its
/// auto-save), so the user may still be typing.
/// </summary>
public sealed record DocumentSave(string FilePath, string Text, bool Advance, bool Automatic = false);

/// <summary>
/// An editor that shows the armed change itself (its own lens or gutter mark), from the range and the text the change
/// expects there.
/// </summary>
public interface IArmedChangeSink
{
    /// <summary>The armed change's file, range and expected text; a null <paramref name="filePath"/> clears it.</summary>
    void SetArmedChange(string? filePath, TextRange? range, string? expectedText);
}

/// <summary>An editor that can ask the user to pick one of several answers, without blocking the editor.</summary>
public interface IEditorChoice
{
    /// <summary>The index of the option the user picked; null when they dismissed the question or the editor cannot ask.</summary>
    Task<int?> ChooseAsync(string question, IReadOnlyList<string> options, CancellationToken ct);
}

/// <summary>
/// An editor that can open another folder as its workspace (VS Code's <c>vscode.openFolder</c>). Opening it may end this
/// editor's session: the editor then connects again for the new folder, as after any workspace change.
/// </summary>
public interface IEditorOpenFolder
{
    /// <summary>Whether this editor can (a plugin that offered <c>openFolder</c>); else callers do not offer it.</summary>
    bool CanOpenFolder { get; }

    /// <summary>True when the editor opens the folder (or ended this session doing so); false when it could not or the user declined.</summary>
    Task<bool> OpenFolderAsync(string folderPath, CancellationToken ct);
}

/// <summary>
/// An editor that can close a file's tabs or buffer only when it holds no unsaved changes, checked in the same step as
/// the close: it never asks the user and never saves. A file created over a leftover tab (the file was deleted on disk
/// while open) then opens fresh from disk instead of being reloaded into the old tab.
/// </summary>
public interface IEditorCloseDocument
{
    /// <summary>Whether this editor can (a plugin that offered <c>closeDocument</c>); else callers keep the tab and reload it.</summary>
    bool CanCloseDocument { get; }

    /// <summary>Closes the file's tabs or buffer unless it has unsaved changes; never prompts, never saves.</summary>
    Task<CloseDocumentOutcome> CloseDocumentIfUnmodifiedAsync(string filePath, CancellationToken cancellationToken);
}

/// <summary>An editor that can restart the language server whose errors it shows, for errors that are not there.</summary>
public interface IEditorRestartLanguageServer
{
    /// <summary>Whether this editor can (a plugin that offered <c>restartLanguageServer</c>).</summary>
    bool CanRestartLanguageServer { get; }

    /// <summary>True when a restart began; the errors that remain are reported again as any change is.</summary>
    Task<bool> RestartLanguageServerAsync(CancellationToken cancellationToken);
}

/// <summary>
/// An editor that can show a file and a place in it while the app keeps the keyboard, when the app runs in a terminal of
/// that editor. A direct apply uses it: the next key belongs to the app, not to the code. Arming does not (the user
/// pastes in the code), so it goes through <see cref="IEditorHost.ShowDocumentAsync"/>.
/// </summary>
public interface IEditorKeepFocus
{
    /// <summary><see cref="IEditorHost.ShowDocumentAsync"/>, with the keyboard left in the app's terminal.</summary>
    Task<OpenDocument> ShowDocumentKeepingFocusAsync(string filePath, CancellationToken cancellationToken);

    /// <summary><see cref="IEditorHost.SelectAsync"/>, with the keyboard left in the app's terminal.</summary>
    Task SelectKeepingFocusAsync(string filePath, TextRange range, CancellationToken cancellationToken);
}

/// <summary>What <see cref="IEditorCloseDocument.CloseDocumentIfUnmodifiedAsync"/> did.</summary>
public enum CloseDocumentOutcome
{
    /// <summary>The file's tabs or buffer are closed.</summary>
    Closed,

    /// <summary>The editor had no tab or buffer of the file: nothing to close.</summary>
    NotOpen,

    /// <summary>Kept: it has unsaved changes.</summary>
    Unsaved,

    /// <summary>Kept for another reason (the editor refused, or cannot close documents).</summary>
    Failed,
}

/// <summary>An editor that can show several file comparisons in one view (VS Code's multi-file diff).</summary>
public interface IEditorMultiDiff
{
    /// <summary>Whether this editor can (a plugin that offered <c>showDiffs</c>); else callers show one pair at a time.</summary>
    bool CanShowDiffs { get; }

    /// <summary>Shows every pair under <paramref name="title"/>; false, with nothing shown, when the editor cannot.</summary>
    Task<bool> ShowDiffsAsync(string title, IReadOnlyList<DiffPair> pairs, CancellationToken cancellationToken);
}

/// <summary>One comparison of a multi-file diff: the file before, the file after, and the name it is listed by.</summary>
public sealed record DiffPair(string LeftPath, string RightPath, string Label);

/// <summary>
/// An editor whose symbol provider can say it is not ready yet (a language server still loading), apart from "no
/// provider" (null) and "no symbols" (an empty list). The host then waits and asks again (SymbolReadiness).
/// </summary>
public interface IDocumentSymbolReadiness
{
    Task<DocumentSymbolsAnswer> GetDocumentSymbolsOrNotReadyAsync(string filePath, CancellationToken cancellationToken);
}

/// <summary>The editor's symbols (null: no provider), or <paramref name="NotReady"/> when its provider is not ready yet.</summary>
public sealed record DocumentSymbolsAnswer(IReadOnlyList<DocumentSymbol>? Symbols, bool NotReady)
{
    public static DocumentSymbolsAnswer NotReadyYet { get; } = new(null, true);
}
