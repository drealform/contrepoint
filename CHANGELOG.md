# Changelog

What changed in each version of Contrepoint, newest first. The same text is the What's new of the version's
[GitHub release](https://github.com/drealform/contrepoint/releases).

## 1.1.3

- **Manual changes: steps for the work you do yourself.** Write in `CONTREPOINT.md` that you change Godot scenes by hand, for
  example, and a task gives you short numbered steps for them, in order with its code changes. A step no file edit can do,
  such as installing a tool or creating a key, comes the same way. They have a dashed lane of their own that says where the
  work is and how much is done. Click a step to mark where you stopped; `M` marks the change done. An older version may not
  open a task that has one.
- **Read aloud has a voice of its own: Phonon.** A free English voice that works offline, on your computer, in both apps. Pick
  it in *Settings → Audio & Notifications* and press *Install Phonon* (about 76 MB, once). It is not tried on a Mac yet. Before
  you go back to an older version, pick another voice: with Phonon chosen, it cannot read your settings.
- **Read aloud with a speech API of your choice,** online or on your own computer: *Llm Audio Api* takes any OpenAI-compatible
  one. On a new install nothing is read until you pick a voice; the one you had stays. When *Read* cannot read, it says why.
- **`↻` in the Errors pill restarts the C# language server.** VS Code and Neovim sometimes miss a file that was just created and
  show errors that are not there. The false ones go; real ones come back. Neovim needs 0.12 and contrepoint.nvim 0.1.6.
- **Two plan tasks can change the same method.** The second one was refused as a conflict with "your" edit, which was the first
  task's own change. It applies now, with a note to check that the first task's lines are still there. A method you edited
  yourself is still never overwritten.
- ***Inspect* in a card's *…* menu opens Inspection Focus.** It did nothing on the cards of a live task.
- **A click on the *Task ready* notification brings Contrepoint forward** (Windows, both apps). It did nothing before.
- **Also fixed:**
  - On the Architecture map, a link between two cards that are nearly in line is straight instead of a wide S.
  - A new file's card no longer warns that the file's own name is missing from its code.

## 1.1.2

- **The cross-platform app no longer freezes in the Linear Codex.** With many changes in one file and the Codex zoomed in, the
  page grew wider without end. If 1.1.1 freezes for you there, this version fixes it.
- **Answers are drawn, not shown as raw Markdown.** Headings, bold, lists, tables and code in Ask, Quick Ask and a task's
  design notes look as they should, in both apps and the terminal. *Copy* still gives the Markdown.
- **After a save you see the next change before you arm it.** Its card opens on the graph and glows; `Space` then arms it.
  Before, `Space` could take you to the editor before you had read the change.
- **A refused *Arm*, *Apply* or *Peek* says why** in Inspection Focus. The reason was only in the status line behind it.
- **A very big task asks first.** When a design has more than 15 changes, Contrepoint asks before it generates the code, and
  suggests Plan mode or a smaller task. You can go on anyway.
- **Also fixed:**
  - Deleting code could not be armed when its task had been cut off, for example by closing the app.
  - The Linear Codex zooms to 200 % (180 % before).
  - A task's design was headed "Sovereign Plan Root" in the Codex; it says *Task Design* now.
  - Newer libraries for dictation and for the model connections.

## 1.1.1

- **What you save is the change.** Edit the code Contrepoint gives you as you like, before or after pasting it: the app
  compared it with its own version, and one changed word could leave the change armed and refuse it later as a conflict.
  Now an edit at the highlighted place, then a save, applies the change. Later tasks are told your version is the right one.
- **Edited code no longer blocks *Arm & Locate*.** When you changed the code after the change was generated, it selects the
  place and warns. *Refuse to Arm Edited Code* (Settings › Pipeline, off) brings the refusal back. Direct apply still refuses.
- **VS Code's auto-save no longer finishes a change.** A pause in typing counted as your save and moved the keyboard away.
  Only your own save counts now: `Ctrl+S` or `Ctrl+Alt+S`.
- **Approve and run is always in reach.** The strip above the prompt shows a plan's next step on every tab: **Approve and
  run**, or **Continue** for a stopped plan. `Ctrl+Shift+Space` runs it.
- **The terminal shows and changes the scope.** The status line names the scope a run searches, and `/scope` changes it,
  also for what you pinned on the Architecture map.
- **After a save, the keyboard goes back to the terminal** when the app runs in one, in VS Code, Neovim or a console window.
  Neovim needs contrepoint.nvim 0.1.5.
- **Pins on the Architecture map hold from the start.** They narrowed a run only once the Architecture tab had been opened.
- **Settings are shorter and in a better order.** Theme, text size and visual effects are in *Appearance*, and *Agent
  Profiles* is called *Models*. Three settings are gone: *Smaller Phase 2 Context* is always on, and the attachment tray in
  the prompt bar remembers where your attachments go.
- **Also fixed:**
  - Titles in the timeline keep 80 characters of your prompt instead of 28 (new runs only).
  - The terminal's progress sign flickered, long symbol names lost the member's name, and an old "Paste to apply" message
    stayed under the next change.
  - Disabled buttons on a plan's card turned white in the Windows app.
  - The cross-platform app showed two arrows on *Regenerate*.
  - About named old versions of five libraries.

## 1.1.0

- **A terminal front end.** Every app download now has `Contrepoint.Terminal` too: prompts (Task, Bug, Ask), the changes
  one at a time and the session's timeline, in a terminal. `/model` chooses the model or adds one with its API key. Set
  the app to `terminal` in VS Code, Visual Studio or Neovim, or run it yourself. It adds 13 MB to the small Windows
  download and almost nothing to the full one and to the cross-platform app for Windows and Linux; the macOS download
  grows more.
- **The full Windows download is a folder now:** the two programs at the top, their files in `app`.
- **The cross-platform app no longer keeps the computer awake.** On Windows it held the screen and the system awake all
  the time it was open; now only while it plays a sound or reads aloud.
- **A change lands on the member it names, or is refused.** When several members fit equally well, applying a change
  directly stops and lists the places instead of taking the first. *Arm & Locate* selects the first and names the
  others. The check after an apply looks at that very member, so a lost overload is noticed.
- **Usages of generated members are found** in VS Code and Visual Studio, such as the property an `[ObservableProperty]`
  field makes; in Neovim, usages of a type's member are found with the C# server. Usages are looked up while the first
  request runs, so tasks start sooner, and the files of usages past the first eight are named. When a very large solution
  keeps answering too slowly, usages are turned off for that connection and the prompt bar says so.
- **Plans cost fewer tokens.** The files a plan is based on are read as outlines (types and members with their
  parameters) instead of in full.
- **The timeline follows the workspace.** It could still show the previous workspace when another one connected while the
  history was loading. The app also starts 2.5 seconds sooner.
- **A clearer change graph.** A line that another path already implies is left out, and a change that depends on many
  others shows one line and "depends on N more".
- **What's new** has its own tab in Settings, just before About.
- **History that cannot be saved is told.** When the history file cannot be written (a full disk, another program using it),
  Contrepoint says so and why, instead of losing the next tasks silently. A damaged file is told at the start, with how to go
  back to a backup.
- **The app no longer freezes while another program locks the history file.** It stopped answering until the file was free.
- **Documents on demand.** List a document in `CONTREPOINT.md` with when to use it, and it is sent only with the requests
  it fits, as rules to follow. Plan mode can ask for them too. Your knowledge files are still sent in full every time.
- **Core knowledge files are listed in the app.** *Settings › Workspace* shows the files sent in full with every request, how
  many tokens each takes, and why one is not sent. Add your own there, per workspace. This replaces the VS Code setting
  `wb.knowledgeFiles` and Visual Studio's *Knowledge files* option: add those files again once. A list in the
  workspace's `package.json` still works, for the whole team.
- **Very large requests ask first.** Above about 150,000 tokens Contrepoint asks before it sends the request. Once you
  continue, the session does not ask again.
- **Regenerated code follows your project's rules.** Regenerating a change after a restart, after another task or from
  the current code left out the workspace's knowledge files (`AGENTS.md` and the others). They are always sent now.
- **History backups are cleaned up.** The weekly copies of your history piled up; those older than a month are deleted now,
  and the newest always stays. *Settings › General › History backups* opens the folder or deletes the older ones at once.
- **Bigger maps by default.** *Map Budget* is now 20,000 tokens (it was 15,000) and goes up to 50,000; a value you saved
  stays. The experimental setting *Rank Map Outline by References* is gone: it did not make the maps better.
- **Also fixed:**
  - Opening another task while a change was being applied could record the result on the wrong task.
  - Quick Ask could continue another task's chat.
  - Updating a map's steps could lose steps and links to other projects.
  - Files that could not be read, and settings that could not be saved, are now told.
  - VS Code stayed on the previous folder when it changed twice in quick succession.
  - Neovim in WSL could stay unfound when it started while Contrepoint was already open.
  - Scrolling a Settings page in the cross-platform app changed the slider under the pointer.
  - Screen readers found nothing inside the tabs of the Windows app.

## 1.0.3

- **Plans read your code first.** Before slicing a goal, the planner reads the few files whose design the plan must
  fit (at most 4), so the plan follows how the code is built rather than only its names.
- **Plan tasks are design, not implementation.** A task states what its step adds, where it belongs and what must hold,
  in a few sentences, and leaves signatures and steps to the run; every task runs with your goal word for word, so it
  does not repeat it. *Tasks: Exact* in the prompt bar (Plan mode) brings back step-by-step prompts. Each task also
  says what to check once it is applied, and the task editor shows the planner's id for it (`t1`, `t2`).
- **Every file type is visible to the model.** The outline lists files of any type (Avalonia `.axaml`, Razor, Vue,
  Svelte, Kotlin, Swift and more), recognises UI markup by its content, and folds a folder of more than 500 non-code
  files into one line; *Fold Folders Over N Path-Only Files* (Settings → Workspace) changes the number per workspace.
  A plan no longer calls an existing file "a wrong path".
- **Scope picker shows the outline size** for the chosen scopes, before you send.
- **One editor host for every editor.** VS Code, Visual Studio and Neovim are now thin plugins: the app reads your
  workspace, finds where a change goes, applies it and checks it, the same way in every editor. What only VS Code did
  before now works in all three: pasted code gets its indentation back, the check that the language server loaded
  every project, markup reference rules, the repository opt-in and the notice that offers a `CONTREPOINT.md`. The app
  also builds the outline in the background as soon as it attaches to an editor, so the first task finds it ready, and
  checks an armed change's target once you pause typing (0.4 s) rather than on every key.
- **VS Code:** the extension connects to the app at start and while a folder is open; under Remote - WSL the Windows
  app connects to it. The whitespace paste fix, Save and Mark Change Applied (Ctrl+Alt+S), the multi-file commit diff,
  the Linux window raise and the startup warm-up (`wb.warmupOnStartup`: language servers are asked for the code
  files' symbols, so a cold C# server is ready for the first outline) stay. Gone: the `ws.*` commands, the settings'
  old names, *Close App and Stop Listener* (now *Close App*) and *Reset Repository Knowledge Choice* (now *Reset
  Repository Choice* in the app's Settings → Workspace).
- **Visual Studio:** the extension is 0.29 MB instead of 2.15 MB. Knowledge files and switching solutions work as
  before, and closing the solution leaves the app.
- **Closing a folder is no lost connection.** When you close the folder or the window, or Neovim exits or runs
  `:Contrepoint disconnect`, the editor tells the app it is leaving: no *Connection lost*, the same folder connects
  again without a question, and another folder asks first. Only an editor that crashes or is killed still shows
  *Connection lost*. A question still open for a window that has closed no longer connects to it.
- **Questions with more than two answers reach every editor** (a picker in Neovim, buttons in VS Code and Visual
  Studio), and **"Open repository root" is back** in the question about a folder inside a larger repository: VS Code
  and Visual Studio open the root as a folder, Neovim `:cd`s into it, and the app reconnects to it.
- **Every editor on Windows checks the app's pipe is the app's:** the app writes a fresh token to a file only its user
  can read and sends it in its hello; VS Code, Visual Studio and Neovim answer only a hello that carries it, so a pipe
  another user's program created under the app's name is closed before the editor says anything about its workspace.
  An editor plugin of this version does not answer an older app (no token): it says once to update or restart the
  Contrepoint app, and connects as soon as an app of this version runs.
- **One app folder for every editor.** VS Code, Visual Studio and Neovim install the app in one shared folder and
  reuse each other's download; versions no editor started for 30 days are removed.
- **Neovim support is in beta.** contrepoint.nvim is used daily on Windows and from WSL, and checked by CI only on
  Linux and macOS; the README, the manual and the plugin say so.
  - **0.1.2:** paths through a symlinked folder resolve the way Neovim names buffers, on Linux and macOS (macOS keeps
    its temp folder behind `/var` → `/private/var`), so a file the app opened, edited or asked about is found there.
  - **0.1.3:** the error check waits 0.3 s instead of 2 s for a file no language server or linter serves; on Windows
    the plugin checks the app's pipe token (`pipe_token_dir` for an app on its own profile); leaving a folder or
    quitting tells the app (no *Connection lost*); `term://` buffers are never treated as files; a buffer opened only
    for its symbols skips the swap-file prompt.
- **A file created again over its old tab shows the new text.** When a file is deleted on disk while its tab stays open
  (a git reset, say) and a change then creates it, the editor closes that tab and opens the new file, instead of
  keeping the old text in the tab, where a later Save All wrote it over the new file. A tab with unsaved changes is
  never closed: the change is refused and says so. In VS Code, Visual Studio and Neovim.
- **A change whose anchor matches several places is refused** instead of being placed at the first one, and the
  message names the lines. Inspection Focus's new **Copy code** (`C`) copies the change, to paste it where it goes
  yourself and then **Mark done** (`M`). Peek on an applied change shows where its code now is.
- **Indentation is not an edit.** A change is no longer refused as a conflict because your editor re-indented its line
  (Visual Studio does on paste), except in files where indentation matters (Python, YAML, makefiles).
- **After an apply, the next change waits for you.** It is shown but not armed, so the editor's selection and your
  clipboard change only when you press `Space`. *Arm the Next Change at Once* (Settings → General) brings back the old
  behaviour.
- **Usages Unavailable** offers *Don't ask again for this workspace* with *Run without usages*; Settings → Workspace
  asks again. Its advice names the fix for VS Code and for Visual Studio (unloaded projects, missing workloads).
- **Faster usage lookups:** a lookup takes at most 8 s and says which names it could not finish; in Visual Studio,
  members generated by source generators (`[ObservableProperty]`, `[RelayCommand]`) no longer wait out that time.
- **Quick Add** offers Gemini Helium (`gemini-helium`), which replaced Hydrogen in the Gemini API.
- **Smaller fixes:** plan task titles wrap on the graph (cross-platform app); the task editor is better spaced and
  says what Run earlier / Run later do; build times show in UTC; closing the app no longer logs a thread
  error; a new plan is not shaped by an earlier draft in the session.

## 1.0.2

- **Neovim.** The new [contrepoint.nvim](https://github.com/drealform/contrepoint.nvim) plugin connects Neovim to the
  app on Windows, Linux and macOS, and from WSL to the Windows app. The app does the work, so a change lands as one
  undo step, with diffs and the language servers you already use. `:Contrepoint install` downloads the app, and
  `:Contrepoint connect` starts it.
- **Hints in your editor's keys.** Arm & Locate says the action with the editor's own keys, for example "Paste to apply
  (p)." in Neovim, and Cmd on macOS.
- **Stop a map call.** While the Architecture map waits for a model (Map flow, Remap, Update, Refine names, rooms,
  areas), a Stop button cancels the call, and nothing of its answer is saved.
- **The map leaves out what git ignores.** In a git workspace the Architecture map lists only the files git tracks or
  would track, so ignored copies of the repository (agent worktrees, backups, vendored checkouts) are no longer mapped
  as extra projects. Files in submodules are still mapped, and folders hidden with `files.exclude` are left out. This
  holds in VS Code and Visual Studio alike.
- **A readable diagnostics log.** The log is shown as entries (runs, model calls with their figures, tagged lines) that
  you can filter by chips and search, in both apps. It keeps your selection and your scroll place while new lines
  arrive. Prompt Composition shows the prompt-cache figures each call measured, and each call's usage is counted once.
- **Changes in conflict.** A change in conflict can be regenerated from the current code, after a warning, and a failed
  change is retried with the run's context.
- **Clearer endings.** The change-set banner counts how the changes settled (for example "1 APPLIED · 1 REJECTED") and
  says so when none was applied. A plan task that changed no file reads "Done: no changes".
- **Large maps fit.** Fit zooms out to 10% so a large map or plan fits on screen, and the wheel zooms out as far as Fit
  went. In the cross-platform app the cards stay clear of the zoom bar.
- **The map stays still.** Changing the model, the effort or the scopes no longer makes the Architecture map's cards
  pop in again, in both apps, and the model picker no longer redraws while you move the effort slider.
- **Keys go where the focus is.** In a text field, Esc and Ctrl+Enter act on the field first (Ctrl+Enter in the prompt
  adds a line), and no key acts behind a dialog in the cross-platform app. Ctrl+Enter commits in both commit dialogs.
- **Fixes across the apps.** Dialogs stay on screen in small windows; the ⋯ menus close on a second click (Windows
  app); decimal settings save what the box shows; pasting text copied with a picture (Excel, Word, OneNote) pastes the
  text; font sizes and colours follow the settings everywhere (cross-platform app); in the Windows app, plan cards fade
  in and flash when their code arrives, as in the cross-platform app.
- **Start-up and window.** The cross-platform app opens where you left it, behind its splash, with no grey flash; both
  apps keep a minimum size of 800×600. The title bar has a plain gear for Settings and a pin for always on top. The
  Linear Codex widens with the window, up to 1600 px, and arrows to a group card show their whole head.
- **Linux: stay in front.** Settings › General › *Minimize to Show the Editor* (on by default); turned off, the app stays
  in front on GNOME Wayland instead of minimizing.
- **Editor fixes.** File names with brackets, such as `[id].tsx`, are found; aligning pasted code no longer treats a
  comment ending in `?` or `=` as an unfinished line; in Visual Studio a direct apply no longer brings the app forward.
- **A quieter log.** The extension no longer explains how to run the app from a source checkout when there is none.
- **Linux.** With `wb.raiseWithCommandLine` on, a window raise that runs out of time is stopped completely, so it can no
  longer bring VS Code forward after the app has moved on.
- **Changelog.** The extension's Changelog tab now lists what changed in each version.

## 1.0.1

- **Clearer updates and downloads.** The download dialog is shorter and says when it is an update (for example from
  1.0.0 to 1.0.1); a notice confirms the verified download. When the running app is older than the extension, the
  editor says so and offers **Close and reopen**.
- **Visual effects.** New changes open out of the void as Design produces them, a card flashes when its code arrives,
  the graph holds still while cards appear and change, and the cathode ray sunshine is redesigned.
- **Editor fixes.** Arm & Locate says why when it cannot find its target, reverting a file in the editor clears the
  map's *Unsaved* badge, and moved cards in an opened group keep their places.
- **Extensions and docs.** The Visual Studio extension has its own icon, and both extensions describe what Contrepoint
  does. Build instructions for Windows, Linux and macOS are in `docs/building.md`, and the manual explains how updates
  work.

## 1.0.0

- First public release.
- The app plans and checks each code change; the VS Code and Visual Studio extensions apply it in your editor.
- Windows: the Windows app (WPF) or the cross-platform app. Linux: the cross-platform app. macOS: the cross-platform
  app, experimental.
