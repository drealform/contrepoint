# Contrepoint

The editor extension of [Contrepoint](https://github.com/drealform/contrepoint). Contrepoint is a desktop
app that plans code changes with the language model you choose. This extension connects it to your editor, so the
app can read the workspace, then locate, apply and verify each change in the editor, where you see it happen.

Works in Cursor, VSCodium, Windsurf and VS Code.

## Requirements

- **The Contrepoint app.** This extension starts it and connects to it, but does not include it. Download it from the
  [releases page](https://github.com/drealform/contrepoint/releases), unpack it anywhere, and point your **user**
  settings at it:
  - **Windows 10 or 11, x64:** `contrepoint-wpf-win-x64.zip` runs as is; `contrepoint-wpf-win-x64-small.zip` is
    smaller and needs the .NET Desktop Runtime 8 or later. Set `wb.appExecutablePath` to its `Contrepoint.Wpf.exe`.
  - **Linux x64 (experimental):** `contrepoint-godot-linux-x64.tar.gz`. Set `wb.appKind` to `godot` and
    `wb.godotAppExecutablePath` to its `Contrepoint.Godot.x86_64`. API keys need a Secret Service keyring (GNOME
    Keyring or KWallet) with `secret-tool`, or an environment variable.
  - **macOS (experimental, not tested on a Mac yet):** `contrepoint-godot-macos.zip`. The app is not signed by a
    developer account, so allow it once in System Settings > Privacy & Security. Set `wb.appKind` to `godot` and
    `wb.godotAppExecutablePath` to the program in the app's `Contents/MacOS` folder.

  Each download is listed with its SHA-256 in the release's `checksums.sha256`, and
  `gh attestation verify <file> --repo drealform/contrepoint` shows it was built by the project's GitHub Actions from
  the public source. You can also build the app yourself: see the
  [repository's README](https://github.com/drealform/contrepoint#readme).
- A model profile in the app's settings, such as your own API key for a model provider. The key is kept by your
  operating system's key store (DPAPI, Keychain or Secret Service), never in a settings file, and is sent only to that
  provider.
- For C#: a C# extension that provides document symbols and references.

## Getting started

1. Download the app and set its path (see Requirements), then open a folder or workspace.
2. Run **Contrepoint: Show or Open App**. The app starts and connects to this window.
3. Describe a change in the app. It plans the edits, and the extension applies each one in the editor and checks the result.

Closing the window, reloading it or opening another folder leaves the app open. The next window that opens connects to
it; when that window has another folder, the app asks you first.

Opening a subfolder of a git repository shows a warning once: the app sees only that folder. You can opt in to the
knowledge files at the repository root (`CONTREPOINT.md`, `agents.md`, `project.md`); nothing else outside the folder
is read.

## Commands

| Command | Keys | What it does |
|---|---|---|
| Contrepoint: Show or Open App | Windows: Ctrl+Alt+D · macOS: Cmd+Alt+D · Linux: Ctrl+Alt+Shift+D | Brings the app to the front. An app open for another window or folder is asked to connect here (it asks you first); the app is started only when none runs |
| Contrepoint: Open App | | Starts the app |
| Contrepoint: Save and Mark Change Applied | Ctrl+Alt+S | Saves the armed change's file and tells the app it was applied |
| Contrepoint: Close App and Stop Listener | Ctrl+Alt+Q | Closes the app and stops the bridge |
| Contrepoint: Check Extension Status | | Shows that the extension is active and listening |
| Contrepoint: Reset Repository Knowledge Choice | | Stops sending the repository root's knowledge files and shows the subfolder warning again |

## Settings

| Setting | Default | What it does |
|---|---|---|
| `wb.autoLaunchApp` | off | Start the app when the editor starts |
| `wb.advanceOnSave` | on | Saving the armed change's file (Ctrl+S) marks it applied |
| `wb.warmupOnStartup` | `auto` | When to build the workspace's symbol outline in the background |
| `wb.knowledgeFiles` | none | Extra Markdown files to include in the app's context |
| `wb.appExecutablePath` | none | The Windows app to start (`Contrepoint.Wpf.exe`) |
| `wb.appKind` | `wpf` | Start the Windows app (WPF) or the cross-platform app (Godot); Linux needs `godot` |
| `wb.godotEditorPath` | `GODOT` variable | The Godot 4.7 .NET editor that runs the cross-platform app from source |
| `wb.godotProjectPath` | none | The Godot project folder to run (`src/WonderBuild.Brain.Godot` in the repository) |
| `wb.godotAppExecutablePath` | none | A built cross-platform app to start instead of running it from source |

Settings that name a program the extension starts (`wb.appExecutablePath` and the `wb.godot…Path` settings) count
only in your user settings: a workspace's `.vscode/settings.json` cannot set them, so opening a repository never makes
the extension run a program of the repository's choosing.

## Privacy

This extension sends nothing over the network: it talks only to the app, over a named pipe on your machine. The
app sends the code a task needs to the model provider of the profile you choose.

## Limits

- **Windows x64; Linux and macOS experimental:** the Linux app has run on a real desktop only from source; the macOS
  app has run only in automated builds.
- **The app runs where the extension runs:** in a WSL window that is Linux (the app's window shows through WSLg).
  Remote SSH and container windows are not supported.
- **Unsigned app:** the app is not code-signed yet, so Windows SmartScreen or macOS Gatekeeper may ask before its
  first start.

## No warranty, no guaranteed support

Contrepoint is provided as is, without warranty of any kind, and you use it at your own risk. It changes, replaces and
deletes files in your workspace, so data loss is possible: keep your work in version control and review every change
before you apply or commit it. Bug fixes, updates and support are not guaranteed. Pay what you want (suggested $15; $0 is fine). A payment
gets you a licence key for your copy; it does not buy support or guaranteed fixes and updates. This does not affect any
rights you have by law as a consumer. Charges from your model provider are between you and that provider.

## Licence

See [LICENSE](LICENSE). It sets the full terms.
