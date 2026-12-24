using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using EnvDTE80;
using Microsoft;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.LanguageServices;
using Microsoft.VisualStudio.OperationProgress;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Shell.TableControl;
using Microsoft.VisualStudio.Shell.TableManager;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using WonderBuild.Hands.Host.Editor;
using WonderBuild.Hands.Host.Symbols;
using DiagnosticSeverity = WonderBuild.Hands.Host.Editor.DiagnosticSeverity;
using WonderBuild.Hands.Host.Workspace;
using ReferenceSite = WonderBuild.Hands.Host.Workspace.ReferenceSite;
using Task = System.Threading.Tasks.Task;

namespace WonderBuild.Hands.VisualStudio;

/// <summary>
/// Visual Studio as Hands' editor: the solution's folder (or the open folder) is the workspace, documents come from
/// the running document table, and the editor's text buffers hold the live text. Every call switches to the UI thread.
/// </summary>
internal sealed class VsEditorHost : IEditorHost, IEditorChoice, IEditorOpenFolder, IEditorCloseDocument, IVsSelectionEvents, IDisposable
{
    private readonly AsyncPackage _package;
    private readonly HandsLog _log;
    private readonly DTE2 _dte;
    private readonly IVsSolution _solution;
    private readonly IVsTextManager _textManager;
    private readonly IVsMonitorSelection _selection;
    private readonly IVsEditorAdaptersFactoryService _adapters;
    private readonly ITextDocumentFactoryService _textDocuments;
    private readonly IComponentModel _components;
    private readonly RunningDocumentTable _documents;
    private readonly InfoBars _infoBars;
    // Each watched document's unsubscribe, run when the document closes or this host goes (the editor's buffers
    // outlive it). UI thread only: documents are created, closed and watched there.
    private readonly Dictionary<ITextDocument, Action> _watched = new();
    private readonly IVsSolution7? _folders;
    private uint _selectionCookie;

    private VsEditorHost(
        AsyncPackage package, HandsLog log, DTE2 dte, IVsSolution solution, IVsTextManager textManager, IVsMonitorSelection selection,
        IComponentModel components, EditorIdentity identity)
    {
        _package = package;
        _log = log;
        _dte = dte;
        _solution = solution;
        _textManager = textManager;
        _selection = selection;
        _components = components;
        _adapters = components.GetService<IVsEditorAdaptersFactoryService>();
        _textDocuments = components.GetService<ITextDocumentFactoryService>();
        _documents = new RunningDocumentTable(package);
        _infoBars = new InfoBars(package, log);
        // Asked once here, on the UI thread (CreateAsync): CanOpenFolder is read from the connection's thread.
        ThreadHelper.ThrowIfNotOnUIThread();
        _folders = solution as IVsSolution7;
        Identity = identity;

        // Every text document's edits, saves and closing, including those already open.
        _textDocuments.TextDocumentCreated += OnTextDocumentCreated;
        _textDocuments.TextDocumentDisposed += OnTextDocumentDisposed;
        foreach (var info in _documents)
        {
            if (info.DocData is IVsTextBuffer vsBuffer && _adapters.GetDocumentBuffer(vsBuffer) is { } buffer
                && _textDocuments.TryGetTextDocument(buffer, out ITextDocument document))
            {
                Watch(document);
            }
        }
    }

    public EditorIdentity Identity { get; }

    public event Action<string, int>? ActiveDocumentChanged;

    public event Action<DocumentChange>? DocumentChanged;

    public event Action<string, string>? DocumentSaved;

    public event Action<string>? DocumentClosed;

    public static async System.Threading.Tasks.Task<VsEditorHost> CreateAsync(AsyncPackage package, HandsLog log, CancellationToken cancellationToken)
    {
        await package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var dte = await package.GetServiceAsync(typeof(EnvDTE.DTE)) as DTE2;
        var solution = await package.GetServiceAsync(typeof(SVsSolution)) as IVsSolution;
        var textManager = await package.GetServiceAsync(typeof(SVsTextManager)) as IVsTextManager;
        var selection = await package.GetServiceAsync(typeof(SVsShellMonitorSelection)) as IVsMonitorSelection;
        var components = await package.GetServiceAsync(typeof(SComponentModel)) as IComponentModel;
        var shell = await package.GetServiceAsync(typeof(SVsShell)) as IVsShell;
        Assumes.Present(dte);
        Assumes.Present(solution);
        Assumes.Present(textManager);
        Assumes.Present(selection);
        Assumes.Present(components);

        string version = "";
        if (shell != null && ErrorHandler.Succeeded(shell.GetProperty((int)__VSSPROPID5.VSSPROPID_ReleaseVersion, out object release)))
        {
            version = (release as string ?? "").Split(' ')[0];
        }
        string handsVersion = typeof(VsEditorHost).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? typeof(VsEditorHost).Assembly.GetName().Version?.ToString() ?? "";

        var identity = new EditorIdentity(HandsPackage.HostKind, "Microsoft Visual Studio", version, handsVersion, Process.GetCurrentProcess().Id);
        var host = new VsEditorHost(package, log, dte, solution, textManager, selection, components, identity);
        selection.AdviseSelectionEvents(host, out host._selectionCookie);
        return host;
    }

    public async System.Threading.Tasks.Task<EditorWorkspace> GetWorkspaceAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

        bool openFolder = ErrorHandler.Succeeded(_solution.GetProperty((int)__VSPROPID7.VSPROPID_IsInOpenFolderMode, out object folderMode))
            && folderMode is true;
        string? directory = ErrorHandler.Succeeded(_solution.GetProperty((int)__VSPROPID.VSPROPID_SolutionDirectory, out object dir)) ? dir as string : null;
        string? file = ErrorHandler.Succeeded(_solution.GetProperty((int)__VSPROPID.VSPROPID_SolutionFileName, out object name)) ? name as string : null;
        if (openFolder && string.IsNullOrEmpty(directory)) directory = _dte.Solution?.FullName;
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return EditorWorkspace.None;

        string root = FilePaths.Normalize(directory!).TrimEnd('\\');
        string workspaceName = !openFolder && !string.IsNullOrEmpty(file) ? Path.GetFileNameWithoutExtension(file) : Path.GetFileName(root);
        return new EditorWorkspace(new[] { root }, workspaceName);
    }

    public async System.Threading.Tasks.Task<OpenDocument?> GetOpenDocumentAsync(string filePath, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var buffer = FindBuffer(filePath);
        return buffer == null ? null : Snapshot(filePath, buffer);
    }

    public async System.Threading.Tasks.Task<bool> IsOpenInEditorAsync(string filePath, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        return VsShellUtilities.IsDocumentOpen(_package, filePath, Guid.Empty, out _, out _, out IVsWindowFrame? frame) && frame != null;
    }

    public async System.Threading.Tasks.Task<ActiveEditor?> GetActiveEditorAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (ErrorHandler.Failed(_textManager.GetActiveView(1, null, out IVsTextView? vsView)) || vsView == null) return null;
        var view = _adapters.GetWpfTextView(vsView);
        if (view == null) return null;

        var buffer = view.TextDataModel.DocumentBuffer;
        if (!_textDocuments.TryGetTextDocument(buffer, out ITextDocument document)) return null;

        var snapshot = buffer.CurrentSnapshot;
        var caret = view.Caret.Position.BufferPosition;
        var caretLine = caret.GetContainingLine();
        string selected = string.Concat(view.Selection.SelectedSpans.Select(s => s.GetText()));
        return new ActiveEditor(
            Snapshot(document.FilePath, buffer),
            new TextPosition(caretLine.LineNumber, caret.Position - caretLine.Start.Position),
            selected,
            snapshot.LineCount);
    }

    public async System.Threading.Tasks.Task<OpenDocument> ShowDocumentAsync(string filePath, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        VsShellUtilities.OpenDocument(_package, filePath, VSConstants.LOGVIEWID.TextView_guid, out _, out _, out IVsWindowFrame frame, out IVsTextView vsView);
        frame?.Show();
        var view = vsView != null ? _adapters.GetWpfTextView(vsView) : null;
        var buffer = view?.TextDataModel.DocumentBuffer ?? FindBuffer(filePath)
            ?? throw new InvalidOperationException($"Visual Studio opened '{filePath}' but not as a text document.");
        return Snapshot(filePath, buffer);
    }

    public async Task SelectAsync(string filePath, TextRange range, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (!VsShellUtilities.IsDocumentOpen(_package, filePath, Guid.Empty, out _, out _, out IVsWindowFrame? frame) || frame == null)
        {
            throw new InvalidOperationException($"'{filePath}' is not open in an editor.");
        }
        frame.Show();
        var vsView = VsShellUtilities.GetTextView(frame);
        var view = vsView != null ? _adapters.GetWpfTextView(vsView) : null;
        if (view == null) throw new InvalidOperationException($"'{filePath}' is not open in a text editor.");

        var snapshot = view.TextSnapshot;
        var start = PointAt(snapshot, range.Start);
        var end = PointAt(snapshot, range.End);
        var span = new SnapshotSpan(start, end < start ? start : end);
        view.Selection.Select(span, isReversed: false);
        view.Caret.MoveTo(span.End);
        view.ViewScroller.EnsureSpanVisible(span, EnsureSpanVisibleOptions.AlwaysCenter);
        (view as IWpfTextView)?.VisualElement.Focus();
    }

    public async System.Threading.Tasks.Task<IReadOnlyList<string>> GetDirtyFilesAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var dirty = new List<string>();
        foreach (var info in _documents)
        {
            string moniker = info.Moniker;
            if (string.IsNullOrEmpty(moniker) || !IsFilePath(moniker)) continue;
            if (info.DocData is IVsPersistDocData data && ErrorHandler.Succeeded(data.IsDocDataDirty(out int isDirty)) && isDirty != 0)
            {
                dirty.Add(moniker);
            }
        }
        return dirty;
    }

    public async System.Threading.Tasks.Task<bool> SaveAllAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        try
        {
            _dte.ExecuteCommand("File.SaveAll");
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            _log.Write($"Save all failed: {ex.Message}");
            return false;
        }
    }

    public async System.Threading.Tasks.Task<int?> ApplyEditAsync(string filePath, TextRange range, string text, int expectedVersion, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var buffer = FindBuffer(filePath);
        if (buffer == null || buffer.CurrentSnapshot.Version.VersionNumber != expectedVersion) return null;

        var span = SpanOf(buffer.CurrentSnapshot, range);
        using var edit = buffer.CreateEdit();
        edit.Replace(span, text);
        var after = edit.Apply();
        return edit.Canceled ? null : after.Version.VersionNumber;
    }

    public async System.Threading.Tasks.Task<bool> SaveDocumentAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var buffer = FindBuffer(filePath);
        if (buffer == null || !_textDocuments.TryGetTextDocument(buffer, out ITextDocument document)) return false;
        // On the UI thread from here to the save: no typing can land between this check and the save.
        if (expectedVersion != null && buffer.CurrentSnapshot.Version.VersionNumber != expectedVersion) return false;
        try
        {
            _documents.SaveFileIfDirty(filePath);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _log.Write($"Saving {filePath} failed: {ex.Message}");
        }
        return !document.IsDirty;
    }

    public async System.Threading.Tasks.Task<bool> ReloadFromDiskAsync(string filePath, int? expectedVersion, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var buffer = FindBuffer(filePath);
        if (buffer == null || !_textDocuments.TryGetTextDocument(buffer, out ITextDocument document)) return false;
        // Checked in the same UI-thread step as the reload, so typing made after the caller's check is never dropped.
        if (expectedVersion != null && buffer.CurrentSnapshot.Version.VersionNumber != expectedVersion) return false;
        return document.Reload() != ReloadResult.Aborted && !document.IsDirty;
    }

    public async System.Threading.Tasks.Task<bool> ReplaceSelectionAsync(string text, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (ErrorHandler.Failed(_textManager.GetActiveView(1, null, out IVsTextView? vsView)) || vsView == null) return false;
        var view = _adapters.GetWpfTextView(vsView);
        if (view == null) return false;
        var selection = view.Selection.StreamSelectionSpan.SnapshotSpan;
        using var edit = view.TextBuffer.CreateEdit();
        edit.Replace(selection.Span, text);
        edit.Apply();
        return !edit.Canceled;
    }

    public async Task SetHighlightAsync(string filePath, TextRange? range, HighlightKind kind, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var buffer = FindBuffer(filePath);
        if (range == null || buffer == null)
        {
            HighlightStore.Clear();
            return;
        }
        HighlightStore.Set(buffer, SpanOf(buffer.CurrentSnapshot, range.Value), kind);
    }

    public async Task ClearHighlightsAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        HighlightStore.Clear();
    }

    public async Task SetClipboardTextAsync(string text, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        // Another program may hold the clipboard for a moment.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetText(text);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 5)
            {
                await Task.Delay(50, cancellationToken);
            }
        }
    }

    public Task ShowMessageAsync(string message, bool isWarning, CancellationToken cancellationToken) =>
        _infoBars.ShowAsync(message, isWarning, cancellationToken);

    /// <summary>An information bar with one button (Details) that runs <paramref name="onAction"/>; does not wait for the click.</summary>
    public Task ShowMessageWithActionAsync(string message, string actionLabel, Func<Task> onAction, CancellationToken cancellationToken) =>
        _infoBars.ShowWithActionAsync(message, actionLabel, onAction, cancellationToken);

    public System.Threading.Tasks.Task<bool> ConfirmAsync(string question, string confirmLabel, string declineLabel, CancellationToken cancellationToken) =>
        _infoBars.AskAsync(question, confirmLabel, declineLabel, cancellationToken);

    /// <summary>A question with one info-bar button per option; closing the bar answers null.</summary>
    public System.Threading.Tasks.Task<int?> ChooseAsync(string question, IReadOnlyList<string> options, CancellationToken cancellationToken) =>
        _infoBars.ChooseAsync(question, options, cancellationToken);

    public bool CanOpenFolder => _folders != null;

    /// <summary>
    /// Opens the folder in Open Folder mode (<see cref="IVsSolution7.OpenFolder"/>, as File > Open > Folder). The open
    /// solution or folder is closed first, asking to save unsaved files: false, with nothing changed, when the user
    /// cancels. Closing it ends this connection, and opening the folder connects again (EditorPluginClient.FollowWorkspaceAsync).
    /// </summary>
    public async System.Threading.Tasks.Task<bool> OpenFolderAsync(string folderPath, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (_folders == null || !Directory.Exists(folderPath)) return false;
        int closed = _solution.CloseSolutionElement((uint)__VSSLNSAVEOPTIONS.SLNSAVEOPT_PromptSave, null, 0);
        if (ErrorHandler.Failed(closed))
        {
            _log.Write($"Open folder '{folderPath}': the open solution stayed (0x{closed:X8}).");
            return false;
        }
        try
        {
            _folders.OpenFolder(folderPath);
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException)
        {
            // The open solution is already closed, and closing it ended the app's connection (FollowWorkspaceAsync): this
            // false may never reach the app, which then counts the request as done. The user is told here instead.
            _log.Write($"Opening the folder '{folderPath}' failed after the open solution was closed: {ex.Message}");
            await _infoBars.ShowAsync($"Contrepoint: Visual Studio could not open the folder '{folderPath}' ({ex.Message}). Open it with File > Open > Folder.", isWarning: true, CancellationToken.None);
            return false;
        }
    }

    public bool CanCloseDocument => true;

    /// <summary>Longest wait for Visual Studio to drop a closed document from its running documents.</summary>
    private static readonly TimeSpan CloseSettleTime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Closes the file's windows when it has no unsaved changes. INVARIANT: "closed" means Visual Studio no longer holds
    /// the document: a frame's close returns before its document leaves the running document table, and a file created
    /// at once over a deleted file's leftover tab was then shown as no text document ("opened … but not as a text
    /// document"; the 2026-12-19 e2e). So the answer waits, a short while, until the document is gone.
    /// </summary>
    public async System.Threading.Tasks.Task<CloseDocumentOutcome> CloseDocumentIfUnmodifiedAsync(string filePath, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var outcome = CloseUnmodified(filePath);
        if (outcome != CloseDocumentOutcome.Closed) return outcome;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (_documents.FindDocument(filePath) != null)
        {
            if (waited.Elapsed >= CloseSettleTime)
            {
                _log.Write($"'{filePath}' was closed, but Visual Studio still holds it after {CloseSettleTime.TotalSeconds:0} s.");
                break;
            }
            // Off the UI thread for a moment, so Visual Studio can finish the close.
            await System.Threading.Tasks.Task.Delay(50, cancellationToken).ConfigureAwait(false);
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        }
        return outcome;
    }

    /// <summary>The dirty check and the close of every window on the file, in one UI-thread step (the caller is on it).</summary>
    private CloseDocumentOutcome CloseUnmodified(string filePath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        // A tab Visual Studio restored for a file deleted since may have no document data yet: nothing in it can be
        // unsaved, and its window is still closed below (else the new file was shown in it as no text document).
        object? data = _documents.FindDocument(filePath);
        bool dirty = data != null && (data is IVsPersistDocData persisted && ErrorHandler.Succeeded(persisted.IsDocDataDirty(out int isDirty)) && isDirty != 0)
            || (FindBuffer(filePath) is { } buffer && _textDocuments.TryGetTextDocument(buffer, out ITextDocument document) && document.IsDirty);
        if (dirty) return CloseDocumentOutcome.Unsaved;
        var outcome = CloseDocumentOutcome.NotOpen;
        // Every window on it (Window > New Window opens more than one); a few at most.
        for (int i = 0; i < 8 && VsShellUtilities.IsDocumentOpen(_package, filePath, Guid.Empty, out _, out _, out IVsWindowFrame? frame) && frame != null; i++)
        {
            int closed = frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
            if (ErrorHandler.Failed(closed))
            {
                _log.Write($"Could not close '{filePath}' (0x{closed:X8}).");
                return CloseDocumentOutcome.Failed;
            }
            outcome = CloseDocumentOutcome.Closed;
        }
        return outcome;
    }

    public async System.Threading.Tasks.Task<bool> MoveToTrashAsync(string filePath, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        // Checked in the same UI-thread step as the close: unsaved typing is never closed away unsaved.
        // Closed and let go of before the file goes (the same settle wait as a create over a leftover tab).
        var outcome = await CloseDocumentIfUnmodifiedAsync(filePath, cancellationToken);
        if (outcome is CloseDocumentOutcome.Unsaved or CloseDocumentOutcome.Failed) return false;
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
            filePath, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        return true;
    }

    /// <summary>
    /// No symbols of Visual Studio's own: C# comes from Roslyn's syntax tree in the shared host (the same for every
    /// editor); other languages have no public symbol API here, so the core works from anchors and braces.
    /// </summary>
    public System.Threading.Tasks.Task<IReadOnlyList<DocumentSymbol>?> GetDocumentSymbolsAsync(string filePath, CancellationToken cancellationToken) =>
        System.Threading.Tasks.Task.FromResult<IReadOnlyList<DocumentSymbol>?>(null);

    /// <summary>
    /// References through Roslyn's semantic model of the loaded solution: the declarations named like the symbol (in
    /// the named type when given as "Type.Member"), at most three, then their references. Null when the solution has
    /// no such declaration, as in a folder opened without projects.
    /// </summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<ReferenceSite>?> FindReferencesAsync(string symbol, int maxSites, CancellationToken cancellationToken)
    {
        var solution = await LoadedSolutionAsync(cancellationToken);
        if (solution == null) return null;

        string head = symbol.Split('(')[0];
        string member = SymbolPathText.BaseIdentifier(head.Split('.').Last());
        int dot = head.LastIndexOf('.');
        string? container = dot > 0 ? SymbolPathText.BaseIdentifier(head.Substring(0, dot)) : null;
        if (member.Length == 0) return null;

        var declarations = new List<ISymbol>();
        foreach (var project in solution.Projects)
        {
            if (project.Language is not (LanguageNames.CSharp or LanguageNames.VisualBasic)) continue;
            var comparison = project.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var found = await SymbolFinder.FindSourceDeclarationsAsync(project, name => string.Equals(name, member, comparison), SymbolFilter.TypeAndMember, cancellationToken).ConfigureAwait(false);
            foreach (var declared in found)
            {
                if (container != null && !string.Equals(declared.ContainingType?.Name, container, comparison) && !string.Equals(declared.ContainingSymbol?.Name, container, comparison)) continue;
                if (!declarations.Contains(declared, SymbolEqualityComparer.Default)) declarations.Add(declared);
            }
            if (declarations.Count >= 3) break;
        }
        if (declarations.Count == 0 && container != null)
        {
            declarations = await GeneratedMembersAsync(solution, container, member, cancellationToken).ConfigureAwait(false);
        }
        if (declarations.Count == 0) return null;

        return await ReferenceSitesAsync(declarations.Take(3), solution, maxSites, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The members of that name in the types named <paramref name="container"/>, for a member only a source generator
    /// declares (an [ObservableProperty]'s property, a [RelayCommand]'s command): the declaration search leaves those
    /// out, the type itself has them.
    /// </summary>
    private static async System.Threading.Tasks.Task<List<ISymbol>> GeneratedMembersAsync(Solution solution, string container, string member, CancellationToken cancellationToken)
    {
        var members = new List<ISymbol>();
        foreach (var project in solution.Projects)
        {
            if (project.Language is not (LanguageNames.CSharp or LanguageNames.VisualBasic)) continue;
            var comparison = project.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var types = await SymbolFinder.FindSourceDeclarationsAsync(project, name => string.Equals(name, container, comparison), SymbolFilter.Type, cancellationToken).ConfigureAwait(false);
            foreach (var declared in types.OfType<INamedTypeSymbol>().SelectMany(type => type.GetMembers()))
            {
                if (declared.IsImplicitlyDeclared || !string.Equals(declared.Name, member, comparison)) continue;
                if (!members.Contains(declared, SymbolEqualityComparer.Default)) members.Add(declared);
            }
            if (members.Count >= 3) break;
        }
        return members;
    }

    /// <summary>
    /// References through Roslyn's semantic model, anchored to one file: the declarations in <paramref name="filePath"/>
    /// whose container chain ends with the symbol path's segments (namespaces optional), every overload, then the union
    /// of their references. A same-named member declared in another file is never included. Null when the loaded
    /// solution does not hold the file or the file declares no such symbol.
    /// </summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<ReferenceSite>?> FindReferencesInFileAsync(string filePath, string symbolPath, int maxSites, CancellationToken cancellationToken)
    {
        var solution = await LoadedSolutionAsync(cancellationToken);
        if (solution == null) return null;

        var wanted = SymbolPathText.Identifiers(symbolPath);
        if (wanted.Count == 0) return null;
        string member = wanted[wanted.Count - 1];
        string? container = wanted.Count > 1 ? wanted[wanted.Count - 2] : null;

        // Roslyn matches document paths exactly: "C:/App/../App/Foo.cs" would find no document.
        filePath = FilePaths.Normalize(filePath);
        var declarations = new List<ISymbol>();
        // A multi-targeted project is one Roslyn project (and compilation) per target framework.
        var projects = solution.GetDocumentIdsWithFilePath(filePath).Select(id => id.ProjectId).Distinct();
        foreach (var projectId in projects)
        {
            var project = solution.GetProject(projectId);
            if (project == null || project.Language is not (LanguageNames.CSharp or LanguageNames.VisualBasic)) continue;
            // A constructor is named after its type ("Type.Type" in a symbol path), but Roslyn names it .ctor.
            bool constructor = container != null && string.Equals(container, member, StringComparison.OrdinalIgnoreCase);
            var found = await SymbolFinder.FindSourceDeclarationsAsync(
                project,
                name => string.Equals(name, member, StringComparison.OrdinalIgnoreCase)
                    || (constructor && (name == WellKnownMemberNames.InstanceConstructorName || name == WellKnownMemberNames.StaticConstructorName)),
                SymbolFilter.TypeAndMember,
                cancellationToken).ConfigureAwait(false);
            foreach (var declared in found)
            {
                if (!declared.Locations.Any(l => l.IsInSource && l.SourceTree?.FilePath is { } path && FilePaths.SamePath(path, filePath))) continue;
                if (!ContainerChainEndsWith(declared, wanted)) continue;
                if (!declarations.Contains(declared, SymbolEqualityComparer.Default)) declarations.Add(declared);
            }
        }
        if (declarations.Count == 0) return null;

        // One symbol path only: overloads share their container chain and name, two same-named members of different
        // types in the file (a bare member path) do not, and the one declared first in this file wins. The chain is
        // compared by name, not symbol identity, so every target framework's compilation keeps its declarations; the
        // shared reference loop then deduplicates their sites by file and line.
        var chosen = declarations.OrderBy(d => FirstOffsetIn(d, filePath)).First();
        string chosenKey = DeclarationKey(chosen);
        var keyComparison = chosen.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var overloads = declarations.Where(d => string.Equals(DeclarationKey(d), chosenKey, keyComparison)).ToList();

        return await ReferenceSitesAsync(overloads, solution, maxSites, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The symbol's first declaration offset in <paramref name="filePath"/> (partial declarations elsewhere are not comparable).</summary>
    private static int FirstOffsetIn(ISymbol symbol, string filePath) =>
        symbol.Locations
            .Where(l => l.IsInSource && l.SourceTree?.FilePath is { } path && FilePaths.SamePath(path, filePath))
            .Select(l => l.SourceSpan.Start)
            .DefaultIfEmpty(int.MaxValue)
            .Min();

    /// <summary>
    /// The symbol's container chain and name, outermost first, the same in every compilation: "App.Repo`1.Get". A
    /// constructor (instance or static) is named after its type, as in a symbol path; a type carries its arity, so
    /// Repo and Repo&lt;T&gt; stay apart.
    /// </summary>
    private static string DeclarationKey(ISymbol symbol)
    {
        var chain = new List<string>();
        for (ISymbol? current = symbol; current != null; current = current.ContainingSymbol)
        {
            if (current is INamespaceSymbol { IsGlobalNamespace: true } || current is IModuleSymbol || current is IAssemblySymbol) break;
            chain.Add(current switch
            {
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } ctor => ctor.ContainingType.Name,
                INamedTypeSymbol type => type.MetadataName,
                _ => current.Name
            });
        }
        chain.Reverse();
        return string.Join(".", chain);
    }

    /// <summary>The symbol's names, innermost first (a constructor by its type's name), end with the wanted segments.</summary>
    private static bool ContainerChainEndsWith(ISymbol symbol, IReadOnlyList<string> wanted)
    {
        var chain = new List<string>();
        for (ISymbol? current = symbol; current != null; current = current.ContainingSymbol)
        {
            if (current is INamespaceSymbol { IsGlobalNamespace: true } || current is IModuleSymbol || current is IAssemblySymbol) break;
            chain.Add(current is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } ctor
                ? ctor.ContainingType.Name
                : current.Name);
        }
        if (wanted.Count > chain.Count) return false;
        for (int i = 0; i < wanted.Count; i++)
        {
            if (!string.Equals(wanted[wanted.Count - 1 - i], chain[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>The declarations' references, deduplicated by file and line, self-declarations/bodies left out, up to maxSites.</summary>
    private static async System.Threading.Tasks.Task<IReadOnlyList<ReferenceSite>> ReferenceSitesAsync(IEnumerable<ISymbol> declarations, Solution solution, int maxSites, CancellationToken cancellationToken)
    {
        var list = declarations.ToList();
        var bodySpans = new List<(string FilePath, int StartLine, int EndLine)>();
        var declaredAt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declared in list)
        {
            foreach (var loc in declared.Locations.Where(l => l.IsInSource))
            {
                if (loc.SourceTree?.FilePath is { } locPath)
                {
                    declaredAt.Add($"{locPath}:{loc.GetLineSpan().StartLinePosition.Line}");
                }
            }
            foreach (var syntaxRef in declared.DeclaringSyntaxReferences)
            {
                var lineSpan = syntaxRef.SyntaxTree.GetLineSpan(syntaxRef.Span, cancellationToken);
                if (syntaxRef.SyntaxTree.FilePath is { } syntaxPath)
                {
                    bodySpans.Add((syntaxPath, lineSpan.StartLinePosition.Line, lineSpan.EndLinePosition.Line));
                }
            }
        }

        var sites = new List<ReferenceSite>();
        if (maxSites <= 0) return sites;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declared in list)
        {
            foreach (var reference in await SymbolFinder.FindReferencesAsync(declared, solution, cancellationToken).ConfigureAwait(false))
            {
                foreach (var location in reference.Locations)
                {
                    // INVARIANT: code a source generator wrote (an [ObservableProperty]'s property, a [RelayCommand]'s
                    // command) is no usage to update, and its path is no file on disk: the host took it for a stale index
                    // and waited out its deadline on every such lookup (2026-12-19).
                    if (location.Document is SourceGeneratedDocument) continue;
                    string? path = location.Document.FilePath;
                    if (path == null) continue;
                    int line = location.Location.GetLineSpan().StartLinePosition.Line;
                    string key = $"{path}:{line}";
                    if (declaredAt.Contains(key) || IsInsideBody(bodySpans, path, line) || !seen.Add(key)) continue;
                    sites.Add(new ReferenceSite(path, line));
                    if (sites.Count >= maxSites) return sites;
                }
            }
        }
        return sites;
    }

    private static bool IsInsideBody(List<(string FilePath, int StartLine, int EndLine)> spans, string path, int line)
    {
        foreach (var span in spans)
        {
            if (line >= span.StartLine && line <= span.EndLine && FilePaths.SamePath(span.FilePath, path))
            {
                return true;
            }
        }
        return false;
    }

    // --- Diagnostics and the commit diff ---

    public event Action? ProblemsChanged;

    /// <summary>The Error List's entries, as the user sees them (its own filters, such as "Open Documents", apply).</summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<EditorDiagnostic>> GetProblemsAsync(CancellationToken cancellationToken)
    {
        // Requests arrive on a thread-pool thread, and the table's entries belong to the UI thread.
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        var table = await ErrorListAsync(cancellationToken);
        if (table == null) return Array.Empty<EditorDiagnostic>();
        var result = new List<EditorDiagnostic>();
        foreach (var entry in table.Entries)
        {
            if (!entry.TryGetValue(StandardTableKeyNames.DocumentName, out object document) || document is not string path || path.Length == 0) continue;
            int line = entry.TryGetValue(StandardTableKeyNames.Line, out object l) && l is int li ? li : 0;
            int column = entry.TryGetValue(StandardTableKeyNames.Column, out object c) && c is int ci ? ci : 0;
            var severity = entry.TryGetValue(StandardTableKeyNames.ErrorSeverity, out object s) && s is __VSERRORCATEGORY category
                ? category switch { __VSERRORCATEGORY.EC_ERROR => DiagnosticSeverity.Error, __VSERRORCATEGORY.EC_WARNING => DiagnosticSeverity.Warning, _ => DiagnosticSeverity.Information }
                : DiagnosticSeverity.Information;
            string? code = entry.TryGetValue(StandardTableKeyNames.ErrorCode, out object e) ? e as string : null;
            string text = entry.TryGetValue(StandardTableKeyNames.Text, out object t) ? t as string ?? "" : "";
            result.Add(new EditorDiagnostic(path, line, column, severity, string.IsNullOrEmpty(code) ? null : code, text));
        }
        return result;
    }

    /// <summary>
    /// A C# or VB file of the loaded solution gets Roslyn's compiler diagnostics (whether or not it is open); any
    /// other file gets its Error List entries. A file of a multi-target or shared project is one document per target
    /// framework, and an error may exist in only one of them (an API another target lacks, an #if branch), so every
    /// document of the path is checked and the diagnostics they share are listed once.
    /// </summary>
    public async System.Threading.Tasks.Task<IReadOnlyList<EditorDiagnostic>> GetFileDiagnosticsAsync(string filePath, CancellationToken cancellationToken)
    {
        // Roslyn matches document paths exactly: "C:/App/../App/Foo.cs" would find no document.
        filePath = FilePaths.Normalize(filePath);
        var solution = await LoadedSolutionAsync(cancellationToken);
        if (solution != null)
        {
            List<EditorDiagnostic>? found = null;
            foreach (var id in solution.GetDocumentIdsWithFilePath(filePath))
            {
                if (solution.GetDocument(id) is not { } document
                    || await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model) continue;

                found ??= new List<EditorDiagnostic>();
                found.AddRange(model.GetDiagnostics(cancellationToken: cancellationToken)
                    .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)
                    .Select(d =>
                    {
                        var at = d.Location.GetLineSpan().StartLinePosition;
                        var severity = d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning;
                        return new EditorDiagnostic(filePath, at.Line, at.Character, severity, d.Id, d.GetMessage());
                    }));
            }

            if (found != null) return found.Distinct().ToList();
        }

        return (await GetProblemsAsync(cancellationToken)).Where(d => FilePaths.SamePath(d.FilePath, filePath)).ToList();
    }

    private static readonly TimeSpan SolutionLoadWait = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Roslyn's view of the solution once IntelliSense has loaded it. Right after a solution opens (or Visual Studio
    /// restarts) the workspace is still filling up, and a lookup then misses whole projects. Waits at most
    /// <see cref="SolutionLoadWait"/>; after that the solution is used as far as it has loaded.
    /// </summary>
    private async System.Threading.Tasks.Task<Solution?> LoadedSolutionAsync(CancellationToken cancellationToken)
    {
        if (await _package.GetServiceAsync(typeof(SVsOperationProgress)) is IVsOperationProgressStatusService progress
            && progress.GetStageStatusForSolutionLoad(CommonOperationProgressStageIds.Intellisense) is { IsInProgress: true } stage)
        {
            _log.Write("Waiting for Visual Studio to finish loading the solution.");
            var loaded = stage.WaitForCompletionAsync();
            if (await Task.WhenAny(loaded, Task.Delay(SolutionLoadWait, cancellationToken)).ConfigureAwait(false) != loaded)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _log.Write($"The solution was still loading after {SolutionLoadWait.TotalSeconds:0}s; using what has loaded.");
            }
        }
        return _components.GetService<VisualStudioWorkspace>()?.CurrentSolution;
    }

    public async System.Threading.Tasks.Task<IReadOnlyList<string>?> FindDeclarationFilesAsync(string name, CancellationToken cancellationToken)
    {
        var solution = await LoadedSolutionAsync(cancellationToken);
        if (solution == null) return null;
        var files = new List<string>();
        foreach (var project in solution.Projects)
        {
            if (project.Language is not (LanguageNames.CSharp or LanguageNames.VisualBasic)) continue;
            var comparison = project.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            foreach (var declared in await SymbolFinder.FindSourceDeclarationsAsync(project, n => string.Equals(n, name, comparison), SymbolFilter.TypeAndMember, cancellationToken).ConfigureAwait(false))
            {
                // INVARIANT: regular documents only. A source generator's file is not on disk, and the host takes a name
                // declared only in missing files for a stale index and waits (up to 8 s). Visual Studio 18.13 names such a
                // file only among a partial class's parts, which causes no wait; 17.14 was not checked (1.1.0 item 5).
                files.AddRange(declared.Locations
                    .Where(l => l.IsInSource && l.SourceTree is { } tree && solution.GetDocument(tree) is { FilePath: not null } document
                        && document is not SourceGeneratedDocument)
                    .Select(l => l.SourceTree!.FilePath));
            }
        }
        return files.Count == 0 ? null : files.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task ShowDiffAsync(string leftPath, string rightPath, string title, string leftLabel, string rightLabel, CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (await _package.GetServiceAsync(typeof(SVsDifferenceService)) is not IVsDifferenceService diff)
        {
            throw new InvalidOperationException("Visual Studio's comparison service is not available.");
        }
        var options = (uint)(__VSDIFFSERVICEOPTIONS.VSDIFFOPT_LeftFileIsTemporary | __VSDIFFSERVICEOPTIONS.VSDIFFOPT_RightFileIsTemporary);
        var frame = diff.OpenComparisonWindow2(leftPath, rightPath, title, title, leftLabel, rightLabel, null, null, options);
        frame?.Show();
    }

    private IWpfTableControl? _errorTable;

    private async System.Threading.Tasks.Task<IWpfTableControl?> ErrorListAsync(CancellationToken cancellationToken)
    {
        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        if (_errorTable != null) return _errorTable;
        if (await _package.GetServiceAsync(typeof(SVsErrorList)) is not IErrorList errorList) return null;
        _errorTable = errorList.TableControl;
        _errorTable.EntriesChanged += OnErrorListChanged;
        return _errorTable;
    }

    // Named, so Dispose can unsubscribe them from the editor's services, which outlive this host.
    private void OnTextDocumentCreated(object? sender, Microsoft.VisualStudio.Text.TextDocumentEventArgs e) => Watch(e.TextDocument);

    private void OnTextDocumentDisposed(object? sender, Microsoft.VisualStudio.Text.TextDocumentEventArgs e)
    {
        Unwatch(e.TextDocument);
        DocumentClosed?.Invoke(e.TextDocument.FilePath);
    }

    private void OnErrorListChanged(object? sender, EntriesChangedEventArgs e) => ProblemsChanged?.Invoke();

    /// <summary>Starts listening to the Error List, so problem counts are pushed before anything asks for them.</summary>
    public System.Threading.Tasks.Task WatchProblemsAsync(CancellationToken cancellationToken) => ErrorListAsync(cancellationToken);

    public void Dispose()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (_selectionCookie != 0)
        {
            _selection.UnadviseSelectionEvents(_selectionCookie);
            _selectionCookie = 0;
        }
        _textDocuments.TextDocumentCreated -= OnTextDocumentCreated;
        _textDocuments.TextDocumentDisposed -= OnTextDocumentDisposed;
        foreach (var unwatch in _watched.Values.ToList()) unwatch();
        _watched.Clear();
        if (_errorTable != null) _errorTable.EntriesChanged -= OnErrorListChanged;
        // The static highlight holds a tracking span, and so its buffer, past this host.
        HighlightStore.Clear();
    }

    // IVsSelectionEvents: the active document frame changed.
    public int OnElementValueChanged(uint elementid, object varValueOld, object varValueNew)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (elementid != (uint)VSConstants.VSSELELEMID.SEID_DocumentFrame || varValueNew is not IVsWindowFrame frame) return VSConstants.S_OK;
        if (ErrorHandler.Failed(frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out object moniker)) || moniker is not string path) return VSConstants.S_OK;
        if (!IsFilePath(path)) return VSConstants.S_OK;

        var buffer = FindBuffer(path);
        if (buffer == null) return VSConstants.S_OK;
        int version = buffer.CurrentSnapshot.Version.VersionNumber;
        _log.Write($"Active editor switched: {path} (v{version})");
        ActiveDocumentChanged?.Invoke(path, version);
        return VSConstants.S_OK;
    }

    public int OnSelectionChanged(IVsHierarchy pHierOld, uint itemidOld, IVsMultiItemSelect pMISOld, ISelectionContainer pSCOld,
        IVsHierarchy pHierNew, uint itemidNew, IVsMultiItemSelect pMISNew, ISelectionContainer pSCNew) => VSConstants.S_OK;

    public int OnCmdUIContextChanged(uint dwCmdUICookie, int fActive) => VSConstants.S_OK;

    private void Watch(ITextDocument document)
    {
        if (_watched.ContainsKey(document)) return;
        var buffer = document.TextBuffer;
        EventHandler<TextContentChangedEventArgs> changed = (_, e) => OnBufferChanged(document, e);
        EventHandler<TextDocumentFileActionEventArgs> fileAction = (_, e) =>
        {
            if ((e.FileActionType & FileActionTypes.ContentSavedToDisk) != 0)
            {
                DocumentSaved?.Invoke(e.FilePath, document.TextBuffer.CurrentSnapshot.GetText());
            }
        };
        buffer.Changed += changed;
        document.FileActionOccurred += fileAction;
        _watched.Add(document, () =>
        {
            buffer.Changed -= changed;
            document.FileActionOccurred -= fileAction;
        });
    }

    private void Unwatch(ITextDocument document)
    {
        if (!_watched.TryGetValue(document, out var unwatch)) return;
        _watched.Remove(document);
        unwatch();
    }

    private void OnBufferChanged(ITextDocument document, TextContentChangedEventArgs e)
    {
        var before = e.Before;
        var edits = new List<TextEdit>(e.Changes.Count);
        foreach (var change in e.Changes)
        {
            var range = new TextRange(PositionOf(before, change.OldPosition), PositionOf(before, change.OldEnd));
            edits.Add(new TextEdit(range, change.NewText.Replace("\r\n", "\n")));
        }
        var after = e.After;
        DocumentChanged?.Invoke(new DocumentChange(document.FilePath, edits, after.Version.VersionNumber, () => after.GetText()));
    }

    private static TextPosition PositionOf(ITextSnapshot snapshot, int position)
    {
        var line = snapshot.GetLineFromPosition(position);
        return new TextPosition(line.LineNumber, position - line.Start.Position);
    }

    private static Span SpanOf(ITextSnapshot snapshot, TextRange range)
    {
        var start = PointAt(snapshot, range.Start);
        var end = PointAt(snapshot, range.End);
        return new Span(start.Position, Math.Max(0, end.Position - start.Position));
    }

    private ITextBuffer? FindBuffer(string filePath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        object? data = _documents.FindDocument(filePath);
        return data is IVsTextBuffer vsBuffer ? _adapters.GetDocumentBuffer(vsBuffer) : null;
    }

    private OpenDocument Snapshot(string filePath, ITextBuffer buffer)
    {
        var snapshot = buffer.CurrentSnapshot;
        bool dirty = _textDocuments.TryGetTextDocument(buffer, out ITextDocument document) && document.IsDirty;
        return new OpenDocument(filePath, snapshot.GetText(), snapshot.Version.VersionNumber, LanguageIds.Of(filePath), dirty);
    }

    private static SnapshotPoint PointAt(ITextSnapshot snapshot, TextPosition position)
    {
        // Past the last line is the end of the text (as VS Code's validatePosition): the range (last, 0)..(last + 1, 0) is a whole last line.
        if (position.Line >= snapshot.LineCount) return new SnapshotPoint(snapshot, snapshot.Length);
        int lineNumber = Math.Max(0, position.Line);
        var line = snapshot.GetLineFromLineNumber(lineNumber);
        return line.Start + Math.Max(0, Math.Min(position.Character, line.Length));
    }

    private static bool IsFilePath(string moniker) =>
        moniker.Length > 2 && Path.IsPathRooted(moniker) && moniker.IndexOfAny(Path.GetInvalidPathChars()) < 0 && !moniker.Contains("::");
}
