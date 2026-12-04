using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace WonderBuild.Hands.Host.Editor;

/// <summary>
/// What Hands needs from the editor it runs in. Each .NET editor (Visual Studio first) implements it; everything else
/// (the pipe, the protocol, the locator core) is shared. Positions are 0-based lines and characters, as in LSP.
/// Implementations switch to the editor's UI thread themselves.
/// </summary>
public interface IEditorHost
{
    /// <summary>Which editor this is: host kind, name and version, Hands' version and the process id.</summary>
    EditorIdentity Identity { get; }

    /// <summary>The open folders (or the solution's folder); empty when nothing is open.</summary>
    Task<EditorWorkspace> GetWorkspaceAsync(CancellationToken cancellationToken);

    /// <summary>The file's editor buffer when it is open in the editor (unsaved edits included), else null.</summary>
    Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>True when the user has the file open in an editor tab.</summary>
    Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>The active text editor, or null when none is active.</summary>
    Task<ActiveEditor?> GetActiveEditorAsync(CancellationToken cancellationToken);

    /// <summary>Opens the file in an editor and makes it active; returns its buffer.</summary>
    Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>Selects a range in the file's active editor and scrolls it into the middle of the view.</summary>
    Task SelectAsync(string filePath, TextRange range, CancellationToken cancellationToken);

    /// <summary>Files with unsaved edits (file documents only).</summary>
    Task<IReadOnlyList<string>> GetDirtyFilesAsync(CancellationToken cancellationToken);

    /// <summary>Saves every open document; false when a save failed or was refused.</summary>
    Task<bool> SaveAllAsync(CancellationToken cancellationToken);

    /// <summary>Raised when another document becomes the active editor: its path and buffer version.</summary>
    event Action<string, int>? ActiveDocumentChanged;

    // --- Edits (milestone 2) ---

    /// <summary>
    /// Replaces <paramref name="range"/> in the open document's buffer with <paramref name="text"/> as one undoable
    /// edit, only while the buffer is still at <paramref name="expectedVersion"/>. The new version, or null when the
    /// buffer moved on or the editor refused the edit. The buffer is not saved.
    /// </summary>
    Task<int?> ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the open document, only while its buffer is still at <paramref name="expectedVersion"/> (any version when
    /// null), checked in the same step as the save so typing cannot slip in between. False when it is still unsaved.
    /// </summary>
    Task<bool> SaveDocumentAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the open document's buffer the file on disk again, dropping its unsaved edits, only while the buffer is
    /// still at <paramref name="expectedVersion"/> (any version when null; checked in the same step as the reload).
    /// False when it could not or the buffer had moved on.
    /// </summary>
    Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken);

    /// <summary>Replaces the active editor's selection with <paramref name="text"/>; false when no editor is active.</summary>
    Task<bool> ReplaceSelectionAsync(string text, CancellationToken cancellationToken);

    /// <summary>Highlights the range the armed change targets (one highlight at a time), or clears it with null.</summary>
    Task SetHighlightAsync(string filePath, TextRange? range, HighlightKind kind, CancellationToken cancellationToken);

    /// <summary>Clears every highlight Hands set.</summary>
    Task ClearHighlightsAsync(CancellationToken cancellationToken);

    Task SetClipboardTextAsync(string text, CancellationToken cancellationToken);

    /// <summary>Tells the user something without blocking (a notification, an info bar).</summary>
    Task ShowMessageAsync(string message, bool isWarning, CancellationToken cancellationToken);

    /// <summary>Asks the user to confirm an action, without blocking the editor; true when they chose <paramref name="confirmLabel"/>.</summary>
    Task<bool> ConfirmAsync(string question, string confirmLabel, string declineLabel, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the file to the recycle bin, closing its editor first. False, with nothing closed or deleted, when the open
    /// buffer holds unsaved edits (checked in the same step as the close, so typing made after an earlier check is kept).
    /// </summary>
    Task<bool> MoveToTrashAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>
    /// The document's symbols from the editor's language service, or null when the editor has no symbol provider for
    /// this kind of file (the core then works from anchors and braces).
    /// </summary>
    Task<IReadOnlyList<DocumentSymbol>?> GetDocumentSymbolsAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>
    /// Where a symbol ("Type.Member" or a bare member) is used, from the editor's language service: up to
    /// <paramref name="maxSites"/> references, declarations left out. Null when the language service does not know the
    /// symbol (it is then reported as unresolved, never guessed from text).
    /// </summary>
    Task<IReadOnlyList<Workspace.ReferenceSite>?> FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken);

    /// <summary>
    /// Where the symbol declared in this file is used, from the editor's language service: the declarations in
    /// <paramref name="filePath"/> whose symbol path ("Type.Member", optionally namespace-qualified) matches, every
    /// overload included, and the union of their references, up to <paramref name="maxSites"/>, declarations left out.
    /// Same-named symbols declared in other files are never included. Null when the language service does not know the
    /// file or has no such declaration in it (the target is then reported as unresolved).
    /// </summary>
    Task<IReadOnlyList<Workspace.ReferenceSite>?> FindReferencesInFileAsync(string filePath, string symbolPath, int maxSites, CancellationToken cancellationToken);

    // --- Diagnostics and the commit diff (milestone 4) ---

    /// <summary>The editor's problems list (errors and warnings), as the user sees it.</summary>
    Task<IReadOnlyList<EditorDiagnostic>> GetProblemsAsync(CancellationToken cancellationToken);

    /// <summary>A file's errors and warnings from the best source the editor has (a compiler for a loaded project, else its problems list).</summary>
    Task<IReadOnlyList<EditorDiagnostic>> GetFileDiagnosticsAsync(string filePath, CancellationToken cancellationToken);

    /// <summary>The files that declare a type or member of this name, from the language service; null when it does not know the name.</summary>
    Task<IReadOnlyList<string>?> FindDeclarationFilesAsync(string name, CancellationToken cancellationToken);

    /// <summary>Opens a side-by-side comparison of two files.</summary>
    Task ShowDiffAsync(string leftPath, string rightPath, string title, string leftLabel, string rightLabel, CancellationToken cancellationToken);

    /// <summary>The problems list changed (raised often while a language service or build works).</summary>
    event Action? ProblemsChanged;

    /// <summary>An open document's buffer changed (by anyone).</summary>
    event Action<DocumentChange>? DocumentChanged;

    /// <summary>An open document was saved: its path and the text saved.</summary>
    event Action<string, string>? DocumentSaved;

    /// <summary>An open document was closed.</summary>
    event Action<string>? DocumentClosed;
}

public enum HighlightKind
{
    /// <summary>Code a change replaces, or the place an insertion goes.</summary>
    Change,

    /// <summary>Code a change removes.</summary>
    Delete,
}

/// <summary>
/// One buffer change: each edit's range in the text before the change and the text it put there, and the buffer's
/// version and text after. <see cref="TextAfter"/> reads an immutable snapshot, so it is safe on any thread.
/// </summary>
public sealed record DocumentChange(string FilePath, IReadOnlyList<TextEdit> Edits, int VersionAfter, Func<string> TextAfter);

public readonly record struct TextEdit(TextRange Range, string Text);

public enum DiagnosticSeverity
{
    Error,
    Warning,
    Information,
}

/// <summary>One error or warning: the file, its 0-based line and column, its code when it has one, and its message.</summary>
public sealed record EditorDiagnostic(string FilePath, int Line, int Column, DiagnosticSeverity Severity, string? Code, string Message);

/// <summary>A symbol as LSP's DocumentSymbol (kind numbered as VS Code does: LSP's SymbolKind minus one).</summary>
public sealed record DocumentSymbol(string Name, string Detail, int Kind, TextRange Range, TextRange SelectionRange, IReadOnlyList<DocumentSymbol> Children);

public sealed record EditorIdentity(string HostKind, string HostName, string HostVersion, string HandsVersion, int Pid);

public sealed record EditorWorkspace(IReadOnlyList<string> Roots, string? Name)
{
    public static EditorWorkspace None { get; } = new(Array.Empty<string>(), null);
}

/// <summary>A document's live text: <paramref name="Version"/> grows with every edit; the language id as VS Code names it.</summary>
public sealed record OpenDocument(string FilePath, string Text, int Version, string LanguageId, bool IsDirty);

public sealed record ActiveEditor(OpenDocument Document, TextPosition Cursor, string SelectedText, int LineCount);

public readonly record struct TextPosition(int Line, int Character);

public readonly record struct TextRange(TextPosition Start, TextPosition End)
{
    public static TextRange At(TextPosition position) => new(position, position);
}
