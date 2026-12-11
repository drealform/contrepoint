# Contrepoint

An AI workbench for building software in flow. The model carries the plumbing; the decisions stay with you.

<!-- Screenshot or short GIF: the app's change graph beside the editor while a change lands. -->

**Trust, in short** (details in [Security and trust](#security-and-trust)):

- **The whole source is here.** Release builds are made by GitHub Actions from a tagged commit, with a hash and a
  build attestation for every file.
- **Your API keys stay with your operating system:** DPAPI on Windows, the Keychain on macOS, the Secret Service
  keyring on Linux. Never in a settings file, a log or a URL.
- **No server of ours, no telemetry.** Your code goes only to the model provider you pick, or to a local model; the
  optional voice features are listed below. The only call made for us is a one-time licence key check (through
  Polar), when you register a key.
- **Nothing silent:** each change lands in your editor when you paste it or apply it, never in the background.
- **No hidden prompts:** every instruction the model gets is a plain file you can read and edit, and every request
  is written in full to a local log.

## Why

Software that matters isn't built in one sitting. You return to it, live in it and keep shaping it, and it stays sound
only while you still understand it. Typing every line by hand buries the craft in plumbing; handing everything to an
autonomous agent leaves you reviewing code you no longer understand.

Contrepoint works in the band between. You describe a change, the model designs it as a small set of edits and writes
the code, and you decide what lands, in your editor, in front of you. You understand what you built, because you built
it.

The longer version: [the manifesto](docs/manifesto.md).

## When to use it, and when not

- **Your own hands** for a two-line fix, or whenever working it out yourself is the point.
- **A chat assistant** for brainstorming, thinking out loud and quick experiments that don't touch your codebase.
- **An autonomous agent** for mechanical bulk work: mass refactoring, sweeping migrations, grinding through outdated
  tests.
- **Contrepoint** when you want deliberate, hands-on creation, with the model working at your pace and under your
  hand: solo developers and small workshops who want the work to stay their own, and experienced engineers on
  high-stakes code who cannot accept silent edits across it.

What that means in practice:

- **Small vertical slices**, each one a change you can read in one sitting.
- **A plan is a draft:** for a bigger feature the model proposes up to 8 tasks; you edit and approve them before any
  code is written.
- **Short turns:** up to about 30 seconds with fast models.
- **You choose what the model sees:** pick folder scopes, or pin a project, room or step on the map, and the run reads
  only that part of the workspace. The outline is shorter, turns are faster, and the model picks among the right files.
- **Changes land in the editor**, in the file you already know, not as a background diff.
- **A map of the codebase:** built from the code for free; when you ask, the model names its steps and the flow
  between them, so you see where a change lands before you make it.
- **Keep the interesting part:** Craftsman's Stub builds everything around an algorithm worth writing yourself and
  leaves that method body to you (optional).
- **Nothing is hidden:** the prompts are plain files you can edit, and you can see the context sent to the model.

### For students and self-directed learners

Contrepoint is not a tool for learning to program; while you are still learning the basics, type the code yourself.
If you already read code, it works well for study and exploration:

- **Find your way around an unfamiliar codebase:** the architecture map and Ask show its steps and the flow between them
  before you touch any code.
- **See where each change lands:** you apply changes one by one, in dependency order, in the file they belong to.
- **Write the core yourself:** Craftsman's Stub builds the plumbing and leaves the algorithm to you.
- **See how a coding pipeline works:** every prompt is a plain file, and you can see the context sent to the model.

Pay what you want includes $0.

## How it works

Contrepoint has two parts on your machine:

- **The app:** a desktop app (.NET 10; WPF on Windows, Godot 4 on Windows, Linux and macOS) where you write the
  prompt, review the design and decide what lands.
- **The editor extension** (VS Code 1.128 and later, or VSCodium, Cursor or Windsurf built on it; Visual Studio 2022
  17.14 and later): reads
  the workspace through the editor's language server, finds where each change goes, places it in the file and checks
  it afterwards.

They talk JSON-RPC 2.0 over a local named pipe (a Unix socket on Linux and macOS). Nothing goes through a server of ours.

A task runs in three passes, with no embeddings and no agent loop:

1. **Discovery:** the model sees a compact outline of the workspace, or only of the scopes you picked, and names the
   files it needs, read fresh from the editor.
2. **Planning:** it returns a *change set*, a small dependency graph of edits with its notes and risks, and alternatives
   when you ask for them, but no code yet.
3. **Synthesis:** the code for each change, generated in parallel while you read the design.

Every pass returns a fixed JSON structure, never prose, so the app shows a graph you can act on. You paste each change
yourself (*Arm & Locate* selects the target and copies the code), or let the extension write it (*Direct Apply*, with a lock you
control for harder work). After a Direct Apply, the extension checks the file's syntax and structure and reverts a broken edit.

### Modes

- **Task:** one cohesive change, designed as a change set, then written.
- **Bug:** a Task aimed at the root cause rather than the symptom.
- **Plan:** a feature you have thought through, sliced into at most 8 tasks that run one after another.
- **Ask** and **Quick Ask:** free-text answers with the context you choose; Quick Ask is a side window that leaves
  your staged work alone.

## Requirements

| | Windows 10/11 x64 | Linux x64 | macOS |
|---|---|---|---|
| App | WPF or Godot | Godot | Godot (experimental) |
| Editors | VS Code 1.128+ and its forks (VSCodium, Cursor, Windsurf), Visual Studio 2022 17.14+ | VS Code 1.128+ and its forks | VS Code 1.128+ and its forks |
| Also needed | — | a desktop session, and a Secret Service keyring with `secret-tool` (libsecret) to store API keys | — |

A model you can reach: an API key for a hosted provider, or a local model through Ollama or any OpenAI-compatible
server. In VS Code and its forks, an extension for each language you work in whose language server provides document
symbols and references; the language's usual extension does.

**Status:** Contrepoint is used daily on Windows. The release workflow also builds the Linux and macOS apps and checks
that each one starts and can keep an API key. **macOS is experimental:** the app is checked by CI only, not on a real
Mac yet; reports through the **Bug or crash** issue form are welcome.

## Install

Until the first release is published, build from source (below).

1. **Install the extension** (publisher `drealform`):
   - VS Code 1.128+, VSCodium, Cursor, Windsurf (a fork's Help › About shows the VS Code version it is built on):
     **Contrepoint** in the Extensions view, or `contrepoint-vscode.vsix` from the Releases page (Extensions › … ›
     Install from VSIX).
   - Visual Studio 2022 17.14+: Extensions › Manage Extensions, or open `contrepoint-visualstudio.vsix` from the
     Releases page.
2. **Start the app:** open a folder and run **Contrepoint: Show or Open App** (**Ctrl+Alt+D** on Windows, **Cmd+Alt+D**
   on macOS, **Ctrl+Alt+Shift+D** on Linux; Tools › Contrepoint in Visual Studio). The first time, the extension shows
   which app it will download (version, size, source, SHA-256) and asks. It then downloads the app of its own version
   from the Releases page, checks the hash and starts it. On Windows it takes the small app when the .NET Desktop
   Runtime 10 or later is installed; on Linux and macOS, the cross-platform app.
3. **Add a model:** in the app, Settings › Agent Profiles: pick a provider and model and enter its API key.

Have the app already, or built it yourself? Choose **Use an app I have** in that question, or set
`wb.appExecutablePath` (Windows app) or `wb.godotAppExecutablePath` (cross-platform app).

**First start:** the release files are not code-signed yet, so the system may ask once:
- Windows: SmartScreen (*More info › Run anyway*).
- macOS: Gatekeeper. Allow it in System Settings › Privacy & Security (*Open Anyway*), or run `xattr -cr` on the app.

## Models and API keys

Providers: OpenAI, Anthropic, Gemini, DeepSeek, Kimi, GLM, Ollama, and any OpenAI-compatible endpoint through a
profile's *Custom Base URL*. Fast models suit most work; the [manual](docs/manual.md#3-which-models-to-use) says which,
and how to mix a strong planning model with a fast one for code. The prompt cache cuts cost and waiting time on Claude,
Gemini and OpenAI.

Type the key in Settings, or set an environment variable named after the profile: `OPENAI_API_KEY` for a profile
named "OpenAI", `CLAUDE_OPUS_API_KEY` for "Claude Opus". The note under the key box names the variable to use.

## It takes a little getting used to

Contrepoint gives you control, and control comes with a few levers. Plan on a short ramp-up:

- **Set up the model profiles:** a fast model for everyday work, a stronger one for plans that hands discovery and code
  to the fast one, and the request preset that matches your endpoint.
- **Get a feel for task size:** which tasks and plans your models handle well in one turn, and when a change is quicker
  by hand.
- **Map and navigate the architecture map:** map the flows of the projects you work in, open groups, and start work
  from the map where it belongs.
- **On bigger projects, learn scopes and architecture pins:** they decide what the model reads, and so how fast and how
  right a run is.

The [manual](docs/manual.md#it-takes-a-little-getting-used-to) covers each of them.

## Security and trust

The whole source is in this repository, so you can check what Contrepoint does with your code and your keys instead of
taking our word for it.

### Your API keys

- **Typed in Settings:** kept by your operating system for your user: encrypted with DPAPI on Windows, in the login
  Keychain on macOS, in the Secret Service keyring (GNOME Keyring, KWallet) on Linux. The key reaches the Keychain and
  keyring tools on their input, never on a command line. With no keyring, saving a key fails with a message instead of
  falling back to a file. A stored key that cannot be read (a locked keyring, or a key saved by another Windows user)
  is reported as an error; the app does not switch to an environment variable instead.
- **From an environment variable:** read when the app starts and never copied to disk.
- **Never in `settings.json`, never in the logs, never in a URL.**
- **Sent only to the provider of that profile**, in a request header. A *Custom Base URL* sends it where that URL points;
  use `https://` for anything that is not on your own machine.
- **The code to check:** [Secrets/](src/WonderBuild.Core/Configuration/Secrets) (the three stores),
  [UserSettingsManager.cs](src/WonderBuild.Core/Configuration/UserSettingsManager.cs) (reading and saving),
  [ProfileApiKeyNames.cs](src/WonderBuild.Core/Configuration/ProfileApiKeyNames.cs) (names) and
  [LlmServiceFactory.cs](src/WonderBuild.Core.Llm/LlmServiceFactory.cs) (where clients get their key).

### What leaves your machine

- **To your model provider:** the prompts, including the parts of your code each task needs. That is how the tool works;
  pick a provider whose terms you accept, or a local model.
- **Only if you use them:** the *Edge neural* narrator, off unless you pick it in Settings, sends the narrated text to
  Microsoft's online read-aloud service. It is an unofficial use of the service Microsoft Edge reads aloud with, so it
  can stop working whenever Microsoft changes that service; the default narrator uses the voices installed in Windows.
  The first dictation downloads the Whisper speech model from Hugging Face.
- **Nothing to us.** Contrepoint has no telemetry and no analytics. Its diagnostics stay on your machine.

### The prompts: yours to read and change

- **No hidden instructions.** Every instruction the model gets, the tool descriptions and the descriptions of the
  answer fields come from five Markdown files in your prompts folder (Settings, Pipeline tab: **Open prompts folder**).
  Edit them, then **Reload prompts**; **Reset prompts** brings back the shipped text after backing up yours.
- **A release never overwrites your edits.** When a release changes a prompt you have edited, the app asks what to do.
- **What stays in code:** only the labels the app itself reads back, such as section headers and `[File: …]` labels
  around your code.
- **Every request is in the prompts log:** `prompts-<date>.log` in the logs folder (**Open logs** on the Health
  view) holds each message exactly as sent, with the model, the endpoint and any attachments by name and size,
  and the full answer. The tool definitions and the answer's JSON schema that go with a request are written out too,
  in full the first time each appears in a day's log and by their hash after that. The log stays on your machine and
  is deleted after 14 days; it holds your code, so treat it like your code.
- **The code to check:** [prompt-catalog.md](docs/prompt-catalog.md),
  [Prompts/](src/WonderBuild.Core/Prompts) (the catalog and the shipped prompts) and
  [LlmTransportDispatcher.cs](src/WonderBuild.Core.Llm/Transport/LlmTransportDispatcher.cs) (the one place requests
  are sent and logged).

### Release builds

- **Built by GitHub, not by hand:** GitHub Actions builds every release file from the tagged commit in this repository.
  Each release lists the SHA-256 hash of every file (`checksums.sha256`) and a build attestation that ties each file to
  the commit and workflow that built it.
- **Check a download:** compare `Get-FileHash <file> -Algorithm SHA256` (PowerShell) or `sha256sum <file>` with
  `checksums.sha256`, or run `gh attestation verify <file> --repo drealform/contrepoint` with the GitHub CLI.
- **The extension checks for you:** it downloads only from this repository's Releases page and starts the app only
  when its SHA-256 matches the release's list.
- **Or build it yourself** from the source and point the extension at your build (`wb.appExecutablePath`).
- **Only these come from us:** the files on this repository's Releases page and the Contrepoint extension from the
  `drealform` publisher. A Contrepoint file from anywhere else is not ours, even if it looks the same, and we take no
  responsibility for it. Check its hash against the release before you run it.

### Reporting a security problem

Privately, as [SECURITY.md](SECURITY.md) describes; not in a public issue.

## Pricing

Pay what you want, suggested $15, $0 allowed: **[get a licence key](https://buy.polar.sh/polar_cl_ecjNdHuwB8xQfGNEJE8IGMU13VnGLVgFcljbz1uUxXI)**.
After the 14-day trial everything keeps working; a key (any amount) ends the reminder and unlocks two graph themes
and two sound themes. Register it in Settings › Licence.

## No warranty, no guaranteed support

Contrepoint is provided as is, without warranty of any kind, and you use it at your own risk. It changes, replaces and
deletes files in your workspace, so data loss is possible: keep your work in version control and review every change
before you apply or commit it. Bug fixes, updates and support are not guaranteed. Pay what you want (suggested $15; $0 is fine). A payment
gets you a licence key for your copy; it does not buy support or guaranteed fixes and updates. This does not affect any
rights you have by law as a consumer. See [LICENSE](LICENSE) for the full terms, and
[the manual](docs/manual.md#8-no-warranty-no-guaranteed-support).

**Contact:** [drealform@gmail.com](mailto:drealform@gmail.com) for licence keys, payments and refunds, and for questions.
Contrepoint is made by an independent developer: you will get an answer when I can give one, but no guaranteed response
time.
Bugs and ideas are best as issues; security problems go privately, as [SECURITY.md](SECURITY.md) describes.

## Documentation

- [Manual](docs/manual.md): how to work with Contrepoint day to day.
- [Reference](docs/reference.md): every setting, shortcut and screen.
- [Manifesto](docs/manifesto.md): why it is built this way.
- [Vocabulary](docs/ubiquitous_language_dictionary.md): the domain words and the code that carries each.
- [Prompt catalog](docs/prompt-catalog.md): the prompt files you can read and edit.
- [Locator](docs/wb-locator.md): the helper an editor uses to find and check a change's target.

## Development

### Why the source says WonderBuild

WonderBuild was Contrepoint's code name. Project, folder and namespace names keep it (`WonderBuild.*`), and so do the
names stored on your machine: the `wb.*` editor settings and the `WB_*` environment variables. Everything you see in
the app and the editor says Contrepoint, and so do the files it reads in your workspace (`CONTREPOINT.md`, the
`.contrepoint` folder).

### Building from source (Windows)

Needs the .NET 10 SDK, Node.js 18 or later with npm, and VS Code. Optional: the Godot 4.8 .NET editor for the Godot app,
and Visual Studio 2022 with the extension development workload for Visual
Studio extension (`scripts/build-hands-vs.ps1`).

```powershell
.\scripts\reinstall-extension.bat
```

It builds the app (Debug; pass `--release` for Release), packages the extension and installs it into VS Code. Then
press **Ctrl+Alt+D** in VS Code.

### Release builds

```powershell
dotnet publish src/WonderBuild.Brain.Wpf -p:PublishProfile=win-x64-small
dotnet publish src/WonderBuild.Brain.Wpf -p:PublishProfile=win-x64-standalone
.\scripts\export-godot.ps1 -Release
node scripts/third-party-notices.js
```

The first two write the WPF app without and with .NET to `artifacts/publish/`; the third exports the Godot app to
`artifacts/godot/`; the last regenerates [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) from the restore output.

### Tests and coverage

Unit tests use xUnit with `coverlet.collector`; the merged report comes from the ReportGenerator local tool
(`.config/dotnet-tools.json`).

```powershell
dotnet tool restore
foreach ($p in 'Core','Core.Orchestration','Architecture','Presentation','Presentation.Staging') {
  dotnet test tests/WonderBuild.$p.Tests --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory artifacts/coverage/raw
}
dotnet reportgenerator -reports:"artifacts/coverage/raw/**/coverage.cobertura.xml" -targetdir:artifacts/coverage/report -reporttypes:"TextSummary;Html"
```

`artifacts/coverage/report/Summary.txt` has the line and branch percentages; `index.html` has the per-file view.
`artifacts/` is git-ignored.

### Contributing

Bug reports and ideas are welcome as issues. Code contributions are not accepted yet: licence keys are sold for
Contrepoint, so contributions need a contributor agreement first.

## Licence

[PolyForm Shield 1.0.0](LICENSE). You may use, change and build Contrepoint for any purpose, at work too, and share it
with these terms, except to provide a product that competes with it. The licence carries the no-warranty and
no-liability terms.
