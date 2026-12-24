# Prompt catalog

The instruction prompts, tool descriptions and schema field descriptions sent to the model live in five Markdown files that the user can edit.
The code looks each prompt up by id through `IPromptCatalog` (`src/WonderBuild.Core/Prompts/`).

## Files and folders

| File | Holds |
| :--- | :--- |
| `system.md` | L0 system instruction, OUTPUT instructions (tool call / JSON), the five tool descriptions |
| `task.md` | Task run: discovery scope, planning role/rules/quick/terminal, synthesis role/rules/rejection, per-action lines, compile-error correction; the `bug.*` prompts a Bug run adds after the matching Task prompts; the `task.craft.*` prompts added when Craftsman's Stub is active |
| `plan.md` | Plan mode: role, quick delta, rules, the task prompt rule (`plan.rules.direction` or `plan.rules.exact`, the prompt bar's "Tasks:" choice), `plan.craft` radar (when Craft Mode is enabled), `plan.discovery.scope` (the few key files whose outlines the plan gets), revision sections, retry note |
| `ask.md` | Ask consultation directive (and `ask.consult.bug`, unused since Bug runs the task pipeline), quick delta, Quick Ask instruction, own-hydration discovery scope, continued-chat note, Compact Journal instruction (`ask.journal.compact`), commit-message suggestion (`ask.commit.message`), Architecture DAG Level 1 extraction (`ask.architecture.extract`, with `ask.architecture.outline.trimmed` for an outline cut to its budget, `ask.architecture.rest` for Map the rest and the retry note `ask.architecture.retry`), Architecture DAG Refine Subsystems (`ask.architecture.refine`, with the retry note `ask.architecture.refine.retry`; field descriptions `schema.arch.refine.*`) |
| `schema.md` | The field descriptions in the tools' JSON schemas (`schema.<type>.<field>`), ordered by tool |

- Defaults: `src/WonderBuild.Core/Prompts/Defaults/*.md`. They are copied to `<bin>\Prompts\` as build content.
- User copy: `%APPDATA%\Contrepoint\prompts\` (next to `history.db`). It is created from the defaults on first run;
  later, any prompt file it lacks (one a release added, or one the user deleted) is copied in on load and logged.
  A file the user has is never overwritten on load; only Reset and Update unedited prompts (both after a backup) write it.
- Backups: Reset prompts first copies the user folder to `prompts.bak-yyyyMMdd-HHmmss`, or `-2`, `-3`… when that name
  is taken, then overwrites the prompt files in place (a copy, not a move, so a folder open in Explorer does not block
  it). Other files in the folder stay. Without a user folder there is nothing to back up. Backups are never pruned.

## Format

- A separator is a whole line `[----- id -----]` with a lowercase dotted id. The prompt runs from the next line to the
  next separator. Text before the first separator is a header for the reader; it is never sent.
- Normalised on load, so prompt-cache hashes stay byte-stable: the BOM is removed, CRLF becomes LF, and blank lines at
  a prompt's start and end are dropped.
- `{name}` placeholders are declared per id in `PromptDefinitions`. Only declared names are filled in; other braces
  (code in a prompt) are sent as written.
- Significant whitespace around a prompt (leading `\n\n`, joining spaces) stays in the composing code, not in the file.

## Loading

The catalog is loaded at app startup and when the user presses **Reload prompts** in Settings. Files are not watched.
`PromptLoadCoordinator` (Presentation) runs the load: both hosts call it after their services are built and before the
main view model is bound, so nothing can be sent with unloaded prompts. Settings (Pipeline tab, Prompts group) has
**Open prompts folder**, **Reload prompts** and **Reset prompts**; they act at once, and the footer "Reset defaults"
does not touch the prompts. An unattended run (`WB_UNATTENDED=1`, `BrainLaunchOptions.IsUnattended`; the e2e runner sets
it) has nobody to ask, so a folder with problems fails startup with the problem list and prompt changes are only
logged. An automation agent alone does not make a run unattended: a Brain started from the test window is used by hand
and gets both dialogs. The e2e runner removes its profile's prompt folder before each run
(`ProfileSeeder.ResetPrompts`), so runs use the shipped prompts and a stale copy cannot stop the start.
If the user folder has problems (duplicate or empty ids, a missing placeholder, a missing file, a malformed
separator), a modal lists them with three choices:
- **Use defaults** applies the user's valid prompts and the default text for the faulty ones. The files are not changed.
- **Reload** reads the folder again.
- **Quit** exits the app, from Settings too. Closing the dialog without a button counts as Quit.

An id the app does not use (for example one a release removed) is only a logged warning: its text is never sent,
so it does not block loading. A prompt missing from a user's file (one a release added to an existing file, or a
renamed separator) uses the shipped text and is a logged warning; the file is not changed.

### Version check

Loading never overwrites the user's files, so a release that changes a shipped prompt would go unnoticed. After every
successful load (also after **Use defaults**) `PromptCatalogService.CheckVersions` compares each prompt with the shipped
one. `<UserFolder>/.shipped.json` records, per id, the SHA-256 of the shipped text the user's text was last in sync with
(the base): `{ "version": 1, "prompts": { "<id>": "<hex>" } }`. Hashes are of the normalised text, so line ends, a BOM
and outer blank lines never count as edits. A missing, unreadable or unknown-version record counts as empty (a logged
warning). It is written atomically, only when it changes, and without ids the app does not define.

A file with any load problem is skipped: not classified, never rewritten. Per id, with U the user's text, S the shipped
text and B the base:

| Case | State | Shown |
| :--- | :--- | :--- |
| U absent, B = h(S) | Acknowledged | no |
| U absent, otherwise | Added | yes |
| h(U) = h(S) | Up to date; B := h(S) if it differs (self-heal: first run, Reset, a hand merge) | no |
| B absent | Unrecorded. Review the difference or keep the current text. | yes |
| B = h(U) | Outdated (unedited, shipped changed) | yes |
| B = h(S) | Edited (the user's edit, shipped unchanged) | no |
| otherwise | Conflict (edited, and shipped changed) | yes |

When outdated or added prompts are pending, an interactive load (startup and **Reload prompts**, also after
**Use defaults**) runs **Update unedited prompts** without asking, at most once per load, and reloads. Nothing of the
user's is lost: Update backs up first and never changes an edited prompt. When something is still shown (unrecorded or
conflicting prompts, or the automatic Update failed, a logged warning), it asks in a modal,
`PromptLoadCoordinator.VersionChoices`:
- **Update unedited prompts** backs up the folder like Reset, replaces each outdated prompt's body with the shipped text
  and inserts added prompts before the next shipped id the file has (else at the end). It preserves unrecorded, edited
  and conflicting prompts, the header, the BOM and the newline style. It then reloads the catalog. The modal offers
  Update when outdated or added prompts are pending, i.e. only after the automatic Update failed.
- **Keep my versions** records B := h(S) for every shown id; no prompt file changes.
- **Edit them myself** opens the prompts folder and writes nothing, so the dialog shows again on the next load until the
  prompts are resolved (matching the shipped text self-heals) or kept.
- **Quit** closes the app, as in the problems dialog; closing the dialog counts as Quit.

A failed Update or Keep is a logged warning and loading goes on. `LoadUnattended` (automation) only logs the report.
Settings → Prompts shows the same notice with **Update unedited prompts** (confirmed) and **Keep my versions**.

The shipped defaults must always be valid; a problem or warning in them throws (build defect).
After each load, `OrchestrationToolRegistration` re-registers the tools so the descriptions follow the edit. Any edit to
L0 or a tool description changes the session prefix, so the next run starts with a cold cache.

## What is not in the catalog

Text that code parses, or matches against saved history, stays in code. Editing it would break stripping or parsing:
- the `PredecessorDeltaPrompt` and `ChangeSetRevisionPrompt` headings
- `=== … ===` section headers, `PROJECT FILE INVENTORY`, `SYMBOL OUTLINE`, `[File: …]` labels
- journal labels, the outline legend and the priming turn
- synthetic branch prompts and `PlanDraftValidator` messages

## Schema field descriptions

A model-visible property in `Core.Orchestration/Schemas/*.cs` (and `Architecture/ArchLevel1DraftSchema.cs`, the Architecture DAG Level 1 answer, always asked for as a JSON reply and never registered as a tool, so the T0 manifest does not change) names its description with `[SchemaPrompt(PromptIds.Schema…)]`
(`WonderBuild.Core.Prompts`). `ModelSchemaFactory` (`Core.Llm/Schemas`) is the only place a JSON schema is generated: its
transform puts the catalog text as the property's first key, `description`. A `[Description]` on a schema node fails
the schema build.
`StructuredOutputSpec.FromCatalog` stores the finished schema in `StructuredOutputSpec.Schema`; the tool registry (tools,
T0 manifest, Gemini declarations), the JSON output instruction, the JSON response format and Gemini's `responseSchema`
all send that one. Specs are built at use time and re-registered on reload, so an edit reaches the next request.
The app fixes the shape (field names, types, enum values); only the description text is editable. Some fields have no
description by design; `SchemaPromptCoverageTests` lists them and fails on any other field without `[SchemaPrompt]`, on
an unused `schema.*` id, and on a `CreateJsonSchema` call outside the factory.

Where a rule goes, so it is stated once:
- A single field's own definition (format, meaning, when empty) goes in its `schema.*` description.
- The rules prompts keep what spans fields or adds behaviour, e.g. how each `action` defines `anchor`, and ordering.
- Allowed values are not restated anywhere; the schema's enums carry them.

## Adding a prompt

1. Add the id to `PromptIds` and a definition (file, placeholders) to `PromptDefinitions`.
2. Add the text under a separator in the default file.
3. Read it with `IPromptCatalog.Get`/`Format` at use time. Don't cache it in a static, so a reload takes effect. For a schema field description, put `[SchemaPrompt(id)]` on the property instead.

Users who already have a copy of the files need to do nothing: a new id in an existing file uses the shipped text (a
logged warning) until they add it to their file or press **Update unedited prompts**, a removed id is only a warning, and
a new prompt file is copied in on load.
