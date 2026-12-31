# Contrepoint Practical Manual

The [manifesto](manifesto.md) says why Contrepoint exists. This manual says how to work with it, and why each part
works the way it does. It explains the ideas, with the limits that matter; the [reference](reference.md) lists every
control, shortcut, setting and screen.

## 1. Prerequisites and task sizing

### What the tool assumes about you

* You can read a change critically and spot architectural drift quickly.
* You know your codebase and own its module boundaries.
* You know what you want built, or what question you want answered, before you send a prompt.

### Picking the right tool for the size of the job

Contrepoint works best in the middle band: big enough that boilerplate drag is real, small enough to hold in working
memory.

| Scope | Right tool | Why |
| :--- | :--- | :--- |
| Two-line tweak | Type it in VS Code | Routing a ten-second edit through a model breaks flow. |
| Question about the code | **Ask** or **Quick Ask** | A free-text answer with the context you pick; nothing is staged. |
| One focused change or prototype | **Task** | Low ceremony, one short turn, straight to staging. |
| A defect | **Bug** | A Task whose prompt aims at the root cause rather than the symptom. |
| A designed feature, up to 8 tasks | **Plan** | Slices the feature into small steps you can revise before and during the run. |
| Targeted tests | **Task** or **Plan** | Fine for tests of one feature; use a harness to sweep a whole suite. |
| "Build the whole app", open ideation | Raw LLM chat | Break the design down before any code is touched. |
| Mass refactoring, sweeping migrations | Autonomous agent harness | High-volume mechanical work where hands-on touch adds nothing. |

### Writing a good task

**Size the work, not the files.** A good Task is one behaviour that builds and runs on its own and that you can read
in one sitting: usually a handful of changes across a few files, rarely more than four or five. You do not count files
or changes; you judge the size of the work. When it is bigger than one such slice, use **Plan**, which cuts it into
tasks of that size.

**Lead with the intent.** Say what should work afterwards; discovery finds the files. Add pointers (a file, a class, a
method) when the intent alone does not make the place clear, when the work is complex, or when you already know how it
should be built.

**Add what helps, when it helps.** None of these is required, and which are worth a line depends on the task:

* **How you will know it is done:** what works afterwards, or which error goes away. The one most often worth writing.
* **What must not change:** a public API, a file, a behaviour to leave alone.
* **The design you want:** a pattern to follow or a class to extend, so the model does not invent its own.
* **Errors and screenshots:** attach the editor's errors (the Errors pill) or paste a screenshot rather than describing
  them.
* **The file you are looking at:** the open file is never sent on its own. Click its chip (`+ File.cs`, next to the
  attach button) to attach it as the editor has it, unsaved edits included; with text selected, only the selection.

Rules that hold for every task (style, naming, architecture boundaries, what is never touched) do not belong in each
prompt. Put them in the workspace knowledge files once (section 5).

**When the result misses:**

* **The design is mostly right:** push back on the challenge that matters and **Revise**.
* **It misread the goal:** send a sharper new prompt rather than revising.
* **It is off by a little:** fix the code while you paste it, or send a correction task once it is applied.

### It takes a little getting used to

Contrepoint is not a chat box: it has a few levers, and the first days are about learning which ones matter for your
code. Expect a short ramp-up in four places.

* **Model profiles.** Start with one from Quick add: it sets the endpoint and the **Request Preset**. If plans or
  harder tasks come out weak, give design a stronger model and point its *Discovery* and *Synthesis Profile* at the
  fast one. A profile that is slow or returns badly shaped answers makes the whole tool feel wrong (section 3).
* **A feel for task size.** Start small: one behaviour per Task, read in one sitting. After a dozen runs you will know
  what your models handle in one turn, when to reach for **Plan**, and when a change is quicker by hand. A turn that
  drags on or a change that touches many files is the sign to split it. The table above is the starting point; your
  own sense of it is what counts.
* **Mapping and navigating the architecture map.** Level 0 is free and there from the start. Map the flows of the
  projects you actually work in (**Map flow** shows its token estimate first), not the whole workspace at once. Learn
  to move around: double-click a group to open it, the breadcrumb's ▾ to jump to a sibling, **Sort** when a view gets
  untidy. Then use it to start work where it belongs (**Task here…**, **Plan here…**) and to see where the code has
  left the design (section 5).
* **Scopes and architecture pins, on bigger projects.** On a small repository you can ignore them. On a large one they
  decide what the model sees, and so how fast and how right a run is. Learn when a folder scope is enough and when
  **Pin as scope** on a project or step is better, the difference between *Look around* and *Only these*, and to read
  the scope picker's last line before you send: it says what the next run will read. Keep the scope wide enough to
  include the callers and the other side of what you change (section 5).

### The two apps, and how updates work

* **Which app.** The extension downloads the app for your system: the Windows app (WPF) on Windows, the cross-platform
  app (Godot) on Linux and macOS. On Windows you can pick the cross-platform app instead. It is a bigger download
  (about 92 MB, against 31 MB for the Windows app, or about 73 MB with .NET included) but has the visual effects. Set
  `wb.appKind` to `godot` in VS Code, or Tools › Options › Contrepoint › App in Visual Studio. A third choice, `terminal`, starts the
  terminal program that comes in every download ([below](#the-terminal)).
* **Updates.** The extension updates through its marketplace: VS Code does it on its own unless
  `extensions.autoUpdate` is off; Visual Studio on its next restart. The app follows the extension. Each extension
  version uses the app of its own version, offered as a download you confirm the next time you run *Show or Open App*.
* **A running app is not interrupted.** An app that is still open keeps its version until you close it. The extension
  says when the app is older and asks you to restart it; on Windows it does not connect to an older app until then.
* **What's new.** Settings → What's new lists what changed in your version and opens the changelog for the earlier ones.
* **Cleanup.** Every editor shares one app folder; after an install, it keeps the new version and the newest older one,
  and removes the older ones, from the editors' own folders of 1.0.2 and before too, except one whose app is still
  running. An app you set by path or built yourself is never replaced, and the app itself does not check for updates.

### The terminal

`Contrepoint.Terminal` is the core loop without a window: a prompt, the changes one at a time, and the session's
timeline. It is in every app download, beside the app, and uses the same settings, models and history. Only one of the
apps and the terminal can be open at a time. It shares the files in the folder below it (`app` or `data_…`), so move the
whole folder, not the program alone.

* **Starting it.** Set the app to `terminal`: `wb.appKind` in VS Code (it opens as a VS Code terminal), Tools › Options ›
  Contrepoint › App in Visual Studio (a console window), `app_build = "terminal"` in Neovim (a split). Or run it
  yourself in any terminal. On Linux it needs the ICU library (`libicu`); a bare server may not have it.
* **The prompt.** `Tab` switches between Task, Bug and Ask; `Enter` sends; `\` then `Enter` starts a new line; `Up` and
  `Down` bring back earlier prompts; `Esc` stops a run. `/` lists the commands: `/changes`, `/retry`, `/timeline`,
  `/new`, `/scope`, `/model`, `/task`, `/bug`, `/ask`, `/quit`.
* **The model.** `/model` lists your models to choose from, and adds one as *Quick add* does: pick the provider, paste its
  API key (shown as dots). A run that is going keeps its own model; the choice holds from the next one on.
* **The scope.** `/scope` lists what the next runs may search: the workspace's folder scopes, and the projects and steps
  pinned on its Architecture map. `Space` ticks one, `Enter` closes. What is ticked is saved with the workspace, for the
  other apps too, and the status line names it. Choosing another scope, or *All*, takes the pins away.
* **While it runs.** The row above the prompt shows the phases and their counts. The design's text and the list of
  changes appear as soon as they are ready, so you can read them while the code is written.
* **The changes.** `Enter` on an empty prompt opens them, one at a time, as Inspection Focus does: `Space` arms and
  locates, `Enter` applies, `m` marks done, `x` rejects, `r` retries, `o` opens the file in the editor, `h` and `l` go to
  the previous and next change, `j` and `k` scroll, `q` goes back. On a [Manual change](#manual-changes-the-work-you-do-yourself)
  `1` to `9` mark the step to continue from. Where the apps ask you to hold the button, it asks.
  `/retry` writes the code again for the changes that failed.
* **The timeline.** `/timeline` lists the session's runs: `Enter` opens one, `h` and `l` go to the older and the newer
  session, `n` starts a new one.
* **Not in it.** Settings (a model's details and changing its key too), Plan mode, the architecture map (pinning on it too), making a scope
  and revising a change: open the app for those.

### Neovim

Neovim 0.10 and later works through the [contrepoint.nvim](https://github.com/drealform/contrepoint.nvim) plugin, in
beta: used daily on Windows and from WSL, checked by CI only on Linux and macOS. The
plugin is thin, as the VS Code and Visual Studio extensions are: the app reads your buffers, finds where a change goes,
applies it as one undo step and checks it, so everything in this manual holds for Neovim too.

* **Setup.** Install the plugin with your plugin manager, run `:Contrepoint install` once to download the app (it shows
  the version and size first and checks the SHA-256), then `:Contrepoint connect` to start it and connect.
  `:Contrepoint focus` brings the app forward; `:cpoint` works in place of `:Contrepoint`.
* **Keys.** The app's hints name Neovim's keys: Arm & Locate says "Paste to apply (p)." and saving is `:w`.
* **WSL.** Neovim inside WSL works with the Windows app, which maps the paths both ways.
* **Updates.** The plugin updates through your plugin manager; the app through `:Contrepoint install` again. When the
  two speak different protocol versions, connecting says which one to update.

---

## 2. Modes and editable prompts

* **Task:** one cohesive change. The model designs it as a *change set*, a handful of small edits with their order,
  then writes the code for each.
* **Bug:** the same pipeline as Task, with extra instructions to find and fix the root cause.
* **Plan:** for a feature you have already thought through. The model writes no code here: it slices the goal into at
  most 8 tasks, each a small vertical step that builds on its own. You edit and approve the plan, then it runs task by
  task.
* **Ask and Quick Ask:** free-text answers. You choose what the model sees: the workspace outline, the files a task
  read, or files it picks for the question; with a local proxy profile, Ask can also continue a kept proxy chat, which
  already holds the context. Quick Ask is a side window that leaves staging untouched and saves nothing.
  Answers, and a task's design notes, are drawn from their Markdown: headings, lists, tables, code. A link shows its address and does not open;
  *Copy* gives the original Markdown.

**Nothing the model is told is hidden.** The instructions for every mode are plain Markdown files in your prompts
folder (Settings → Pipeline → *Open prompts folder*): `system.md`, `task.md`, `plan.md`, `ask.md` and `schema.md`.
Edit them to match your style or stack, then press *Reload prompts*. *Reset prompts* backs up your copy first.

---

## 3. Which models to use

Contrepoint is built so that **quick models** can do most of the work: it narrows the context, splits the work into
small passes and fixes the shape of every answer, and a fast model keeps a turn short enough to stay in flow. Whether
one is enough depends on the model, how you cut the work and the task: start fast, add a stronger model where it falls short.

* **Everyday Task, Bug and Ask:** a quick model. Recommended: Gemini Helium, Muse Ember 1.1, GPT-6 Luna/Terra, or
  Qwen 4 on a fast GPU (as of December 2026).
* **Plans and harder tasks:** a stronger model can pay off. Slicing a feature and designing a tricky change are where
  extra reasoning helps most.
* **Mixing them:** one profile can use a stronger model for design (a task's Phase 1) and a faster, cheaper one for
  discovery (hydration) and code synthesis. Make the strong model the profile's own, then point its *Discovery Profile* and
  *Synthesis Profile* at the fast one (Settings → Models). *Plan Thinking* sets the reasoning level for Plan
  mode's drafting alone.
* **Prompt bar versus profile:** the prompt bar picks the active profile and a thinking level; a profile's per-phase
  settings, where set, replace them for that pass. Design always uses the prompt bar's level.
* **Thinking levels:** None, Minimal (for models that cannot turn thinking off), Low, Medium and High. A model that
  does not know the level you pick answers with an error naming the ones it supports.

**Quick add** sets a model up from a provider (Gemini, ChatGPT, Claude, Muse or Qwen) and its API key: the profile
gets the provider's quick model, endpoint and request preset (Qwen 4 on a local server at `http://127.0.0.1:8080/v1`,
no key). It opens at start while you have no profile, and from *Quick add…* in Settings → Models.

Each profile needs its model's API key: type it in Settings → Models, or set the environment variable named
under the key box (the [reference](reference.md) has the details).

A profile can also point at any OpenAI-compatible endpoint through its *Custom Base URL*, such as a local server or a
proxy of your own. Claude has its own provider, `anthropic`, which talks to Anthropic's API directly. Claude, Gemini's
own API and OpenAI's own API support the prompt cache (section 5).

### Request presets

Endpoints differ in how they return structured answers. Pick the **Request Preset** that matches yours (Settings →
Models): *Tool calling* for most APIs, *JSON schema, no tools* for local models and most proxies, *Local
proxy* for a local proxy that keeps chats, *Claude API (prompt cache)* for Claude. **Custom** lets you set each option yourself under
*Advanced request options*. All presets: [reference](reference.md#request-presets).

---

## 4. The working loop

Contrepoint has two parts: the app, where you plan and review changes, and the editor extension, through which the
app reads your workspace and applies them. They talk over a local named pipe.

The split is the point. The app is where you think about the change; the editor is where the code lands, in front of
you, in the file you already know.

### A typical session

1. **Send** (`ᛏ` Tiwaz) a Task, Bug or Plan prompt.
2. **Review the plan** (Plan mode only). Read the ordered tasks. Edit a task, press **Re-plan** with a note, or open the
   challenges and **Push back** on one to carry it into the next version. **Approve and run** starts it:
   on the plan card, or on the strip above the prompt (`Ctrl+Shift+Space`). **Show changes** opens a task's staged changes.
3. **Read the change set.** Changes are grouped by file, each file's changes are chained in the order they apply, and
   edges show which change depends on which. Read the notes, the challenges and any alternative design before you touch code.
4. **Apply the changes one by one** (next section).
5. **Checkpoint and reset.** Commit from the timeline when a milestone lands; it shows as a marker you can later revert.
   Start a fresh session when the feature is done, so the journal of earlier turns stays short.

### Applying a change: by hand first

**Manual apply is the default way to work, not a fallback.**

1. Press `ᛞ` Dagaz (`Ctrl+Space`) to open Inspection Focus on the next open change (the armed one, else the one
   after the change you armed or applied last; the first one to start with), then `Space` (**Arm & Locate**).
   The new code goes on the clipboard, indented for its place; VS Code opens the file and selects the code it replaces.
   When it cannot, a line under the change's intent says why.
2. Look at what is selected, then **paste** (`Ctrl+V`). Tweak the result if you like, or write your own: what you save there is the change.
3. **Save** (`Ctrl+S`). The change is marked applied, focus returns to the app, and the next change is ready.
   Nothing is marked applied until you save. VS Code's own auto-save does not count: press `Ctrl+S` when you are done.
4. After the task's last change, Inspection Focus shows a completion card: what happened to the changes and, in a plan,
   the next task. `Ctrl+Space` goes on to its first change, or opens the task to run it when it has none yet; `Esc` closes
   the card.

**Without Inspection Focus.** Read the change on the graph and arm it from there. The next change to apply has a
**NEXT** chip and, while its card is collapsed, a small **☞ Arm** button (cards stay as you left them).
`Ctrl+Shift+Space` (or **☞ Arm next** on the task's root card) arms it straight away.

**Arming chains.** Once you save the armed change (or mark it done or reject it), the app comes forward with the next
change: its card opens, comes into view and glows in the colour of its **NEXT** chip. Your clipboard and the editor's
selection stay as they are until you press `Space` (**Arm next**), which arms it: its code on the clipboard, its target
selected, its card marked **◉ ARMED**. `Esc` dismisses it and closes the card again. Once armed, `D` disarms it, `M`
marks it done, `X` rejects it ([keys](reference.md#1-controls-in-the-working-loop)). *Arm the Next Change at Once*
(Settings → Pipeline) arms it straight away instead. The chain stops when you disarm or nothing is left.

Why by hand? One paste costs a second, and for that second you see exactly which code leaves and which arrives, in its
real surroundings. That is what keeps the map of the system in your head rather than in a diff you skim afterwards. It
is also the difference between playing an instrument and approving a ticket.

### Manual changes: the work you do yourself

Some work is not code in your repository: a scene you build in the Godot editor, a tool to install, a key to create. The
model plans it as a **Manual change**, in its place among the code changes: a card in the **Manual** lane with a few short
numbered steps where the code would be, the last one a quick check. The lane has a dashed line and names where the work is
done (*Main.tscn, nuget.org*) and how much of it is (*1 of 2 done*).

* **When you get one.** When your prompt or the workspace rules ask for it, or when a task needs a step that no file edit
  can do. To keep a kind of work for yourself, say so in `CONTREPOINT.md`, for example: *Godot scenes, resources and
  project settings: I change these myself. Plan them as Manual changes; never edit those files or build UI in code.*
  The rule asks the model; nothing blocks an edit of those files, so look at what a change edits, as always.
* **Doing it.** Follow the steps, then press **Done** (`M`). The arming chain stops at a Manual change and shows it, also
  with *Arm the Next Change at Once* on, and goes on once it is done or rejected. `Space` never marks it done.
* **Leaving in the middle.** Click a step (or press its number in Inspection Focus) to mark where to continue; the steps
  above it are ticked and dimmed, and the collapsed card says *step 3 of 5*. The mark is still there after a restart.
* **Many steps.** A card shows up to eight, around the marked one, and says how many more there are. Inspection Focus shows
  them all.
* **Order.** A change that needs unfinished manual work says so, but is not locked: you can paste all the code first and do
  the scene afterwards.
* **Unclear step?** *Ask about this* takes the steps along. **Copy steps** copies them, with the names and commands.
* **On one screen,** the pin button keeps Contrepoint on top while you work in the other program.

Contrepoint cannot see whether you did the work, and the steps come from a model, so a menu may be named slightly
differently from what they say.

### Direct Apply: the shortcut, with a lock you control

**Direct Apply** lets the extension write a change for you, with no paste. It is there for changes you do not need to
watch land.

* On Trivial and Low tasks it is one click.
* On harder tasks you hold the button for two seconds. That pause is the whole warning.
* The setting **Limit Direct Apply** (Settings → Pipeline, on by default) goes further: Direct Apply is off for Complex
  tasks, and pauses for Moderate tasks once you have applied five of them within 30 minutes. Arm & Locate always stays
  available.
* Turn the setting off and every guard goes: Direct Apply is one click at every level, with no hold, and Inspection
  Focus's *Apply & see* works on harder changes too.

Direct Apply leaves you in the app: VS Code gets the change in the background, and Inspection Focus moves on to the
next change. To see what landed, press `Shift+L` in Inspection Focus (`Ctrl+Shift+L` elsewhere, or **◎ Show last
applied** under `⋯`): VS Code comes forward with the applied code selected. **Apply & see** under `⋯` does both at once,
for one-click changes only (it never skips the hold). An applied card's `⋯` has **◎ Show in editor**.

A failed apply leaves you in the app too, with the reason on the change, unless it touched the file: an edit made and
then undone because it failed its check brings VS Code forward, with the spot selected and a warning saying why, and so
does an edit that could not be undone, since only you can fix the file there.

The lock is a seat belt you choose to wear. Complex work is where an unread change costs the most,
so the default nudges you back to the paste. If that does not fit how you work, turn the setting off and Direct Apply
is available everywhere.

### Other things you can do with a change

* **Reject** it, or **Mark done** when you made the edit yourself.
* **Retry** it when its code failed to generate.
* **Push back** on a challenge and **Revise**: the task runs again with your note and gives you a new change set.
* Pick an **alternative** design when the model offered one.

Every key and shortcut is in the [reference](reference.md#1-controls-in-the-working-loop).

---

## 5. Levers that shape the experience

### Giving the model the right context

What the model sees decides most of what it gets right, and how long and costly a turn is. Three things shape it:

* **Exclusions** leave generated code, vendored libraries and build output out of the workspace outline. The model
  never needs them, and a smaller outline means a shorter, cheaper discovery pass.
* **Scopes** name parts of the repository (Core, UI, tests). Choose them for a task and the model sees and edits only
  those parts (next section). On a large repository, exclusions and scopes do the most for speed and cost.
* **Pins on the architecture map** aim a run at one project or step of your design, rather than at folders
  ([The architecture map](#the-architecture-map-knowing-where-you-are)).
* **Core knowledge files:** `CONTREPOINT.md`, `AGENTS.md` and `PROJECT.md` at the repository root (in any case, so
  `agents.md` too) are added to every prompt, as are the files you list in *Settings › Workspace › Core Knowledge Files*, which also shows the size of each. This is where the standing rules go:
  style, naming, architecture boundaries, what is never touched. Keep them short, as they are sent with every turn.
  With none of these, the extension sends `CLAUDE.md` (or else `GEMINI.md`) and warn you once. Such a file is written for
  an agent harness, and only its code conventions apply here, so the warning offers to copy it to a `CONTREPOINT.md`
  for you to tune.
* **Documents the knowledge names:** for rules only some tasks need, list a doc in `CONTREPOINT.md` with when to use it
  (`docs/billing.md — read for invoice rules`). Only that line is sent every time; the model asks for the doc when a
  request fits its description, in Task, Bug and Plan runs and in an Ask that finds its own files. It is then told to
  follow it. At most the first 16,000 characters are sent, so keep what matters at the top. The log names the docs a run
  loaded. A doc nobody lists can still be read like any file, but not as rules.
* **Callers of what changes:** when a request renames or removes a member, or changes its signature, your editor's language
  server finds where it is used, and the model sees those places, also outside the chosen scopes. It looks up at most five
  members per task and shows up to 20 places; most of the others are named by file only. When projects are not loaded or
  the lookup fails, *Usages Unavailable* asks whether to retry or to run without them.
* **Very large requests:** above about 150,000 tokens (files, outline and knowledge together) Contrepoint asks before it
  sends the request. Once you continue, the session does not ask again until you restart the app.

Exclusions and scopes are set in Settings → Workspace ([reference](reference.md#3-app-settings)). So is *Fold folders
over N path-only files* (default 500): a folder with more data, document or image files shows as one line; raise it
when one of them must be named, at about 10–20 tokens per path.

### Scopes: what the model needs, and no more

A model does its best work when it sees everything the task touches and nothing else. Every file in the workspace
outline is listed with its types and members on every turn. Each one it does not need costs tokens, makes discovery
slower, and gives the model one more place to go wrong: a class with a similar name in another layer, or a second copy
of a helper. Most tasks live in one or two parts of a repository, so the rest is noise.

A scope names one of those parts. With scopes chosen, discovery sees only their files, and the model can ask for and
change only those (unless you turn off *Limit File Inventory to Scope*). The outline gets shorter, discovery gets
faster, and the model chooses among the right files.

**Make the scope wide enough.** A scope that is too narrow is worse than none. Beyond the callers of a member it renames,
removes or gives a new signature (above), the model cannot see what the scope leaves out, so it can change how something
works and break the code that relies on it. Include everything the change reaches:

* the code that calls what you change, including its tests;
* the other side of an interface or message you change (the UI that binds a view model, the client of an endpoint);
* the place where the change is wired up (registration, configuration).

When in doubt, choose two scopes, or none. Exclusions do a different job: they leave out what no task ever needs
(generated code, vendored libraries, build output), while scopes change from task to task.

**Why there is a file limit.** An outline of a workspace the editor has not warmed up yet takes time in proportion to
its size, so one outline holds at most 3,000 files, the chosen scopes' files first: a scope of up to 3,000 is always
complete. If the app warns that the outline was cut, choose a narrower scope or add exclusions ([reference](reference.md#scopes)).

**Why the app keeps no copy of your code.** Between two turns you apply changes, edit by hand and switch branches. A
copy of the outline or the files kept from an earlier turn would be out of date exactly when it matters, and a change
written against an old version of a file does not apply. So each turn asks the editor for a fresh outline and reads
the files fresh: the editor's cache makes that cheap, and it is always current.

The same thinking applies to the provider's prompt cache. Keeping the whole repository there would not help: any
edit or scope change breaks the cached part, cached tokens are still billed (at a lower price), and the model still
has to read all of them. A scoped outline is smaller, cheaper and easier for the model to get right. What the cache
is good for is the text a run sends more than once, which is what the next section covers.

### The architecture map: knowing where you are

The **Architecture** tab draws the workspace the way you think about it, not as a folder tree.

* **Level 0** shows the projects and which depends on which, built from the code on every refresh (0 tokens). Related
  projects fold into groups; double-click one to zoom in, and the breadcrumb's ▾ jumps to its siblings. **Group with…**
  on a project groups it by hand: [reference](reference.md#architecture-map-tab).
* **Level 1** shows one project's flow: its steps, each tied to the code that implements it. **Map flow** builds it
  once with the model; from then on every refresh checks it against the code, for 0 tokens. **Remap flow** on a mapped
  project maps it again from scratch, keeping your pinned steps and edited transitions. On a large project, **Map the
  rest** maps the files no step covers yet as extra flows, round by round, without touching what is mapped.

What it is good for:

* **Aiming a run.** **Pin as scope** on a project or step, and the next Task or Plan run starts there. *Look around*
  lets discovery search, with the pinned code always read in full; *Only these* skips the search and reads only the
  pinned code, plus outlines of its neighbours. Pins and folder scopes share the scope picker, and its last line says
  what the next run will read.
* **Seeing where the code has left the design.** A step whose code changed shows *Edited*, a changed signature
  *Drifted*, code that is gone *Stale*. If an edit kept the step's meaning, **Still correct** makes the code the new
  baseline; if not, **Update steps** has the model redo just those steps. A new file in a mapped project counts too:
  when it holds no step (a helper, a model), **New file not part of the flow** marks it as seen at no cost. Dependencies the map does not show, and ones
  you marked **Avoid**, appear as hints: a nudge, never a block.
* **Starting work where it belongs.** **Plan here…** or **Task here…** on a project or step switches the prompt bar to
  that mode with the next run focused on that code ("In Core ▸ Engine: " is filled in when the prompt is empty); type
  the request. While a plan is open, a project it creates that has no code yet shows as a dashed **New: src/Billing**
  card; it turns into the real project once the code exists.
* **Asking about one part.** **Ask about it** opens Quick Ask with that node's code and an outline of its neighbours,
  not the whole workspace.
* **Listening to the map.** **Read** in a card's or arrow's right-click menu reads aloud what the mapper wrote: a
  card's name, description and note, a hop's label, or an arrow's two ends and condition. While it reads, the item
  says **Stop Reading**.

How it stays out of your way:

* **Quiet where the code agrees.** Committed edits get a grey badge shown after every other status; your work in
  progress (unsaved or not committed) stands out.
* **Stale means the map is out of date, not that the code fails.** What to do about it is your call: **Still correct**,
  **Update steps**, or leave it.
* **Free until you ask.** Building Level 0 and checking a mapped flow against the code cost nothing. Only the actions
  that call the model cost tokens, and each shows its estimate before you click.

A step's kind shows in its shape and colour: a **Decision** branches the flow, a **Boundary** leaves the code (I/O,
network, another process), an **Error handler** runs when something fails. The map is on for every workspace;
Settings → General turns it off. Labels and states: [reference](reference.md#architecture-map-tab).

### Prompt cache

A run sends some text more than once: the outline from one task to the next, the files from Phase 1 to Phase 2. A
provider that has it cached charges far less for it and answers sooner. Two profile settings, off by default, lay
requests out for that:

* **Cache the Phase 0 outline across tasks:** the next task's discovery reuses the outline. Pays off when you keep the
  same scope and start the next task soon.
* **Reuse the run context in Phase 2:** code generation reuses what Phase 1 read.

**Where it works:** Claude (`anthropic`), Gemini's own API (`gemini`) and OpenAI's own API (`openai` without a base
URL). With both settings on, the next task's discovery and each run's code generation mostly read from the cache.
Leave them off for proxies, local servers and other providers. With both off, requests are sent as before the
settings existed, except that Claude always caches the workspace knowledge.

**Limits:** the cache lasts minutes to an hour, so a task started later sends the outline in full again; a yellow note
under the settings tells you when the profile's setup keeps the cache from working. The rest, local proxies included,
is in the [reference](reference.md#prompt-cache).

### Context folding: see the logic, not the boilerplate

Not every change deserves the same attention. The model labels each change with a kind, ranked from **Boilerplate**
through Config, Test, Helper, UI, Presentation and Integration up to **Core Logic**. Cards at or above a rank you choose
open by themselves; the rest start collapsed. So the wiring stays out of your way and the business logic is what you
read first.

Set the rank with **Auto-Expand Changes** (Settings → Appearance). Challenges fold the same way, by severity, with
**Default Collapse Threshold**.

### Challenge level: how hard the model thinks the task is

Before it designs anything, the model rates the task from **Trivial** to **Complex**. The rating is shown on the task
and has one practical effect: how much friction Direct Apply gets (see above). It never stops a task from running, and
it never stops you from applying by hand.

### Craftsman's Stub: write the core yourself

Turn on **Craft Mode** (Settings → Pipeline, off by default) when you want to keep the interesting part of a task for
yourself. Plan mode then marks up to two tasks whose core is a self-contained algorithm or domain rule with
**[Craft]**, and a **Craft stub** toggle appears on pending plan tasks and in Task mode (there it resets after each
completed run). A [Craft] task starts with the toggle ticked; untick it to have the task written in full, or tick it on any
other task. With it on, the model writes the types, wiring and callers in full and leaves one method's body as a TODO with
its contract, invariants and edge cases, plus a not-implemented stub, so the code compiles and you write the logic.
It never stubs a method that runs at startup, so the app still runs until you fill it in. **Retry** on the stubbed
change keeps the stub.

### Starting the next plan task early

By default a plan task starts generating as soon as the tasks it depends on have *generated* their changes, and it is told
about those changes. The wait for the model then hides behind the time you spend applying the previous task. If you
later change or reject something that a waiting task relied on, that task is marked stale and shows why. Prefer strict
order? Turn off *Start the next plan task before the previous one is applied*.

### Seeing the prompt

The **Prompt Composition** tab shows every layer of what was sent and how much room each takes. Stable layers come
first so the provider can cache them, which keeps turns fast and cheap ([Prompt cache](#prompt-cache)). The parts you author are the prompt files and
the workspace knowledge files in your repository (`CONTREPOINT.md`, `agents.md`, `project.md`).
The [reference](reference.md#prompt-composition) lists every layer.

### Keeping a session healthy

Prefer a fresh session per finished feature. **Compact Journal** replaces older turns with a summary when a long
exploratory session needs room; treat it as an escape valve.

**Backups.** Once a week, when the app starts, your history file is copied as a backup next to it. Backups older than a month
are deleted; the newest is always kept. *Settings › General › History backups* opens the folder. To go back to a backup, close
Contrepoint, move `history.db` and `history-log.db` away, and rename the backup to `history.db`.

Fresh sessions pile up: **Manage sessions…** in the session menu deletes the ones you no longer need in one go
([reference](reference.md#manage-sessions)).

### Staying oriented without noise

A cue sound, the taskbar flash or a desktop notification tells you a task is ready while you are in the editor; each
can be turned off ([reference](reference.md#task-ready-cues)). On Windows, a click on the notification brings the app
forward.

### Reading aloud

Right-click what the model wrote and choose **Read**. It is off until you pick a voice with *Narrator Engine*
(Settings → Audio & Notifications):

| Narrator Engine | Works in | Where the text goes |
| :--- | :--- | :--- |
| *Phonon* (suggested) | Both apps | Stays on your computer |
| *Windows Offline* | Windows app | Stays on your computer |
| *Edge Neural* | Both apps | Microsoft; an unofficial use that can stop working |
| *Llm Audio Api* | Both apps | The speech API you set: an online service, or a server on your own computer |

**Phonon** is a free English voice by Gradium, small enough to run on a laptop's processor. Pick it and press **Install
Phonon** in the row below, or in the message that **Read** shows while no voice is set. It downloads about 76 MB once: a
program from GitHub and its voice model from Hugging Face, both checked against the hashes this version of Contrepoint was
tried with. They go into Contrepoint's own data folder, both apps share them, and **Remove** deletes them. After that it
works offline.

* **What it needs:** Windows or Linux with a processor that has AVX2 (most since 2015), Linux on ARM, or macOS 15 or later.
  There is no version for Windows on ARM. It is not tried on a Mac yet.
* **If it cannot start:** the program is not digitally signed, so an antivirus program or a rule on a work computer may
  block it. The message then says so; pick another narrator, or allow the program.
* **How it reads:** the program runs once for each part of a text, while the part before it plays. Reading starts
  after a second or two.

**Another language, or no install:** *Llm Audio Api* is set up for OpenRouter at first and then needs only your key. Such a
service gets the text and may charge for it. For a server on your own computer, write `127.0.0.1` in the base URL: on
Windows, `localhost` can add two seconds to each part.

---

## 6. Under the hood: three passes per task

A Task or Bug turn takes up to 30 seconds with the right models (section 3). It gets there without embeddings or
wandering agent loops, in three passes:

1. **Discovery.** The model sees a compact outline of the workspace and names the files it needs. They are read fresh
   from the editor each turn, so edits you made by hand are always included. In a folder with no source files yet (a
   new project), discovery is skipped and the task starts from your prompt alone.
2. **Planning.** With those files, the model submits the change set: its notes, the challenges it sees, alternatives,
   and the changes as a small dependency graph. No code yet. If the design has more than 15 changes, Contrepoint asks
   before it goes on: Plan mode or smaller tasks usually serve you better. Stop, and your prompt is still in the box.
3. **Synthesis.** The code for each change is generated, in parallel or in batches, while you are already reading the
   design.

Plan mode adds one call *before* all this: goal in, up to 8 tasks out, no code. Each task then runs through the three
passes.

The model never answers a Task in prose. Every pass returns a fixed structure, which is what lets the app draw a
graph you can act on instead of a wall of text to parse.

---

## 7. Sharp edges and escape hatches

* **The selection is slightly off.** Fix it in VS Code and paste where it belongs. The next turn reads the file fresh.
* **You edited the code after the change was generated.** Arm & Locate still selects it and tells you, so you can merge
  your edits in as you paste. Direct Apply refuses and reports a conflict. To make Arm & Locate refuse too, turn on
  **Refuse to Arm Edited Code** (Settings → Pipeline, off by default). After a conflict, merge the change in by hand and
  press **Mark done**, or **Revise** the task so it is generated again from the current code. Mark done does not check the
  file, so later tasks assume the change is really there.
* **Two plan tasks changed the same method.** The later card says *Also changed by task 1*. It was written with that change
  in view, but check that the lines you want are still in its code.
* **New compile errors after applying.** The app compares editor errors before and after and offers one follow-up to
  fix them. A running plan waits until the errors are gone or you choose to continue.
* **The design gets murky.** Drop out to raw chat, sort it out, and come back with a clearer prompt.
* **A tedious mechanical sweep shows up.** Hand it to an agent harness and return when it is done.
* **You open another folder in VS Code.** The app stays open and asks whether to connect to the new folder. *Connect*
  stops a running task (retry it from the old folder's session) and switches to the new folder's sessions; *Not now*
  keeps it on the old one until you press `Ctrl+Alt+D` (Linux: `Ctrl+Alt+Shift+D`, macOS: `Cmd+Alt+D`) in the new
  window.
* **You open a subfolder of a repository.** It is a workspace of its own: its own sessions, map and scopes, and only
  its own files are read. When the app connects, the editor asks once. **Use repository knowledge files** also sends the
  `CONTREPOINT.md`, `agents.md` and `project.md` at the repository root (nothing else there, and nothing in between);
  **Open repository root** opens the whole repository instead. The app's Settings reset the answer
  (*Reset Repository Choice*). A folder outside any git repository counts as the whole project and gets no warning.
* **You close the folder or the window** (or VS Code reloads, or Neovim exits or runs `:Contrepoint disconnect`). The
  editor tells the app it is leaving: the session bar reads *Not connected* and Task, Bug and Plan runs wait; Ask still
  works. The same folder, opened again, connects without a question; another folder asks first.
* **The editor goes away without a word** (it crashed or was killed). The app says *Connection lost*, with the same
  waiting runs, and asks before it reconnects, even to the same folder.

### Reporting a crash

Open an issue on the project's GitHub page with the **Bug or crash** form. It asks for the version, the app, the
platform and the error, and nothing more.

* **The logs folder:** **Open logs** on the Health panel opens it. By hand it is `%LOCALAPPDATA%\Contrepoint\Logs` on
  Windows, `~/.local/share/Contrepoint/Logs` on Linux and `~/Library/Application Support/Contrepoint/Logs` on macOS
  (or the `Logs` folder in the profile folder, if you started the app with `--profile-root`).
* **What to copy:** in the newest `brain-<date>.log`, the entry marked `[FTL]` (the app stopped) or `[ERR]`, with the
  indented `at …` lines under it. They name the file and line, which is what a fix needs.
* **How the app was doing:** **Copy diagnostic bundle** on the [Health](reference.md#health) panel copies a summary: the
  connection, the last model calls, retries and errors. It names files and folders, so read it before you post it.
* **What never to post:** a whole log file, and never `prompts-<date>.log`. Both hold your prompts, your code and the
  model's answers. Check what you copy, and replace file or folder names you would rather not show.
* **The app closed and the log says nothing.** The crash happened below .NET, so the system kept it instead:
  * **Windows:** Event Viewer › Windows Logs › Application, an *Application Error* entry for `Contrepoint.Wpf.exe` or
    `Contrepoint.Godot.exe`. Copy its text.
  * **Linux:** start `./Contrepoint.Godot.x86_64` from a terminal and copy what it prints when it stops.
  * **macOS:** the Console app › Crash Reports, the newest `Contrepoint` entry (also in
    `~/Library/Logs/DiagnosticReports`). Copy the part from *Exception Type* to the end of the first thread.
* **A security problem** goes privately, as `SECURITY.md` in the repository describes, not in an issue.

---

## 8. No warranty, no guaranteed support

* **As is.** Contrepoint is provided as is, without warranty of any kind. You use it at your own risk.
* **Data loss is possible.** Contrepoint changes, replaces and deletes files in your workspace. Keep your work in
  version control, and commit before you start a task or plan.
* **You stay the reviewer.** The model writes the changes and Contrepoint places them, but you decide what is applied
  and committed. Review every change before you apply or commit it.
* **No promise of fixes or support.** Bug fixes, updates and answers to questions come when they come, or not at all.
* **Pay what you want (suggested $15; $0 is fine).** Any checkout, $0 included, gets you a licence key that registers your copy,
  ends the trial reminders and unlocks the key benefits (the Copernican Heliocentric and Spinoza's Conatus graph themes, the Campanile Bells and Glass Armonica sounds); register it in Settings › Licence; nothing in your work is ever locked. It supports development, but does not buy support or guaranteed fixes and updates. This does not affect
  any rights you have by law as a consumer.
* **Keys and builds.** API keys stay on your machine, in your OS's key store, and go only to the profile's provider;
  nothing is sent to us. Release files are built by GitHub from the public source and published with their SHA-256
  hashes. Use only files from the project's GitHub Releases page; the source repository's README explains both and
  how to check a download.
* **Model costs are yours.** Charges from your model provider are between you and that provider.
* **The licence decides.** The [LICENSE](../LICENSE) file sets the full terms; this section only summarises them.

---

The [reference](reference.md) has the settings, the shortcuts and what each screen shows.
