# Editor protocol

How the app talks to a thin editor plugin (VS Code, Neovim and Visual Studio; JetBrains next) when the Hands host runs inside the
app. The app runs
`WonderBuild.Hands.Host` with a `RemoteEditorHost`: every `IEditorHost` member becomes a request to the plugin, and the
plugin's editor events come back as notifications. The app's own Hands client then connects to that in-app host exactly
as it connects to an editor's Hands, so planning, applying and attaching do not
change.

The protocol has its own version, `EditorProtocol.Version` (1), apart from the Hands protocol's.

## Transport

| Where | Who listens | Who connects |
|---|---|---|
| Native (Windows, Linux, macOS) | the app, on a named pipe | the plugin |
| Neovim inside WSL, app on Windows | the plugin, on TCP `127.0.0.1` | the app, found through a discovery file |

- **Native pipe:** `ContrepointEditor` for the default profile; for an isolated profile, its Hands pipe name plus
  `.editor` (as the control pipe adds `.control`).
  - Windows: `\\.\pipe\ContrepointEditor`.
  - Linux and macOS: the Unix socket `<TMPDIR or /tmp>/CoreFxPipe_ContrepointEditor`, where .NET puts a named pipe.
  - Only the current user can open it. Any number of editors may be connected at once; each connection is one
    editor session.
  - Windows, the other way round: a program of another user could create the pipe's name before the app and get the
    hello's workspace. So once the app has claimed its editor pipe (its first instance, `FirstPipeInstance`: a second
    app that fails to claim it writes nothing) it writes a fresh random token (32 bytes, hex) to
    `%LOCALAPPDATA%\Contrepoint\pipe\<editor pipe name>.token` (an isolated profile: `<root>\Contrepoint\pipe\...`, as
    for the WSL folder below), before it takes the first editor. The folder and the file get a protected access list
    (the user, SYSTEM and Administrators; nothing inherited), since a profile root may lie in a folder other users can
    read; the token goes to a new randomly named `.tmp` file renamed over the old one (retried for about a second while
    a plugin holds the old one open), and the `.tmp` file is removed when that fails. When the file cannot be written
    the app still serves the pipe, its hello without a token (so no plugin answers), and tries again in the background.
    The file is kept when the app closes, so a program that takes the pipe's name while no app runs cannot show the
    token either; the next start writes a new one.
    The app sends the token in its hello as `pipeToken` (Session start). A plugin, once connected to the native pipe,
    reads the token file for the pipe it dialed, again for each connection, and fails closed:
    - With a token, the first line must be the app's `editor/hello` request whose `pipeToken` equals it (compared in
      constant time). Anything else first (a request, notification or response, a line that is not JSON, a line over
      4 KB) closes the connection unanswered, logged once (not on every retry). Until then the plugin answers nothing
      (no -32601 either), counts no connection and keeps retrying; a connection that sends no such hello within 10 s
      is closed.
    - No file, a file it cannot read, or `%LOCALAPPDATA%` unknown: the connection is closed unanswered. A missing file
      means no app of this version has served the pipe for this profile: an older app, or none started for it. The
      plugin tells its user once (until a connection succeeds) that the app is older than the plugin or not started
      for this profile, to update or restart it; a hello without any `pipeToken` (an older app, with a file left by a
      newer one) is told the same. It keeps retrying quietly, so it connects as soon as an app writes its token.
    - Every such refusal is quiet the first time: the app's pipe can take a connection before its token file is
      written, so a plugin may read the old token or none and be answered at its next try. It is logged, and told,
      only when attempts meet the same refusal again 1.5 s or more after the first (the next 2 s retry does).
    - Visual Studio also checks the pipe's owner (`CurrentUserPipe`), and connects with anonymous impersonation.
  - When nothing serves the pipe, the plugin may start the app and retry for a while.
- **WSL:** the plugin listens on `127.0.0.1` at a port the system picks, and writes a discovery file in the Windows
  user's profile: `%LOCALAPPDATA%\Contrepoint\wsl\<id>.json` (from WSL, `/mnt/c/Users/<user>/AppData/Local/...`; the
  plugin asks Windows for `%LOCALAPPDATA%` through `cmd.exe /c echo %LOCALAPPDATA%` and `wslpath`).
  - An app on an isolated profile (`--profile-root <root>`: tests, e2e) watches `<root>\Contrepoint\wsl` instead, as it
    serves its own editor pipe. A plugin reaches it only when told to (the Neovim plugin's `wsl_discovery_dir`).
  - Content: `{ "port": 43531, "token": "<random hex, at least 128 bits>", "distro": "Ubuntu", "pid": 1234,
    "protocolVersion": 1 }`.
  - Written to `<id>.json.tmp` and renamed, so the app never reads half a file; removed when the plugin stops.
  - The app watches the folder (without a name filter: the rename matters), connects to `127.0.0.1:<port>`, retrying
    for up to 5 s (WSL's localhost forwarding sets up a new port with a delay), and sends the token first (below).
  - A file whose port does not answer within that time is ignored until it changes.
  - contrepoint.nvim names it `nvim-<distro>-<pid>.json`, closes a connection that sends no token within 10 s, and
    lets a newer connection replace an older one only once it has sent the right token.
- **Framing:** JSON-RPC 2.0, one UTF-8 JSON object per line, ending in `\n`; blank lines are ignored, and so is a line
  that is not JSON (logged; no -32700, since the app never sends one). Both sides send
  requests (with an `id`, string or number) and notifications (without), interleaved; responses are matched by `id`.
  Unknown fields are ignored. Errors use the Hands protocol's codes (-32601 unknown method, -32602 bad parameter,
  -32603 failure with a readable message).

## Session start

1. **Token (WSL only):** the app's first line is the notification `editor/auth` `{ "token": "..." }`. On a wrong or
   missing token the plugin closes the connection. A native pipe sends no `editor/auth`: on Windows its token comes in
   the hello (`pipeToken`, below).
2. **Hello:** the app sends the request `editor/hello` `{ "appVersion": "1.0.2", "protocolVersion": 1, "appPid": 4242 }`,
   on a Windows native pipe with `"pipeToken": "<the token file's token>"` too (Transport; never over WSL, which has
   `editor/auth`). The plugin answers:

   ```json
   {
     "protocolVersion": 1,
     "hostKind": "neovim",
     "hostName": "Neovim",
     "hostVersion": "0.11.6",
     "pluginVersion": "0.1.0",
     "pid": 1234,
     "workspace": { "roots": ["/home/me/src/app"], "name": "app" },
     "capabilities": { "decorations": true, "diffView": true, "reliableSaveSignal": true, "problemsPush": true,
                       "diagnosticsForUnopenedFiles": false, "windowReload": false, "clipboardPaste": true },
     "reveal": true,
     "reason": "startup",
     "titleMarker": "[Contrepoint:app]",
     "keys": { "paste": "p", "save": ":w", "delete": "d" }
   }
   ```

   - `reason` is `startup` (the plugin connected on its own) or `command` (the user ran a Contrepoint command). It
     decides whether the app connects at once or asks first, as for `brain/attach`.
   - `reveal`: the plugin answers `editor/reveal` (below).
   - `titleMarker`: text the plugin keeps in its terminal or window title, so the app finds the window to focus.
   - `keys` (optional): what the user presses to paste, save and delete, named in the app's hints; passed on as
     `host/getInfo`'s `keys`. A key that is not a short one-line string is left out,
     and the app then names the usual key of its OS.
   - `knowledgeFiles`: no longer read (1.1.0). The app keeps the list of core knowledge files per workspace.
   - `capabilities.windowReload`: the plugin answers `window/reload` (below). The app's own Hands never offers it.
   - More capabilities, each optional (absent means not offered, and the app keeps to what it did before):
     - `windowActivation`: the plugin can raise its own window, given the app's activation token or without one
       (`editor/reveal`, below). The app's Hands then offers `editor/activateWindow`, and `editor/supportsWindowActivation`
       answers true.
     - `armedChange`: the plugin shows the armed change itself; the app sends `editor/setArmedChange` (below).
     - `showDiffs`: the plugin shows several comparisons in one view (`editor/showDiffs`); a commit's changes then go in
       one call, up to 200 files. Without it, one `editor/showDiff` per file, up to 20.
     - `choose`: the plugin answers `editor/choose`. Without it, `editor/confirm` asks for the first option only: a
       confirm cannot tell declining from closing it, so anything but confirming counts as no answer (nothing is
       remembered from it).
     - `openFolder`: the plugin answers `editor/openFolder`. The question about a folder that is part of a larger git
       repository then offers a third answer, "Open repository root", as VS Code's did; without it, only the other two.
     - `closeDocument`: the plugin answers `editor/closeDocument`. A file created over a tab left open on it after it
       was deleted on disk (a git reset) then closes that tab first and opens the file fresh, or is refused when the tab
       has unsaved changes. Without it, the tab is reloaded after the file is written, as before, which the editor can
       race (it may react to the new file itself), leaving the old text in the tab.
     - `restartLanguageServer`: the plugin answers `editor/restartLanguageServer`. The app then shows ↻ next to the errors.
   - `settings` (optional): the editor's own settings, an object by name. The app reads `defaultSolution` (a string: the
     solution the editor's C# support opens, as VS Code's `dotnet.defaultSolution`; absolute or relative to the first
     workspace folder; from a WSL plugin a Linux path, mapped as the other paths, and any other rooted path ignored) and `advanceOnSave` (a bool, true
     when absent: saving the armed change's file marks it applied, as VS Code's `wb.advanceOnSave`; when false, only a
     save sent with `advance` does), and `formatOnPasteLanguages` (language ids whose pastes the editor formats, as
     VS Code's `editor.formatOnPaste`: the app then leaves a paste's indentation as formatted instead of putting the
     armed indentation back). Other names are kept and ignored. Read once per session: a changed setting applies at the next connection.
   - Paths are the plugin's own: POSIX paths in WSL, Windows paths in native Windows Neovim. The app maps WSL paths
     (below); the plugin never translates.
3. The app starts the in-app Hands host for this session and connects its Hands client to it.

## Session end

- **The plugin leaves on purpose:** just before it closes the connection because its folder or solution closed or
  changed, its window or editor is closing, or the user disconnected, it sends `editor/leaving` `{ "reason": ... }`
  (`folderClosed`, `windowClosing` or `disconnect`; below), then closes once that line is written (at most about 1 s).
  The app's host then tells the app's Hands client the editor left (`window/hostDetaching`):
  no *Connection lost*; the same folder connects again without a question, another one asks first. Best effort: a
  notice that cannot be written, or one before the hello is answered, is not sent.
- **The connection just drops** (a crash, a killed editor, a plugin older than `editor/leaving`): the app's Hands
  client loses its connection without notice and the app reports *Connection lost*; every reconnect is asked about.
- **The app ends it** (the app closes): the app's own Hands client is told as above, and the plugin sees the
  connection close.

## Positions and text

- **Positions** are 0-based lines and UTF-16 code-unit columns, as in LSP and VS Code: `{ "line": 3, "character": 8 }`.
  A range is `{ "start": <position>, "end": <position> }`. Neovim works in byte columns, so the plugin converts.
- **Document text** is the buffer as the file would be written: lines joined with `\n`, or `\r\n` when the buffer's
  file format is `dos`, plus a final line ending when the write would add one (Neovim's `eol` or `fixeol`, unless
  `binary`). An edit that removes the final line ending turns both off for that buffer.
- **Line count** counts the empty line after a final line ending, as VS Code does: `"a\n"` has 2 lines.
- **Version** is a number that grows with every change of the buffer: Neovim's `b:changedtick`.
- **Text sent to the plugin** may use `\n` or `\r\n`; the plugin inserts it in the buffer's own line endings.

## Requests (app → plugin)

Each maps to one `IEditorHost` member (`src/WonderBuild.Hands.Plugin/Editor/IEditorHost.cs`), whose comments are the
contract. `Document` is `{ "filePath", "text", "version", "languageId", "isDirty" }`; `languageId` is VS Code's name for
the language (`csharp`, `typescript`, `python`, ...).

| Method | Params | Result |
|---|---|---|
| `editor/getWorkspace` | — | `{ roots, name }` |
| `editor/getOpenDocument` | `{ filePath }` | `Document` or null when no buffer holds the file |
| `editor/isOpen` | `{ filePath }` | bool: shown in a window |
| `editor/getActiveEditor` | — | `{ document, cursor, selectedText, lineCount }` or null |
| `editor/showDocument` | `{ filePath, keepFocus? }` | `Document`: opened and made current. `keepFocus: true` (a direct apply) leaves the keyboard in the terminal the app runs in, when the editor runs it in one; a plugin may ignore it |
| `editor/select` | `{ filePath, range, keepFocus? }` | null: selects the range, cursor centred. `keepFocus` as for `editor/showDocument`; the cursor alone is then enough |
| `editor/getDirtyFiles` | — | file paths with unsaved changes |
| `editor/saveAll` | — | bool |
| `editor/applyEdit` | `{ filePath, range, text, expectedVersion }` | the new version, or null when the buffer is not at `expectedVersion` or the edit failed. Checked and applied in one step; the buffer is not saved; one undo step |
| `editor/saveDocument` | `{ filePath, expectedVersion? }` | bool; false when the version moved on |
| `editor/reloadFromDisk` | `{ filePath, expectedVersion? }` | bool: the buffer becomes the file on disk, unsaved changes dropped |
| `editor/replaceSelection` | `{ text }` | bool; false when there is no current editor |
| `editor/setHighlight` | `{ filePath, range or null, kind: "change" or "delete" }` | null; one highlight at a time |
| `editor/clearHighlights` | — | null |
| `editor/setClipboard` | `{ text }` | null |
| `editor/showMessage` | `{ message, isWarning }` | null; never blocks |
| `editor/confirm` | `{ question, confirmLabel, declineLabel }` | bool, true for `confirmLabel`; never blocks the editor |
| `editor/moveToTrash` | `{ filePath }` | bool. False, with nothing closed or deleted, when the buffer has unsaved changes or no trash is available. Closes the buffer, then moves the file to the system's trash; never deletes for good |
| `editor/getDocumentSymbols` | `{ filePath }` | `DocumentSymbol[]` or null when no language server knows the file |
| `editor/findReferences` | `{ symbol, maxSites }` | `[{ filePath, line }]` (0-based line) or null when the symbol is unknown; declarations left out |
| `editor/findReferencesInFile` | `{ filePath, symbolPath, maxSites }` | as above, for the symbol declared in that file, every overload |
| `editor/getProblems` | — | `Diagnostic[]`, all buffers |
| `editor/getFileDiagnostics` | `{ filePath }` | `Diagnostic[]`, or `{ diagnostics: [], noSource: true }` when nothing can report diagnostics for the file (see below) |
| `editor/findDeclarationFiles` | `{ name }` | file paths, or null when the name is unknown |
| `editor/showDiff` | `{ leftPath, rightPath, title, leftLabel, rightLabel }` | null |
| `editor/watchDocuments` | `{ filePaths }` | null; replaces the set of files whose changes are reported in full |
| `editor/reveal` | `{ deadlineMs, activationToken? }` | bool: the plugin brought its own tab or pane forward (terminal multiplexer or terminal tab), or raised its window (below) |
| `editor/showDiffs` | `{ title, pairs: [{ left, right, label }] }` | null: every pair in one view; only when the hello offered `showDiffs` |
| `editor/choose` | `{ question, options }` | the index of the option picked, or null when dismissed; never blocks the editor; only when the hello offered `choose` |
| `editor/openFolder` | `{ path }` | bool: the editor opens the folder as its workspace (false when it cannot, or the user kept the open one). It may close this connection to do so and connect again for the new folder, as after any workspace change; a connection that drops after the request counts as true. Only when the hello offered `openFolder` |
| `editor/closeDocument` | `{ filePath, onlyIfUnmodified: true }` | `{ closed, reason? }`: closes the file's tabs or buffer only when it has no unsaved changes, checked by the editor in the same step as the close; never asks, never saves. Not closed: `reason` `unsaved`, or `notOpen` when no tab or buffer holds the file (none for another failure). `onlyIfUnmodified` must be true (an error otherwise): there is no other close. Only when the hello offered `closeDocument` |
| `editor/restartLanguageServer` | `{}` | `true` when a restart began, else `false`: starts the language server behind the shown errors again, for errors that are not there (a server can miss a file just created). The errors that remain come with `editor/problemsChanged` as usual. |
| `window/reload` | `{ discardUnsaved }` | `{ scheduled, discarded }`, answered before the editor restarts; only when the hello offered `windowReload` |

- **`DocumentSymbol`:** `{ name, detail, kind, range, selectionRange, children }`. `kind` is VS Code's numbering: LSP's
  `SymbolKind` minus one.
- **`Diagnostic`:** `{ filePath, line, column, severity: "error" | "warning" | "information", code, message }`, 0-based.
- **`noSource`** (optional, plugin 0.1.3 and later): no diagnostic source serves the file. In Neovim, no language server
  is attached to its buffer and no other source (a linter) has published for it or for any buffer of its filetype (a
  file just created is still served when its filetype's linter has run before), or no buffer holds the file and no
  source has published for its filetype. The app reads a file's errors once the editor's diagnostics have been quiet a while (2 s); when every file it asks about says
  `noSource`, it waits only 300 ms (a server can attach a moment after a file opens), then asks again and waits the
  usual time after all if a source has attached meanwhile. A plain list is read as served, so a plugin that never
  sends the object, and an app that does not know it (it reads the object as an empty list), behave as before.
- **`editor/getDocumentSymbols`** may also answer `{ notReady: true }`: the plugin's language server cannot answer yet
  (VS Code cannot tell "loading" from "no symbols", so its plugin says it for every empty answer). Null still means no
  provider, and a list, even an empty one, is final. On `notReady` the app waits, as VS Code Hands did:
  - Moving to a change: a C# file is not waited for: it is read at once with the app's own C# parser, whose symbols
    have the C# server's shape (a server loading a solution can take a minute). Any other kind is asked again after
    150 and 300 ms; then, for a kind of file that has returned symbols this session, after 1, 2, 4, 6 and 7 s (about
    20 s). Still not ready: a kind that has returned symbols gets none, so the change is refused rather than guessed;
    any other kind is treated as having no provider (anchors and braces).
  - The symbol map: once per session, before its first outline, the app asks up to 3 of its `.cs` files and 3 of its
    `.ts` files every second until one answers with something other than `notReady`, for up to 60 s. A not-ready
    file is then outlined without symbols (C# with the app's parser), and kept only when its language has answered.
  - A plugin that never sends `notReady` is asked as before: once per file, plus one probe of each language per session.
- **`activationToken`** (in `editor/reveal`, only to a plugin that offered `windowActivation`): the token the app holds
  right after the user clicked it (Wayland's activation token, at most 1024 characters, one line), absent when it has
  none. The plugin raises its window with it, or without it where the system allows (VS Code's `code -r` under
  XWayland), and answers false when it could not. A plugin that offers both `reveal` and `windowActivation` raises its
  window and brings its tab forward.
- **`window/reload`** is for test windows, which hold no user work: the e2e runner sends it, serving the editor pipe in
  the app's place while no app runs, to restart the window with the newest installed plugin. The app never sends it.
- **`symbol`** is `Type.Member` or a bare name; `symbolPath` may be namespace-qualified. The plugin resolves it with its
  language server (`workspace/symbol`, then `textDocument/references` without declarations).

## Notifications (plugin → app)

| Method | Params | When |
|---|---|---|
| `editor/activeDocumentChanged` | `{ filePath, version }` | another buffer became current |
| `editor/documentChanged` | `{ filePath, version, edits?, text? }` | a buffer changed. For a watched file (`editor/watchDocuments`): each change, with `edits` (`[{ range, text }]`, ranges in the text before the change; contrepoint.nvim sends one edit per notification) and `text` (after). `version` is the buffer's version when the notification is sent (Neovim's `changedtick` also counts the modified flag, so it may be past the change itself). For other files: at most every 300 ms, without either, only so the app re-reads the unsaved files |
| `editor/documentSaved` | `{ filePath, text, advance?, automatic? }` | a buffer was written. `advance: true` when the user saved with the plugin's "save and mark the change applied" command, which marks the armed change applied whatever `advanceOnSave` says. `automatic: true` when the editor saved by itself (VS Code's `files.autoSave`, after a delay or when the focus leaves): the armed change then stays armed. A plugin that cannot tell leaves it out |
| `editor/documentClosed` | `{ filePath }` | a buffer was deleted or unloaded |
| `editor/problemsChanged` | — | diagnostics changed (at most every 300 ms) |
| `window/focusBrain` | — | the user asked to go to the app |
| `editor/attach` | `{ reason: "command" }` | the user ran a Contrepoint command: the app connects to this editor (asking first when it is on another workspace) |
| `editor/leaving` | `{ reason }`: `folderClosed`, `windowClosing` or `disconnect` | sent last, just before the plugin closes the connection on purpose (Session end): the folder or solution closed or changed, the window or editor is closing (VS Code's deactivate, Visual Studio's package close, Neovim's `VimLeavePre`), or the user disconnected (`:Contrepoint disconnect`). Not sent on a crash or any other drop. Older plugins never send it, so the app reports their every drop as lost |

## Notifications (app → plugin)

| Method | Params | When |
|---|---|---|
| `editor/setArmedChange` | `{ filePath, range, expectedText }`, or null to clear | a change was armed (the range it targets and the text it expects there) or disarmed; only when the hello offered `armedChange` |
| `editor/attached` | `{}` | the app's Hands client connected to this session: the app works with this editor now (a new client replacing one sends it again) |
| `editor/detached` | `{}` | that Hands client left (the app closed, or went to another editor); sent after `editor/attached`, in the order the app came and went. Not sent when the session itself ends: the connection closes then |
| `editor/showApp` | `{}` | the user saved the armed change, so the app is next. A plugin that runs the app in one of its own terminals shows that terminal and gives it the keyboard, and otherwise does nothing: an app with a window raises it itself |

A plugin ignores app → plugin notifications it does not know (contrepoint.nvim logs them at debug level only).

## Requests (plugin → app)

| Method | Params | Result |
|---|---|---|
| `window/closeBrain` | — | `{ outcome }`: `closing`, `cancelled` (the app's user kept it open), `noAnswer` (no answer within 10 s; left as it is) or `notAttached` (the app works with another editor or none: nothing was asked) |

- `window/closeBrain` is the editor's Close (Visual Studio's Close Contrepoint App): the app asks its own user first when
  there is work to lose, as for `window/closeBrain` in the Hands protocol, and answers before it closes. A connection that
  drops before the answer means it closed. An app older than the request answers -32601. contrepoint.nvim sends none.

## WSL paths

The app maps paths both ways when the session came through WSL (the discovery file names the distro):

| Plugin (Linux) | App (Windows) |
|---|---|
| `/mnt/c/Users/me/src/app/x.cs` | `C:\Users\me\src\app\x.cs` |
| `/home/me/src/app/x.cs` | `\\wsl.localhost\Ubuntu\home\me\src\app\x.cs` |

Every path field in both directions is mapped: `filePath`, `leftPath`, `rightPath`, `left`, `right`, `filePaths`, `path`,
workspace `roots`, and the paths inside results.

## Visual Studio

The extension serves no Hands pipe: it connects to the editor pipe of the app its window starts (`ContrepointEditor`;
with `WB_HANDS_PIPE` and `WB_BRAIN_PROFILE_ROOT`, that pipe name plus `.editor`; `WB_HANDS_PIPE` without a profile
connects nowhere) and answers this protocol from its `VsEditorHost` (`EditorPluginConnection`, `EditorPluginClient` in
`WonderBuild.Hands.Plugin/Remote`).
- **Connecting:** at start and every 2 s while not connected and a solution or folder is open, with reason `startup`.
  Open and Show or Open (Ctrl+Alt+D) connect with reason `command`, or send `editor/attach` when connected; when no app
  answers they start one and wait for it up to 60 s. A pipe whose owner is another user is not used
  (`CurrentUserPipe`, `GetSecurityInfo`), and the pipe token is checked as every plugin does (Transport; the token file
  of the profile in `WB_BRAIN_PROFILE_ROOT`, else `%LOCALAPPDATA%`).
- **Another workspace:** when a solution or folder opens whose folder is not the one the hello announced, the extension
  closes the connection and connects again with reason `startup`, as contrepoint.nvim does after `:cd`; the app asks
  before it switches. Closing the solution or folder ends the connection, as closing a folder in VS Code does; the app
  waits, and the next solution or folder connects again.
- **Hello:** `hostKind` `visualstudio`, Visual Studio's process id, no `titleMarker`, no `keys`, `reveal` false,
  `windowReload` in test windows
  (`WB_AUTOMATION_PIPE` set), where `window/reload` restarts Visual Studio. `choose`, `openFolder` and `closeDocument` are offered; `restartLanguageServer` is not (nothing to restart).
  `settings.defaultSolution` is the open solution's path (none in Open Folder mode), so the app checks that
  solution's projects only.
- **Open folder:** `editor/openFolder` closes the open solution or folder (Visual Studio asks to save unsaved files;
  cancelling answers false) and opens the folder in Open Folder mode (`IVsSolution7.OpenFolder`). The close ends the
  connection before the answer, and the opened folder connects again (Another workspace, above). contrepoint.nvim
  answers true, then runs `:cd` (`:tcd` when the tab has its own folder), which reconnects as any `:cd` does.
- **Close document:** `editor/closeDocument` closes every window on the document without saving
  (`FRAMECLOSE_NoSave`) only when its running document table entry and text buffer are not dirty, in one UI-thread
  step; a document in the table with no window answers `notOpen`. contrepoint.nvim deletes the buffer
  (`nvim_buf_delete` without force) only when it is not `modified`, in the same main-loop step.
- **Watched files:** changes of files named in `editor/watchDocuments` go out in full, one notification per change;
  others at most every 300 ms without `edits` or `text`; `editor/problemsChanged` at most every 300 ms.

## VS Code

The extension (`WonderBuild.Hands/src/plugin`) serves no Hands pipe either: it connects to the app's editor pipe
(`ContrepointEditor`; with `wb.pipeName` and `wb.brainProfileRoot`, that pipe name plus `.editor`) and answers this
protocol from VS Code's APIs (`VsCodeEditor`, `EditorEvents`, `PipeEditorClient` / `WslEditorListener`). VS Code's
positions are UTF-16 already; `version` is the document's `version`.
- **Connecting:** at start and every 2 s while not connected and a folder is open, with reason `startup`. Open and
  Show or Open (Ctrl+Alt+D) connect with reason `command`, or send `editor/attach` when connected; when no app answers
  they start one (the launcher: settings, development builds, the shared app folder, else the download offer) and
  wait for it up to 60 s. A window without a folder does not connect. On Linux and macOS a socket of another user is
  never used. On Windows the token file (Transport, above) is found under `process.env.LOCALAPPDATA`, or under
  `wb.brainProfileRoot` for an isolated window (`editorPipe.ts`), and checked by `PipeEditorClient` before the hello
  is answered (lines up to 4 KB until then); no other process runs. The update-or-restart notice is a warning
  message, not shown in test windows.
- **contrepoint.nvim on Windows:** likewise, in `transport.lua`, `rpc.lua` and `init.lua`: the token file is under
  `$LOCALAPPDATA\Contrepoint\pipe`, or under the `pipe_token_dir` option for an app on an isolated profile. A pipe
  connection becomes the session's (and stops the retries) only once the hello carried the token.
- **Another workspace:** when the window's folders change to others than the hello announced, the connection closes
  and connects again with reason `startup`. Closing or changing the first folder restarts VS Code's extensions, which
  ends the connection; the app waits, and the restarted extension connects again for the new folder.
- **WSL (Remote - WSL):** the extension runs inside the distribution (`WSL_DISTRO_NAME` set), so it listens on
  `127.0.0.1` and writes `vscode-<distro>-<pid>.json` into the Windows user's `%LOCALAPPDATA%\Contrepoint\wsl`, as
  contrepoint.nvim does; a connection that sends no right token within 10 s (or no hello within 10 s after it) is
  closed, a line longer than 4 KB before the token closes it too, and a newer one replaces an older one only after its
  token and hello. A command first gives a running app 2 s to find the file and connect; one that finds no app starts the Windows app of its version from the
  shared app folder (`%LOCALAPPDATA%\Contrepoint\app`) and waits for it. A folder change writes a new file (new port
  and token).
- **Hello:** `hostKind` from VS Code's application name (`vscode`, or `cursor`, `windsurf`, `vscodium` for those
  forks), the extension host's process id (the app finds the window through its parents), no `titleMarker`, `reveal`
  false, `keys` (Ctrl+V or Cmd+V, Ctrl+S or Cmd+S, Delete), `settings`
  `advanceOnSave` (`wb.advanceOnSave`), `defaultSolution` (`dotnet.defaultSolution`, when set) and
  `formatOnPasteLanguages` (the languages whose `editor.formatOnPaste` is on). Capabilities: all of the Hands ones
  (`diagnosticsForUnopenedFiles` too), `armedChange`, `showDiffs`, `choose`, `openFolder`, `closeDocument`; `restartLanguageServer` while the C# extension is on (`dotnet.restartServer`); `windowActivation` on Linux
  where VS Code takes a token or may raise itself (`wb.raiseWithCommandLine` under XWayland); `windowReload` only in
  test windows (`wb.automationPipe` set).
- **Requests:** `editor/getDocumentSymbols` answers `{ notReady: true }` for every empty answer. `editor/applyEdit` is
  one workspace edit, which VS Code applies only at the version the extension knows. `editor/getFileDiagnostics` opens
  the file without showing it and answers its current list (no `noSource`). `editor/findReferences*` and
  `editor/findDeclarationFiles` give the language service's paths as they are, files no longer on disk included.
  `editor/findReferences` also asks at a declaration in a source generator's file (`roslyn-source-generated`), but no
  answer names such a file.
  `editor/showDiffs` is VS Code's multi-file diff (`vscode.changes`). `editor/choose` and `editor/confirm` are
  notifications with buttons. `editor/openFolder` opens only the git repository the workspace is part of (a folder
  with `.git` that holds a workspace folder; false for any other), answering true first. `editor/closeDocument`
  answers `unsaved` for a dirty document without closing anything, else closes the file's tabs (`tabGroups.close`,
  either side of a diff included); typing that reaches the window between that check and the close makes VS Code ask
  to save, and the answer is then `unsaved` whatever the user picked.
- **Workspace boundary:** requests that open, show, change, save, reload, trash or read the symbols or diagnostics of a
  file answer an error for a file outside the workspace folders (after resolving `..` and symlinks) unless the user has
  it open in a tab; a diff side may also be a file the app wrote for a commit's diff (`<temp>/Contrepoint/commit-diff`).
  `editor/getOpenDocument` answers null for such a file; `editor/isOpen` answers as before.
- **Armed change:** `editor/setArmedChange` feeds a paste provider: a paste over the armed range (kept in step with
  edits above it) inserts the armed text when the clipboard holds the same code with other whitespace.
- **Events:** watched files' changes go out in full, all of one VS Code change event in one notification (ranges in the
  text before it); others at most every 300 ms without `edits` or `text`; `editor/problemsChanged` at most every
  300 ms. Save and Mark Change Applied (`wb.saveAndAdvance`, Ctrl+Alt+S) saves with `advance: true` (a file already
  saved sends `editor/documentSaved` with `advance` at once).
- **Startup warm-up:** outside the protocol. In a workspace where the app connected before (`wb.warmupOnStartup`
  `auto`; `always`, `never`), the extension asks VS Code's document-symbol providers for the workspace's code files
  (git's list, the outline's excludes, the first 3,000 in path order, 4 at a time, after a few files of C# and
  TypeScript first answer), so the app's `editor/getDocumentSymbols` later finds warm language servers. For every
  editor, the app's host starts a background outline build when the app attaches (`HandsCommands.WarmSymbolMapAsync`).

## Versioning

`protocolVersion` in `editor/hello` and its answer. A side that sees a newer version than its own keeps working with the
methods it knows and logs the difference; a method the other side lacks answers -32601, which the app treats as "not
offered" (an empty or null result) wherever the `IEditorHost` contract allows it.
