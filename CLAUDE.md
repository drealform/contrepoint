# Contrepoint

Read `agents.md` first: it holds the architecture rules, coding style and the doc map for this repository.

- .NET projects target `net10.0`, set once in `Directory.Build.props` (Godot 4.8 needs it); the VS Code extension is in `WonderBuild.Hands`.
- Build: `dotnet build Contrepoint.slnx`. Tests: `dotnet test Contrepoint.slnx` and `npm test` in `WonderBuild.Hands`
  and `WonderBuild.Locator`.
- Project and namespace names keep the old `WonderBuild` prefix; everything a user sees says Contrepoint.
- Outside contributions are not accepted yet (see README).
