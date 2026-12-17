<!-- Written into a new draft by the release workflow: {{VERSION}} becomes the version, {{WHATS_NEW}} the version's section of WonderBuild.Hands/CHANGELOG.md. -->
Contrepoint is an AI workbench for building software in flow: a desktop app plans and checks each code change, and its
VS Code and Visual Studio extensions, or its Neovim plugin, apply it in your editor. You review every change before it lands.

## What's new

{{WHATS_NEW}}

## Which file you need

**Most people install only the editor extension.** On first use it shows which app it will download for your system
(version, size, SHA-256), asks, checks the hash and starts it.

| You use | Download |
|---|---|
| VS Code 1.128+, or VSCodium, Cursor, Windsurf built on it | `contrepoint-vscode-{{VERSION}}.vsix` (Extensions › … › Install from VSIX) |
| Visual Studio 2022 17.14+ | `contrepoint-visualstudio-{{VERSION}}.vsix` |
| Neovim 0.10+ (beta) | nothing from here: install [contrepoint.nvim](https://github.com/drealform/contrepoint.nvim), then `:Contrepoint install` |

The apps, if you would rather download one yourself:

| System | Download |
|---|---|
| Windows, .NET Desktop Runtime 10 or later installed | `contrepoint-wpf-win-x64-small-{{VERSION}}.zip` |
| Windows, nothing to install | `contrepoint-wpf-win-x64-{{VERSION}}.zip` |
| Windows, the cross-platform app | `contrepoint-godot-win-x64-{{VERSION}}.zip` |
| Linux x64 | `contrepoint-godot-linux-x64-{{VERSION}}.tar.gz` |
| macOS, experimental (Apple Silicon and Intel) | `contrepoint-godot-macos-{{VERSION}}.zip` |

Then point the extension at it: `wb.appExecutablePath` (Windows app) or `wb.godotAppExecutablePath` (cross-platform
app). The files without a version in their name are the same files; the extension downloads those.
`contrepoint-manifest.json` lists every file for the extension.

## Check a download

Every file is built by GitHub Actions from the tagged commit. Compare its hash with `checksums.sha256`:

- Windows: `Get-FileHash <file> -Algorithm SHA256`
- Linux and macOS: `sha256sum <file>` (macOS: `shasum -a 256 <file>`)

Or check where it was built: `gh attestation verify <file> --repo drealform/contrepoint`.

## First start

The files are not code-signed yet, so your system may ask once:

- Windows: SmartScreen, *More info › Run anyway*.
- macOS: Gatekeeper. Allow it in System Settings › Privacy & Security (*Open Anyway*), or run `xattr -cr` on the app.

Setup, models and API keys: the [README](https://github.com/drealform/contrepoint#install) and the
[manual](https://github.com/drealform/contrepoint/blob/main/docs/manual.md). Found a bug? Use the **Bug or crash**
issue form.
