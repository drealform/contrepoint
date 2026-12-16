namespace WonderBuild.Hands.Host.Remote;

/// <summary>
/// The editor protocol (docs/editor-protocol.md): how the app's in-app Hands host talks to a thin editor plugin.
/// INVARIANT: the method names are also written in the plugins (contrepoint.nvim/lua/contrepoint); change both.
/// </summary>
public static class EditorProtocol
{
    /// <summary>The revision the app speaks; its own number, apart from the Hands protocol's.</summary>
    public const int Version = 1;

    /// <summary>The pipe the app serves for plugins of the default profile.</summary>
    public const string DefaultPipeName = "ContrepointEditor";

    /// <summary>The pipe for plugins of a profile: the default one, else the isolated profile's Hands pipe plus ".editor".</summary>
    public static string PipeName(string? profileRoot, string handsPipeName) =>
        profileRoot == null ? DefaultPipeName : handsPipeName + ".editor";

    public const string Auth = "editor/auth";
    public const string Hello = "editor/hello";

    public const string GetWorkspace = "editor/getWorkspace";
    public const string GetOpenDocument = "editor/getOpenDocument";
    public const string IsOpen = "editor/isOpen";
    public const string GetActiveEditor = "editor/getActiveEditor";
    public const string ShowDocument = "editor/showDocument";
    public const string Select = "editor/select";
    public const string GetDirtyFiles = "editor/getDirtyFiles";
    public const string SaveAll = "editor/saveAll";
    public const string ApplyEdit = "editor/applyEdit";
    public const string SaveDocument = "editor/saveDocument";
    public const string ReloadFromDisk = "editor/reloadFromDisk";
    public const string ReplaceSelection = "editor/replaceSelection";
    public const string SetHighlight = "editor/setHighlight";
    public const string ClearHighlights = "editor/clearHighlights";
    public const string SetClipboard = "editor/setClipboard";
    public const string ShowMessage = "editor/showMessage";
    public const string Confirm = "editor/confirm";
    public const string MoveToTrash = "editor/moveToTrash";
    public const string GetDocumentSymbols = "editor/getDocumentSymbols";
    public const string FindReferences = "editor/findReferences";
    public const string FindReferencesInFile = "editor/findReferencesInFile";
    public const string GetProblems = "editor/getProblems";
    public const string GetFileDiagnostics = "editor/getFileDiagnostics";
    public const string FindDeclarationFiles = "editor/findDeclarationFiles";
    public const string ShowDiff = "editor/showDiff";
    public const string WatchDocuments = "editor/watchDocuments";
    public const string Reveal = "editor/reveal";

    public const string ActiveDocumentChanged = "editor/activeDocumentChanged";
    public const string DocumentChanged = "editor/documentChanged";
    public const string DocumentSaved = "editor/documentSaved";
    public const string DocumentClosed = "editor/documentClosed";
    public const string ProblemsChanged = "editor/problemsChanged";
    public const string FocusBrain = "window/focusBrain";
    public const string Attach = "editor/attach";

    public const string ReasonStartup = "startup";
    public const string ReasonCommand = "command";
}
