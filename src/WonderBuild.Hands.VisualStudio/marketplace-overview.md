# Contrepoint for Visual Studio

Plan a code change with the language model you choose, then watch it land in your editor, one small edit at a time.

[Contrepoint](https://github.com/drealform/contrepoint) is a desktop app for building software in flow: you describe a
change, the model designs it as a small set of edits and writes the code, and you decide what lands. This extension is
its editor side. It lets the app read your solution, and it places each change in the file you already have open,
where you see it happen, then checks the result.

## What you get

- **Small, readable changes.** Each change is a slice you can read in one sitting. For a bigger feature the model
  proposes up to 8 tasks; you edit and approve them before any code is written.
- **Changes land in the editor**, not as a background diff: in the file you know, in front of you.
- **You choose what the model sees.** Pick folders, or pin a part of the codebase map, and a run reads only that part.
- **No hidden prompts.** Every instruction the model gets is a plain file you can read and edit, and every request is
  written in full to a local log.

## Requirements

- **Visual Studio 2022 17.14 or later** (Community, Professional or Enterprise), on Windows x64.
- **The Contrepoint app.** This extension does not include it. The first time you open it, the extension shows which
  app it would download (version, size, source and SHA-256) and asks; it then fetches the app of its own version from
  the project's [releases page](https://github.com/drealform/contrepoint/releases), checks the hash and starts it (the
  small app when the .NET Desktop Runtime 10 or later is installed). Prefer the cross-platform app? It is a bigger
  download (86 MB) but has the visual effects: choose it in **Tools > Options > Contrepoint > App**. Have one already,
  or built it from source? Set its path there.
- **A model profile** in the app's settings, such as your own API key for a model provider. The key is kept by
  Windows (DPAPI), never in a settings file, and is sent only to that provider.

## Getting started

1. Open a solution or folder.
2. Run **Tools > Contrepoint > Show or Open Contrepoint App** (Ctrl+Alt+D). The first time, accept the download;
   the app starts and connects to this Visual Studio window.
3. Describe a change in the app. It plans the edits, and the extension applies each one in the editor and checks the
   result.

## Commands

All under **Tools > Contrepoint**:

| Command | Keys | What it does |
|---|---|---|
| Show or Open Contrepoint App | Ctrl+Alt+D (in a code editor) | Brings the app to the front, or starts it when none runs |
| Open Contrepoint App | | Starts the app |
| Close Contrepoint App... | | Closes the app |

## Options

**Tools > Options > Contrepoint**:

| Option | What it does |
|---|---|
| App | Which app to start: the Windows app (WPF) or the cross-platform app (Godot) |
| Windows app (WPF) executable | Path to `Contrepoint.Wpf.exe` |
| Open the Contrepoint app when Visual Studio starts | Starts the app as soon as the extension is ready |
| Exported cross-platform app (Godot) | Path to an exported Godot app, used instead of running it from source |
| Godot editor, Godot project folder | Run the cross-platform app from source with the Godot 4.8 .NET editor |
| Knowledge files | More Markdown files for the app's workspace knowledge, separated by `;` |

## Privacy and trust

- **This extension talks to the app over a named pipe on your machine.** Its only network use is the app download
  you accept, from the project's GitHub Releases page; nothing about you or your code is sent. The app sends the code
  a task needs to the model provider of the profile you choose, or to a local model.
- **No server of ours, no telemetry.**
- **The whole source is public.** Release builds are made by GitHub Actions from a tagged commit, with a SHA-256
  checksum and a build attestation for every file:
  `gh attestation verify <file> --repo drealform/contrepoint`.
- **Unsigned app:** the app is not code-signed yet, so Windows SmartScreen may ask before its first start.

## No warranty, no guaranteed support

Contrepoint is provided as is, without warranty of any kind, and you use it at your own risk. It changes, replaces and
deletes files in your workspace, so data loss is possible: keep your work in version control and review every change
before you apply or commit it. Bug fixes, updates and support are not guaranteed. Charges from your model provider are
between you and that provider. This does not affect any rights you have by law as a consumer.

## Licence

PolyForm Shield 1.0.0. See [LICENSE](https://github.com/drealform/contrepoint/blob/main/LICENSE) for the full terms.
Questions and bug reports: [GitHub issues](https://github.com/drealform/contrepoint/issues).
