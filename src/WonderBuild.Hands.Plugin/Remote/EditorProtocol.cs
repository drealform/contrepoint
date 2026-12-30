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

    /// <summary>Several comparisons in one view (<c>{ title, pairs }</c>), offered by capability <c>showDiffs</c>.</summary>
    public const string ShowDiffs = "editor/showDiffs";

    /// <summary>Asks the user to pick one option (<c>{ question, options }</c>, answered by index or null), offered by capability <c>choose</c>.</summary>
    public const string Choose = "editor/choose";

    /// <summary>Opens a folder as the editor's workspace (<c>{ path }</c>, answered true or false), offered by capability <c>openFolder</c>.</summary>
    public const string OpenFolder = "editor/openFolder";

    /// <summary>
    /// Closes a file's tabs or buffer only when it has no unsaved changes (<c>{ filePath, onlyIfUnmodified: true }</c>,
    /// answered <c>{ closed, reason? }</c>, reason <c>unsaved</c> or <c>notOpen</c>); never prompts, never saves.
    /// Offered by capability <c>closeDocument</c>.
    /// </summary>
    public const string CloseDocument = "editor/closeDocument";

    /// <summary><see cref="CloseDocument"/>'s reason: the buffer has unsaved changes, so it was kept.</summary>
    public const string CloseReasonUnsaved = "unsaved";

    /// <summary><see cref="CloseDocument"/>'s reason: the editor has no tab or buffer of the file.</summary>
    public const string CloseReasonNotOpen = "notOpen";

    /// <summary>
    /// Restarts the language server whose errors the editor shows (<c>{}</c>, answered true when a restart began): a server
    /// can miss a file just created and report errors that are not there. Offered by capability <c>restartLanguageServer</c>.
    /// </summary>
    public const string RestartLanguageServer = "editor/restartLanguageServer";

    /// <summary>App → plugin notification: the armed change (<c>{ filePath, range, expectedText }</c>, null params to clear), capability <c>armedChange</c>.</summary>
    public const string SetArmedChange = "editor/setArmedChange";

    /// <summary>App → plugin notification, params <c>{}</c>: the app's Hands client connected to this session (the app works with this editor now).</summary>
    public const string Attached = "editor/attached";

    /// <summary>App → plugin notification, params <c>{}</c>: the app's Hands client left this session (after <see cref="Attached"/>).</summary>
    public const string Detached = "editor/detached";

    /// <summary>
    /// App → plugin notification, params <c>{}</c>: the user saved the armed change, so the app is next. An editor whose
    /// own terminal runs the app shows that terminal and gives it the keyboard; the apps with a window raise it themselves.
    /// </summary>
    public const string ShowApp = "editor/showApp";

    public const string CapabilityWindowActivation = "windowActivation";
    public const string CapabilityArmedChange = "armedChange";
    public const string CapabilityShowDiffs = "showDiffs";
    public const string CapabilityChoose = "choose";
    public const string CapabilityOpenFolder = "openFolder";
    public const string CapabilityCloseDocument = "closeDocument";
    public const string CapabilityRestartLanguageServer = "restartLanguageServer";

    /// <summary>
    /// Restarts the editor window (<c>{ discardUnsaved }</c>, answered <c>{ scheduled, discarded }</c> before the restart),
    /// offered by a plugin in a test window (capability <c>windowReload</c>). The app never sends it; the e2e runner
    /// does, serving the editor pipe in the app's place while no app runs.
    /// </summary>
    public const string ReloadWindow = "window/reload";

    public const string ActiveDocumentChanged = "editor/activeDocumentChanged";
    public const string DocumentChanged = "editor/documentChanged";
    public const string DocumentSaved = "editor/documentSaved";
    public const string DocumentClosed = "editor/documentClosed";
    public const string ProblemsChanged = "editor/problemsChanged";
    public const string FocusBrain = "window/focusBrain";
    public const string Attach = "editor/attach";

    /// <summary>
    /// Plugin → app notification <c>{ reason }</c>, sent just before the plugin closes its connection on purpose: its
    /// folder closed or changed, its window or editor is closing, or the user disconnected. Only after it does the app
    /// hear that the editor left (<c>window/hostDetaching</c>); a connection that drops without it is a lost one. Best
    /// effort: plugins older than it never send it.
    /// </summary>
    public const string Leaving = "editor/leaving";

    /// <summary><see cref="Leaving"/>'s reason: the folder or solution closed, or another one opened.</summary>
    public const string LeavingFolderClosed = "folderClosed";

    /// <summary><see cref="Leaving"/>'s reason: the editor window (or the editor) is closing.</summary>
    public const string LeavingWindowClosing = "windowClosing";

    /// <summary><see cref="Leaving"/>'s reason: the user disconnected from the app.</summary>
    public const string LeavingDisconnect = "disconnect";

    /// <summary>
    /// A request from the plugin: the user asked to close the app from the editor. The app asks its own user first when
    /// there is work to lose, as for an editor's Close in the Hands protocol, and answers <c>{ outcome }</c>.
    /// </summary>
    public const string CloseApp = "window/closeBrain";

    /// <summary>The app is closing (or its connection dropped before it answered).</summary>
    public const string CloseOutcomeClosing = "closing";

    /// <summary>The app's user kept it open.</summary>
    public const string CloseOutcomeCancelled = "cancelled";

    /// <summary>The app's user did not answer in time; the app is left as it is.</summary>
    public const string CloseOutcomeNoAnswer = "noAnswer";

    /// <summary>The app is not connected to this editor (it works with another one, or with none): nothing was asked.</summary>
    public const string CloseOutcomeNotAttached = "notAttached";

    public const string ReasonStartup = "startup";
    public const string ReasonCommand = "command";
}
