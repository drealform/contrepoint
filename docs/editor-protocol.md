# Editor protocol

How the app talks to a thin editor plugin (Neovim first, JetBrains next) when the Hands host runs inside the app. The app runs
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
   missing token the plugin closes the connection. A native pipe has no token.
2. **Hello:** the app sends the request `editor/hello` `{ "appVersion": "1.0.2", "protocolVersion": 1, "appPid": 4242 }`.
   The plugin answers:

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
   - Paths are the plugin's own: POSIX paths in WSL, Windows paths in native Windows Neovim. The app maps WSL paths
     (below); the plugin never translates.
3. The app starts the in-app Hands host for this session and connects its Hands client to it.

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

Each maps to one `IEditorHost` member (`src/WonderBuild.Hands.Host/Editor/IEditorHost.cs`), whose comments are the
contract. `Document` is `{ "filePath", "text", "version", "languageId", "isDirty" }`; `languageId` is VS Code's name for
the language (`csharp`, `typescript`, `python`, ...).

| Method | Params | Result |
|---|---|---|
| `editor/getWorkspace` | — | `{ roots, name }` |
| `editor/getOpenDocument` | `{ filePath }` | `Document` or null when no buffer holds the file |
| `editor/isOpen` | `{ filePath }` | bool: shown in a window |
| `editor/getActiveEditor` | — | `{ document, cursor, selectedText, lineCount }` or null |
| `editor/showDocument` | `{ filePath }` | `Document`: opened and made current |
| `editor/select` | `{ filePath, range }` | null: selects the range, cursor centred |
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
| `editor/getFileDiagnostics` | `{ filePath }` | `Diagnostic[]` |
| `editor/findDeclarationFiles` | `{ name }` | file paths, or null when the name is unknown |
| `editor/showDiff` | `{ leftPath, rightPath, title, leftLabel, rightLabel }` | null |
| `editor/watchDocuments` | `{ filePaths }` | null; replaces the set of files whose changes are reported in full |
| `editor/reveal` | `{ deadlineMs }` | bool: the plugin brought its own tab or pane forward (terminal multiplexer or terminal tab) |

- **`DocumentSymbol`:** `{ name, detail, kind, range, selectionRange, children }`. `kind` is VS Code's numbering: LSP's
  `SymbolKind` minus one.
- **`Diagnostic`:** `{ filePath, line, column, severity: "error" | "warning" | "information", code, message }`, 0-based.
- **`symbol`** is `Type.Member` or a bare name; `symbolPath` may be namespace-qualified. The plugin resolves it with its
  language server (`workspace/symbol`, then `textDocument/references` without declarations).

## Notifications (plugin → app)

| Method | Params | When |
|---|---|---|
| `editor/activeDocumentChanged` | `{ filePath, version }` | another buffer became current |
| `editor/documentChanged` | `{ filePath, version, edits?, text? }` | a buffer changed. For a watched file (`editor/watchDocuments`): each change, with `edits` (`[{ range, text }]`, ranges in the text before the change; contrepoint.nvim sends one edit per notification) and `text` (after). `version` is the buffer's version when the notification is sent (Neovim's `changedtick` also counts the modified flag, so it may be past the change itself). For other files: at most every 300 ms, without either, only so the app re-reads the unsaved files |
| `editor/documentSaved` | `{ filePath, text }` | a buffer was written |
| `editor/documentClosed` | `{ filePath }` | a buffer was deleted or unloaded |
| `editor/problemsChanged` | — | diagnostics changed (at most every 300 ms) |
| `window/focusBrain` | — | the user asked to go to the app |
| `editor/attach` | `{ reason: "command" }` | the user ran a Contrepoint command: the app connects to this editor (asking first when it is on another workspace) |

## WSL paths

The app maps paths both ways when the session came through WSL (the discovery file names the distro):

| Plugin (Linux) | App (Windows) |
|---|---|
| `/mnt/c/Users/me/src/app/x.cs` | `C:\Users\me\src\app\x.cs` |
| `/home/me/src/app/x.cs` | `\\wsl.localhost\Ubuntu\home\me\src\app\x.cs` |

Every path field in both directions is mapped: `filePath`, `leftPath`, `rightPath`, `filePaths`, workspace `roots`,
and the paths inside results.

## Versioning

`protocolVersion` in `editor/hello` and its answer. A side that sees a newer version than its own keeps working with the
methods it knows and logs the difference; a method the other side lacks answers -32601, which the app treats as "not
offered" (an empty or null result) wherever the `IEditorHost` contract allows it.
