# Building Contrepoint

For people who build or change the code. To use Contrepoint, install the extension instead (see the
[README](../README.md#install)).

## Why the source says WonderBuild

WonderBuild was Contrepoint's code name. Project, folder and namespace names keep it (`WonderBuild.*`), and so do the
names stored on your machine: the `wb.*` editor settings and the `WB_*` environment variables. Everything you see in
the app and the editor says Contrepoint, and so do the files it reads in your workspace (`CONTREPOINT.md`, the
`.contrepoint` folder).

## On Windows

Needs the .NET 10 SDK, Node.js 18 or later with npm, and VS Code. Optional: the Godot 4.8 .NET editor for the
cross-platform app, and Visual Studio 2022 with the extension development workload for the Visual Studio extension
(`scripts/build-hands-vs.ps1`).

```powershell
.\scripts\reinstall-extension.bat
```

It builds the Windows app (Debug; pass `--release` for Release), packages the extension and installs it into VS Code.
Then press **Ctrl+Alt+D** in VS Code.

For the cross-platform app on Windows, export it with `.\scripts\export-godot.ps1` (needs the Godot editor in the
`GODOT` environment variable and its export templates) and set `wb.appKind` to `godot`.

For the terminal, `dotnet build src/WonderBuild.Brain.Terminal` and set `wb.appKind` to `terminal`.

## On Linux and macOS

Only the cross-platform app (Godot) runs here. Needs the .NET 10 SDK, Node.js 18 or later with npm, VS Code, and the
Godot 4.8 .NET editor with its export templates (Godot editor: Editor › Manage Export Templates).

**The extension:**

```sh
cd WonderBuild.Hands
npm ci
npx vsce package
code --install-extension contrepoint-*.vsix
```

**The app**, either of two ways:

- **Run it from source:** set `wb.godotEditorPath` to the Godot editor and `wb.godotProjectPath` to
  `src/WonderBuild.Brain.Godot` in your VS Code **user** settings. The extension starts the editor on the project.
- **Export it** with the editor's command line, from the repository root (`godot` is the Godot 4.8 .NET editor):

  ```sh
  godot --headless --path src/WonderBuild.Brain.Godot --import
  # Linux
  godot --headless --path src/WonderBuild.Brain.Godot --export-release Linux "$PWD/artifacts/godot/Contrepoint.Godot.x86_64"
  # macOS: writes a zip with Contrepoint.app inside
  godot --headless --path src/WonderBuild.Brain.Godot --export-release macOS "$PWD/artifacts/godot/Contrepoint.Godot.zip"
  ```

  Then set `wb.godotAppExecutablePath` to the exported program: `artifacts/godot/Contrepoint.Godot.x86_64` on Linux,
  `Contrepoint.app/Contents/MacOS/Contrepoint` (after unzipping) on macOS.

Then press **Ctrl+Alt+Shift+D** (Linux) or **Cmd+Alt+D** (macOS) in VS Code.

## Release builds

```powershell
.\scripts\publish-wpf.ps1 small -SelfTest
.\scripts\publish-wpf.ps1 standalone -SelfTest
.\scripts\export-godot.ps1 -Release
node scripts/third-party-notices.js
```

The first two write the Windows app without and with .NET, each with the terminal, to `artifacts/publish/` as the release
does; the third exports the
cross-platform app for Windows to `artifacts/godot/`; the last regenerates
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) from the restore output (CI fails when it is out of date). The
published releases are built by GitHub Actions (`.github/workflows/release.yml`), not by hand.

## Tests and coverage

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

The extension's tests: `npm test` in `WonderBuild.Hands`.
