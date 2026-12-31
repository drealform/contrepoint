# Contrepoint Reference

The [manual](manual.md) says how to work with Contrepoint and why. This page is the lookup part: controls, shortcuts,
settings and what the screens show. Most defaults are fine; these are the ones worth knowing.

## 1. Controls in the working loop

| Control | What it does |
| :--- | :--- |
| `ᛏ` Tiwaz | Sends the prompt. |
| `ᛞ` Dagaz, `Ctrl+Space` | Opens Inspection Focus on the armed change, else on the change Arm next would arm. |
| `Space` | Arm & Locate: copies the code and selects its target in VS Code. On the graph while a change is armed: goes to it in VS Code (or arms the next change the HUD offers). |
| `Ctrl+Shift+Space`, **☞ Arm next** | Arm & Locate on the task's next change, without Inspection Focus (the root card and the HUD have the button). While a change is armed: goes to it in VS Code. |
| `Ctrl+Shift+Space`, **Approve and run** / **Continue** | With a plan in front and no change armed: approves the draft and runs it, or continues a plan that stopped. The strip above the prompt has the button, on every tab. |
| `Ctrl+V`, then `Ctrl+S` | Paste, edit it as you like, and save: the change is applied (Contrepoint does not compare it with what it generated), the app takes focus again and shows the next change for you to read; `Space` arms it. |
| `Ctrl+Alt+S` | Save and mark applied, for when you turned off advance-on-save. |
| `Ctrl+Alt+D` | Jumps from VS Code back to the app. |
| `←` `→`, `S`, `M`, `X`, `R`, `Esc` | In Inspection Focus: previous/next, skip, mark done, reject, retry, leave. |
| `D`, `M`, `X` (`Delete`, `S`) | On the graph while a change is armed, as in Inspection Focus: disarm, mark done, reject. A text field with the cursor keeps these keys and `Space`. |
| `1` to `9` | In Inspection Focus on a [Manual change](manual.md#manual-changes-the-work-you-do-yourself), and in the terminal: marks the step to continue from; again removes the mark. A click on the step does the same. `M` marks the change done, `C` copies the steps. |
| `L`, `Shift+L` | In Inspection Focus: Peek the change shown; show the change the last Apply wrote, in VS Code. |
| `B` | In Inspection Focus: Before/After, the old code beside the new with what changed coloured as in a diff tool (Godot sets the changed words in bold italics). Only for a Replace block or Delete block: other changes' anchors are not the old code. |
| `C` | In Inspection Focus: Copy code, the change's new code to the clipboard, armed or not. For a change the editor could not place, or placed at the wrong one of several matches: paste it where it goes yourself, then Mark Done (`M`). |
| Completion card | In Inspection Focus once the task's last change is handled: the task (of how many) or the plan done, what happened to the changes (applied, rejected, skipped, failed, files), and the next task. It stays until you act: `Ctrl+Space` goes on to the next open change (the next task's, once staged), else opens the next task to run it; `Esc` closes. The change keys do nothing while it shows. |
| Focus Candle | Lit while the app has focus, so a glance tells you where your keys go. |
| Errors pill | Appears when the editor reports errors; click it to add them below your prompt. `↻` at its end restarts the C# language server, for errors that are not there: it sometimes misses a new file (VS Code; Neovim 0.12 or newer). |

## 2. More shortcuts

In the app:

| Shortcut | What it does |
| :--- | :--- |
| `Ctrl+Enter` | Sends the prompt (`Shift+Enter` adds a line). While a change is armed: marks it done. |
| `Ctrl+M` | Cycles through the modes. |
| `Ctrl+T` | Cycles the thinking level. |
| `Ctrl+Shift+D` | Starts and stops dictation; `Esc` cancels it. |
| `Ctrl+V` in the prompt | Pastes a screenshot as an attachment; files can be dropped in too. |
| `Ctrl+Shift+E` | Adds the editor's current errors below the prompt. |
| `Ctrl+Shift+Q` | Opens Quick Ask. |
| `Ctrl+Shift+L` | Brings VS Code forward with the code the last Apply wrote selected (Direct Apply leaves you in the app). |
| `Esc` while a change is armed | Disarms it, which also stops arming the next change after each save. While the HUD offers the next change: hides it. |
| `Alt+←`, `Alt+→` | In the plan task editor: previous and next task. |
| `Ctrl` + wheel, `Ctrl` `+`/`-`, `Ctrl+0` | Zooms the text in Inspection Focus and the plan task editor. |

In VS Code:

| Shortcut | What it does |
| :--- | :--- |
| `Ctrl+Alt+D` | Shows the app (*Contrepoint: Show or Open App*). An app that is open but not connected to this window is asked to connect here (it asks you first when it is on another folder); one is started only when none runs. |
| `Ctrl+Alt+S` | Saves and marks the armed change applied. |
| `Ctrl+Alt+Q` | Asks the app connected to this window to close (*Contrepoint: Close App*). |

## 3. App settings

Settings live in two places: the app (its Settings window) and the extension (VS Code's own settings, under
*Contrepoint*, section 4).

| Tab | Setting | What it is for |
| :--- | :--- | :--- |
| General | *Architecture Map* | The Architecture map tab and map pins, for every workspace. On by default; off, the app does no map work at all ([Architecture map tab](#architecture-map-tab)). |
| General | *Minimize to Show the Editor* | Linux only, shown only there. On GNOME with Wayland the app minimizes itself so the editor gets the focus (on by default). Off, the app stays in front and you switch to the editor yourself. |
| Models | Model, key, *Custom Base URL* | One profile per model you use; the base URL points at any OpenAI-compatible endpoint (manual, section 3). |
| Models | API key | Stored for your user, never in `settings.json`: encrypted with DPAPI on Windows, in the login Keychain on macOS, in the Secret Service keyring (GNOME Keyring, KWallet; needs `secret-tool` from libsecret) on Linux. With no keyring, Save keeps the other settings and shows why the key was not saved. A stored key that cannot be read (a locked keyring, or a key saved by another Windows user) leaves the box empty with the reason under it, and that profile's calls fail with the reason instead of using an environment variable; type the key again, or unlock the keyring and Save. The note under the box says where the key is kept or which environment variable to set. Clearing the box, or deleting the profile, deletes the stored key on Save. With no key stored, the key comes from an environment variable named after the profile: its name in capitals, every character other than A–Z, 0–9 and _ replaced by _, plus `_API_KEY` ("OpenAI" → `OPENAI_API_KEY`, "Claude Opus" → `CLAUDE_OPUS_API_KEY`). The box then stays empty and a note names the variable. The editor that starts the app must see the variable, and the app reads it when it starts. |
| Models | *Fallback Profile* | The profile a run switches to when this one keeps failing. |
| Models | *Discovery Profile*, *Synthesis Profile*, *Plan Thinking* | A different model or thinking level per pass (manual, section 3). |
| Models | *Request Preset* | How the profile asks its endpoint for structured answers, kept proxy chats and the prompt cache. Custom sets each option ([Request presets](#request-presets)). |
| Models | *Advanced request options* | The options a preset sets: tool call, JSON schema, *Keep proxy chats* and the two cache settings below. |
| Models | *Reuse the run context in Phase 2* | API: Phase 2 reuses Phase 1's run context from the prompt cache. Local proxy: Phase 2 continues the Phase 1 chat ([Prompt cache](#prompt-cache)). |
| Models | *Cache the Phase 0 outline across tasks* | API only: the next task's Phase 0 reuses the outline sent last time; changed files are added at its end. |
| Models | *Max Concurrent Requests* | How many code generation requests the profile sends at once (default 3, Phase 2 only). Set 1 if a provider objects to bursts. A yellow ⓘ shows when only the first call can continue a kept proxy chat. |
| Models | *Stall Timeout* | Streaming only: no answer within this many seconds and the pass switches to the fallback profile. 0 is off. |
| Models | Latency thresholds | Folded section: when the health instruments turn to warning and danger for this profile's calls, per pass. |
| Pipeline | *Mutation Synthesis Mode* | How the code is generated: per change or in batches of up to 3 changes. |
| Pipeline | *Start the next plan task before the previous one is applied* | Generate ahead while you apply, or keep strict order (manual, section 5). |
| Pipeline | *Limit File Inventory to Scope* | With a scope chosen, the model can request only that scope's files ([Scopes](#scopes)). |
| Pipeline | *Craft Mode* | Off by default: offers a Craft stub toggle, to keep the core algorithm of a task for yourself (manual, section 5). |
| Pipeline | *Arm the Next Change at Once* | After an apply, arm the next change straight away (code on the clipboard, target selected). Off by default: the next change is shown and `Space` arms it. |
| Pipeline | *Limit Direct Apply* | The lock on one-click apply for harder tasks: the two-second hold above Low, and no Direct Apply for Complex tasks (manual, section 4). Off, Apply is one click for every task. |
| Pipeline | *Refuse to Arm Edited Code* | Off by default: Arm & Locate selects code you edited after the change was generated, and tells you. On: it reports a conflict instead, as Direct Apply always does. |
| Pipeline | Prompts: *Open*, *Reload*, *Reset* | Your editable prompt files (manual, section 2). |
| Workspace | *Core Knowledge Files* | The files sent in full with every request, with their size: `CONTREPOINT.md`, `AGENTS.md` and `PROJECT.md` by themselves, and those you add for this workspace. A list for the whole team goes in the workspace's `package.json`: `"wb": { "knowledgeFiles": ["docs/style.md"] }`. |
| Workspace | *Folder Scopes*, *Auto-Detect Scopes* | Named folders of the repository (Core, UI, tests) a task can be limited to ([Scopes](#scopes)). |
| Workspace | Exclusion patterns | Files and folders left out of the outline: generated code, vendored libraries. |
| Workspace | *Warning Threshold (Tokens)* | Asks before an outline larger than this many tokens is sent. |
| Workspace | *Fold Folders Over N Path-Only Files* | A folder with more files that are neither code nor markup shows as one line in the outline (50 to 100,000; default 500). |
| Workspace | *Reset Repository Choice* | For a folder inside a larger git repository: forgets your answer about the repository's knowledge files, so the editor asks again at its next connection. |
| Appearance | Theme, *Global Font Size*, *Graph Font Family*, *Disable Visual Effects* | The look of the app, text size, and whether anything animates. |
| Appearance | *Auto-Expand Changes*, *Default Collapse Threshold* | Which changes and challenges open by themselves (manual, section 5). |
| Appearance | *Kairos Decorator*, *Telemetry Corona*, *Spinner Intensity* | Decoration only: how task circles and spinners look. |
| Audio & Notifications | *Flash*, *Desktop Notification*, *Use Sounds* | How you are told a task is ready while you are in the editor (section 5). |
| Audio & Notifications | *Narrator Engine* | The voice of **Read** in the right-click menus. *Disabled* (the default): nothing is read. *Phonon*: a local English voice, installed with the button in the next row ([manual](manual.md#reading-aloud)). *Windows Offline*: the voices installed in Windows; offered only in the Windows app. *Edge Neural*: Microsoft's online read-aloud voices (unofficial). *Llm Audio Api*: an OpenAI-compatible speech API, set in the rows below. The online ones send the text away and are used only when you pick them. When nothing can read, or a reading fails, a message says why. |
| Audio & Notifications | *Phonon on This Computer*, *Phonon Voice* | Shown for *Phonon*. **Install Phonon** downloads about 76 MB from GitHub and Hugging Face and shows how far it is; the same button then cancels, and later removes it. It acts at once, not on Save. |
| Audio & Notifications | *Speech API Base URL*, *Key*, *Model*, *Voice* | Shown for *Llm Audio Api*. By default Voxtral 3.1 on OpenRouter, which needs an OpenRouter key and charges per character; a server on your own computer usually needs no key. The model must answer in MP3, and each model has its own voice names. The key is kept like a model's key (above), or comes from the `CONTREPOINT_SPEECH_API_KEY` environment variable. |

Why exclusions, scopes and the workspace knowledge files matter: [manual](manual.md#giving-the-model-the-right-context),
section 5.

### Scopes

Why scopes exist and how wide to make one: [manual](manual.md#scopes-what-the-model-needs-and-no-more).

**Defining scopes:** Settings → **Workspace** tab. **Target Workspace** at the top picks which workspace you are
editing. The scopes are in the **Folder Scopes** panel at the bottom:

* **🔍 Auto-Detect Scopes** adds one scope per project folder it finds up to three levels deep: a folder with a
  `.csproj`, `package.json`, `project.godot` or `Cargo.toml`. The scope is named after the project, and its pattern is
  `<folder>/**`. It skips `bin`, `obj`, `node_modules`, `packages` and dot folders, does not look inside a project it
  has found, and leaves scopes whose name already exists alone.
* **By hand:** type a name and the folder patterns, then click **Add Scope**. **📂 Pick Folder...** adds the folder you
  pick as `<folder>/**`, and fills in the name when it is empty.
* **Editing:** click a scope in the list to load it into the fields; the button becomes **Update Scope**. **Clear**
  empties the fields, and **Remove** deletes the selected scope.
* **Save Settings** at the bottom of the window keeps the changes; **Cancel** drops them.

**Patterns:** separated by commas, relative to the workspace root, with `/` between folders, case-insensitive. The
The app and both editor extensions read them the same way.

| Pattern | Matches |
| :--- | :--- |
| `src/App.Core` (no `*`) | That folder and everything under it, or that one file. |
| `src/App.Core/**` | The same: the folder and everything under it. |
| `src/*/Models/**` | `*` stands for one folder name: `Models` under any folder directly in `src`. |
| `**/Tests/**` | `**` stands for any number of folders: every `Tests` folder, at any depth. |

**Choosing scopes for a task:** the **🎯 Scope: ALL ▾** chip in the prompt header, next to the mode switch, opens the
scope picker (the same dropdown holds the *Quick mode* box). It has four parts:

* **Folders:** tick one or more scopes. **All** clears the ticks, which means the whole workspace: every folder,
  whether or not a scope covers it. **Every scope** ticks every scope you created; folders outside them stay out. The choice is saved for the workspace and applies to every task until you change it.
* **Map:** the projects and steps pinned on the Architecture map tab, each with **×** to unpin, and **Clear pins**.
  Planned nodes waiting for the next run are listed here too.
* **How** (with pins only): *Look around* or *Only these* (table below).
* **Next run:** one line saying what the next Task or Plan run will search and read.

The chip sums it up: *Scope: Core, Hands*, *Scope: 19 folders + Auth*, *Scope: Auth · Only these · +1 planned*.
Pins scope Task and Plan runs; an Ask uses the folder scopes only. Saved pins hold from the start of the app, also when the map tab
was not opened yet; the scope button names them.

| | *Look around* | *Only these* |
| :--- | :--- | :--- |
| Discovery | Searches the chosen folders (or the whole workspace) | Skipped |
| Read in full | What discovery picks, plus the pinned code | Only the pinned code |
| Also sent | The outline of the search area | Outlines of the pinned code's direct neighbours |
| Not possible when | | A pin is planned or has no code links, or a pinned project has no flow mapped yet. The option is off, with the reason under it. |

**What a chosen scope changes:**

| | No scope | Scopes chosen |
| :--- | :--- | :--- |
| Outline in discovery | Every outlined file | Only the files in the chosen scopes |
| File list the model may request from | Every outlined file | Only in-scope files; every file when *Limit File Inventory to Scope* (Settings → Pipeline) is off |
| Order of the editor's outline | Path order, cut at the file limit | In-scope files first, so the cut falls on files outside the scopes |

**File limit:** the editor looks at every source file (up to 100,000) and outlines at most **3,000** per turn, the
files in the chosen scopes first.

* A scope of up to 3,000 files is always outlined whole, however large the workspace; only files outside it are
  left out, and those the model is not offered anyway.
* Files beyond the limit are left out: the model cannot see them or request them, unless their exact path is in your
  prompt or an error.
* When that leaves out files a task may need, **Diagnostics** shows `[PHASE 0 WARNING]`: with no scope,
  *The workspace outline holds 3,000 of N source files…*; with scopes, *The selected scopes hold more than the 3,000
  source files one outline covers…*. Choose scopes (or narrower ones), or add exclusion patterns for the folders tasks
  never need.
* Files larger than 200 KB (usually minified or generated) are left out of the outline.

**Outline cache:**

* Each file's outline is kept until the file's modified time or size changes.
* The app outlines the files of the turn's scopes and keeps each outline until the file changes: the first turn of a
  workspace outlines, later turns are cached. When the app attaches to an editor it starts building the outline in the
  background (stopped when a task asks for it, which then reuses what was built), so the first task usually finds it
  ready.
* VS Code also warms its language servers at startup (`wb.warmupOnStartup`: `auto`, the default, only in workspaces
  where the app connected before; `always`; `never`): it quietly asks them for the code files' symbols, 4 files at a
  time, so a cold C# server has loaded the solution before the app asks.

### Request presets

| Preset | For | What it sets |
| :--- | :--- | :--- |
| *Tool calling* | Most APIs (OpenAI, Gemini, DeepSeek) | Structured output through a forced tool call. |
| *Tool calling, not while thinking* | Models that reject tools with a thinking level on chat completions | A tool call at thinking None, the JSON schema otherwise. On OpenAI's own API it makes no difference: tools work at every thinking level there. |
| *JSON schema, no tools* | Local Ollama, most proxies | The JSON schema in the request and in the prompt. |
| *Prompt-only JSON* | Endpoints that take neither tools nor a schema | The schema in the prompt only. |
| *Local proxy* | A local OpenAI-compatible proxy that keeps chats | The JSON schema, kept proxy chats, Phase 2 continuing the Phase 1 chat. |
| *Claude API (prompt cache)* | Claude through the `anthropic` provider | Tool calling, with both prompt-cache settings on. |
| *Custom* | Anything else | Nothing: set each option under *Advanced request options*. |

The preset is read from the profile's options, so nothing extra is saved; options that match no preset show as Custom.
*Streaming* and *Pass reasoning effort* are not part of a preset.

### Prompt cache

* **Always on:** tools, instructions and workspace knowledge go first, so a provider that caches by itself reuses them
  on every call. Claude also gets a cache marker after the workspace knowledge, whatever the settings: a cache write
  costs 1.25× on a miss, and the knowledge is read again within minutes by the next phase.
* **Cache the Phase 0 outline across tasks:** the next task sends the outline exactly as last time, with files changed
  since then added at its end, so the whole previous outline is reused. Once the additions grow large, or the cache has
  likely expired, the outline is sent sorted again and the next task starts from that.
* **Reuse the run context in Phase 2:** every Phase 2 call reuses what Phase 1 sent (outline, file inventory, files
  read), and Phase 2 keeps the whole outline. Phase 2 uses Phase 1's thinking
  level while it does, since a different level would miss the cache.
* **Providers:**
  * Claude (`anthropic`): works with both settings.
  * Gemini's own API (`gemini`): works with both settings in tool mode. Phase 2 resends Phase 1's request and answer
    before its own part, and every call lets the model pick the tool the prompt names. The `gemini-openai` route caches
    the outline across tasks but not Phase 1 for Phase 2.
  * OpenAI's own API (`openai` with no base URL, or `api.openai.com`): works with both settings. With *Reuse the run
    context in Phase 2* on, requests go through OpenAI's Responses API, where tools work at every thinking level, and
    OpenAI is asked not to store responses. Otherwise they stay on chat completions (JSON while thinking), as before;
    the outline cache works there too. `"UseOpenAiChatCompletions": true` in settings.json keeps chat completions with
    the run context setting on too (then Phase 2 can reuse Phase 1 only at thinking None).
  * Other providers, proxies and local servers: leave both off.
* **Limits:** caches last from minutes (Gemini) to about an hour (Claude), so a task started much later pays for the
  outline again. Phase 2 reuses Phase 1's cache only on the same profile. The yellow note under the cache settings names
  what keeps a profile's setup from caching.
* **Log lines:** `P0 CACHE` shows what Phase 0 expected to reuse; `P2 CACHE` says whether Phase 2 reuses Phase 1's
  cache, and why not when it cannot.
* **Local proxy:** with *Keep proxy chats* and *Reuse the run context in Phase 2*, Phase 2 continues the Phase 1
  chat with only its new part (about 1.5k tokens a call); a failed continue falls back to a fresh request. With *Max
  Concurrent Requests* above 1 only the first Phase 2 call continues the chat and the others start fresh. Such a proxy
  reports no token usage, so the app counts what a continued call leaves out (the complete request less the follow-up, by
  its own estimate) as cached input: the call's figures then read like an API call served from a cache.

## 4. Extension settings (VS Code)

| Setting | Default | What it is for |
| :--- | :--- | :--- |
| `wb.advanceOnSave` | on | `Ctrl+S` on the armed change's file marks it applied; VS Code's own auto-save (`files.autoSave`) never does. Off: only `Ctrl+Alt+S` does. |
| `wb.appKind` | `wpf` | Which app the extension starts: `wpf` (Windows app), `godot` (cross-platform app) or `terminal` (the terminal program that comes with either; see the manual). |
| `wb.appExecutablePath`, `wb.godotAppExecutablePath` | empty | Where that app's exe is, when it is not found by itself. |
| `wb.raiseWithCommandLine` | off | GNOME on Wayland: VS Code is brought forward with its command line (`code -r`) instead of the app stepping aside, for a mouse or keyboard action alike. Works only when VS Code runs through XWayland (started with `--ozone-platform=x11`); otherwise nothing happens, and the extension's log says why. Read when the app connects. |
| `wb.autoLaunchApp` | off | Start the app when VS Code opens the workspace. |
| `wb.pipeName` with `wb.brainProfileRoot` | empty | A second VS Code window with its own app, settings and history. |

## 5. Screens and notifications

### Architecture map tab

What it is for: [manual](manual.md#the-architecture-map-knowing-where-you-are).

| View | Shows | Reached by |
| :--- | :--- | :--- |
| Map | Projects, groups and the dependencies between them | The tab itself; double-click a group to zoom into its projects |
| Flow | One project's steps and the calls between them; dashed is an error path, pills hop to another project | Double-click a mapped project |
| Files | One project's files and which uses which; more than 12 files are laid out by folder | Double-click a project with no flow yet, or *Files* |
| Code | One step's files, bright, with the files they use or are used by, dimmed | Double-click a step |

After the breadcrumb, a badge shows only when it reports something: **Dependencies · DAG** (or the cycles, amber) on
the Map, and the loops (amber) of a flow that loops back; its tooltip names them.

The breadcrumb goes back up (Esc or Backspace goes up one level), and each crumb's ▾ lists the places beside it. ▸ on a
card shows its description and notes in place; **Editor ↗** opens a step's code in the editor (**Open in editor** in its
inspector).

| Step state | Meaning | Fix |
| :--- | :--- | :--- |
| ● Unsaved / Uncommitted | Your edit in progress: the anchored code changed only in the editor (filled fuchsia badge) or is not committed yet (outlined) | Save / commit; then it is Edited |
| Edited | Code inside an anchored symbol changed and was committed; a quiet grey badge, shown after every other status | **Still correct** if the step still holds, else **Update steps** |
| Drifted | An anchored signature changed | **Update steps** |
| Stale | An anchored file or symbol is gone | **Update steps** |
| New file (project) | A file of the project the flow has not seen (it counts toward **Update steps**) | **New file not part of the flow** if it holds no step, else **Update steps** |

Five actions ask the model; each button shows its token estimate, and a failure shows as a red hint with **Try again**:

| Action | What it does |
| :--- | :--- |
| **Map flow** | Maps one project's flow from its outline: steps, the code each one is tied to, and the calls between them. A large project's outline is cut to fit **Settings > General > Map Budget** (default 20,000 tokens), which also caps **Map the rest**, **Map called files** and **Update**. |
| **Update steps** | Redoes only the Edited, Drifted and Stale steps of one project. |
| **Map the rest** | Maps only the files of a mapped project that no step covers, as new flows beside the mapped ones (the first map becomes *Main flow*). Nothing mapped changes; files that are only records or wiring stay uncovered. It never sends generated files, files in a `Migrations` folder or files that only declare interfaces or enums, nor files an earlier Map the rest found no step in (until their outline changes), so its count is the files still worth a call. A new flow of fewer than 3 steps is no room: its steps join, together, the flow of the mapped steps they link to (else the lobby), the view opens there with the first selected, and the status line says so. Shows while there is a file left to send. **Map called files** does the same for only the uncovered files the mapped steps call or use (listed first in "No step covers", marked *used by Step*): cheaper, and the code the flow already depends on. Inside a flow (Level 1) both are in the overview (nothing selected) and in the dropdown beside the primary button, with **Remap flow**. The new steps get a lane of their own under the mapped ones, and the view opens on the new flow. In **All flows**, each flow has a title over its steps (its step count, and how many need an update); click it to show only that flow. **Rooms** (any project mapped as two or more flows): the project opens on its **lobby** (the main flow), and every other flow is a **room** behind a **door**: a dashed card right of the step that hands over to it (the hand-over edge ends there), with the room's colour, step count, steps to update, the plan's mark and **● here** when the file open in the editor is in it. Inside a room, every connected room is a door too, whether it hands over into this room or this room into it (its card says *in from* and *out to* which step), with up to 2 faded **ghost** steps beside the steps they connect with (the label of an edge to or from a ghost shows only while the ghost or the edge is selected, or on hover); at most 4 such cards show, the rest behind **+N more rooms** (the Flows overview). The lobby also shows **Other rooms** (flows nothing hands over to) and up to 3 **unmapped areas** (code no step covers or reaches, grouped by its references) with **Map** on the card. The breadcrumb is project › lobby › room › room; the flow menu lists the rooms as a tree, then **Flows overview** (the floor plan) and **All flows**. Going to a step opens its room. **Pin room** (a door's inspector, or a shown room's overview) pins the room as one entry ("Project ▸ Room (room)" in the prompt bar); a run reads it as the room's steps at that moment, so it stays right after the room is remapped or expanded. A step with much uncovered code behind it (or flagged by the model) gets **▸ room: N files, X lines** on its card; **Expand into room** (paid, in its inspector) maps that code as a room under it (an answer of fewer than 3 steps makes no room and changes nothing, neighbours included; at most two rooms deep; budget: **Settings > General > Room Budget**), and **Remap this room** maps one room again. **Map focus…** / **Room focus…** set an optional text the next mapping calls follow. Every multi-flow map is coloured per flow. A project of **12 or more steps in two or more flows** (**Settings > General > Big Map Threshold**; 0 turns this off) also has an **All flows** that hides the transitions between flows and the condition labels until a step they touch is selected. |
| **Remap flow** | Maps a mapped project's flow again from its code, even when nothing changed (a flow mapped badly or by an older version). Pinned steps, your edited, allowed and deleted transitions, and the positions of steps that come back are kept; a failed call leaves the flow as it was. |
| **Refine names** | Suggests clearer groups and project names for Level 0. |

A paid action's button shows its name and count ("Map called files · 1") and its estimate in the paid marker beside it
("~2.5k"); menus without that marker say it in the label ("Map called files · 1 (~2.5k tok)"). Its tooltip says what it
does, the estimate in full and the model it is sent to (the prompt bar's). Free actions carry no cost. **Try again**
names the call it repeats ("Try again: Map the rest · 14").

The inspector lists a selection's actions by section, in this order: **Go**, **Next run** (pin, Plan here / Task here,
Ask about it), **Map with *model*** (the paid calls, with Still correct and Map focus; the heading names the model once),
**Edit**, **Rules**, **Remove**. The right-click menu has the same list, with a separator between two sections. With
nothing selected, the overview lists what acts on the shown view (a group's Rename and Ungroup; a flow's Still correct,
redos, Remap flow, Remove this room and Remove flow map; the top level's Auto-group and Refine names).

The header's primary button is the view's next step (**Map flow**, **Update N steps**, **Auto-group**); its **▾** drops
down the follow-ups that call the model (Map called files, Map the rest, Remap this room, Remap flow; Refine names). With
no primary step it stands alone as **Map ▾** or **Groups ▾**. **⋯** holds only actions on the view as drawn: Show
uncommitted changes, Copy as Markdown, **Sort** (the canvas's Sort button and right-click menu do the same).

**Remove flow map** (a mapped project's inspector, last; its flow's overview, last) deletes the project's whole flow, rooms
included, and the pins of its steps and rooms; the project is unmapped again and offers **Map flow**. Its map focus text
stays. It asks first, in a dialog that names what goes (**Remove flow map** or **Cancel**).

Everything else uses 0 tokens: building Level 0 and checking the steps on each refresh, **Auto-group**, **Still
correct**, **Plan here… / Task here…**, **Avoid…**, **Group with…**, **Show uncommitted changes**, **Copy as Markdown**.

**Process across projects** (a step's inspector, 0 tokens) follows the process from the selected step: its flow's
transitions, what its code calls (or, without the editor's call data, uses) in another project's step, and, where a path
ends, the hops its flow names. Listed in the order followed, indented by distance; click an entry to go to that step. It
shows only when the process leaves the step's project, and only mapped projects take part (at most 30 steps).

Groups on Level 0:

| Action | Where | What it does |
| :--- | :--- | :--- |
| **Auto-group** | The top level's primary button or its **Groups ▾** dropdown, and its overview | Groups projects by the start of their names (after the shared product name), the rest by folder or into *Other*. Keeps groups you edited. |
| **Group with…** | A project's menu | Click a project to form a new group with it, or a group (or a project in one) to join it. The project leaves its old group; a group left with one project dissolves. |
| **Remove from group** | A grouped project's menu | Shows the project as its own card again. |
| **Rename group…** / **Ungroup** | A group's menu, or the overview inside it | Ungroup turns every project back into its own card. |

A group you created, changed or renamed is yours: **Auto-group**, **Refine names** and refreshes leave it as it is.

**Hints** (the ℹ chip in the header) list what needs a look: dependencies the map does not show, dependencies marked
to avoid, flows to update, planned nodes whose code now exists, a branch switch (**Refresh**), and a failed
model call, in red.

### Prompt Composition

The **Prompt Composition** tab shows every layer of what was sent and how much room each takes, drawn as a vial: tools,
system instruction, workspace knowledge, the conversation journal, the run's outline and source files, and your prompt.
Stable layers come first so the provider can cache them, which keeps turns fast and cheap. The per-profile cache
settings and which providers they work with: [Prompt cache](#prompt-cache).

### Health

The **Health** tab shows whether the parts Contrepoint depends on work, and where time and tokens went.

* **Three status lights:** *Editor* (connected or not; **Test connection** asks it again), *History* (stored on disk, or
  only temporary, with the reason) and *LLM* (how the last model call ended). For each of the last 20 calls: time to the
  first signal, reading and writing speed, and cache hits.
* **Task runs:** the session's latest 100 runs with status, time, tokens and errors. Search them or show only the ones
  with errors; **Open task** opens one.
* **Retries**, **Context requests** (files the model asked for during the design) and **Slow calls** (past the
  profile's *Latency thresholds*) since the app started.
* **Open logs** opens the logs folder, **Analyze logs** lists the errors and warnings of the last 1,000 log lines, and
  **Copy diagnostic bundle** copies a summary of the tab as text. It names files and folders and quotes error messages,
  so read it before you share it.

### Diagnostics

The **Diagnostics** tab is the log of your runs, one row per model call, cache note or pipeline step; click a row for its
details. Filter it (*Calls*, *Cache*, *Pipeline*, *Problems*) or search it. **Raw log** shows it as plain text, and **Raw
plan & code** the model's answer as it arrived.

### Manage sessions

**Manage sessions…** in the session menu lists every session, in any workspace, with its last activity and task count;
hover a row to see its first five tasks.

* Filter by workspace, sort the list, check the sessions you no longer need and delete them in one go.
* **Select oldest N** checks the N least recently active sessions shown, whatever the sort. Only the sessions shown can
  be checked: changing the workspace filter unchecks the ones it hides.
* **✎** renames a session in place (Enter saves, Esc cancels). Renaming keeps the session's last-active time, so a
  labelled old session still sorts, ages and gets cleaned up as old.
* The current session is shown and can be renamed but not checked; delete it with **Delete session**.
* A session whose plan has a task still running is skipped and named in the dialog.

### Task-ready cues

Cue sounds, the taskbar flash and the desktop notification tell you a task is ready while you are in the editor. Each
can be turned off in Settings → Audio & Notifications. A click on the notification brings the app forward on Windows; on
Linux and macOS it does not.

## 6. Platforms

> **Linux (experimental):** each release has a Linux x64 build of the cross-platform app (Godot), checked by CI (it
> starts and keeps an API key in the Secret Service keyring) and run end to end on Ubuntu with GNOME on Wayland: the
> editor connection, a task, and the change pasted, saved and marked applied. It also runs in WSL with WSLg, where
> dictation may not find a microphone. On GNOME with Wayland the desktop does not let the app bring the editor
> forward, so after **Arm & Locate** and **Open in editor** the app steps aside (minimizes) and the desktop gives the focus to the window
> below, normally the editor; the first time, a notification says so, in case the focus went elsewhere. The app comes
> back when the change is applied. To switch to the editor yourself instead, turn off *Minimize to Show the Editor*
> (Settings › General). To have VS Code brought forward instead, run it through XWayland (start it with
> `code --ozone-platform=x11`, or add `--ozone-platform=x11` to the `Exec=` line of its `.desktop` file, usually a copy
> in `~/.local/share/applications/`) and turn on `wb.raiseWithCommandLine`; GNOME then lets VS Code's own `code -r`
> raise the window. On KDE Plasma, Sway and X11 desktops the app brings the editor forward itself (not yet tried on a
> real one).
> Without a graphics driver (a virtual machine, or Mesa's llvmpipe software renderer) the app turns its visual effects
> off, since each would pause it for seconds the first time it is drawn; Settings > Appearance says so under **Disable
> Visual Effects**. The first start can still pause a few seconds while the renderer prepares itself.
>
> **macOS (experimental):** each release has a macOS build (Apple Silicon and Intel), checked by CI only (it starts and
> keeps an API key in the Keychain); it has not run on a real Mac yet.
