# Changelog

What changed in each version of Contrepoint, newest first. The same text is the What's new of the version's
[GitHub release](https://github.com/drealform/contrepoint/releases).

## 1.0.3

- **Neovim support is in beta.** contrepoint.nvim is used daily on Windows and from WSL, and checked by CI only on
  Linux and macOS; the README, the manual and the plugin say so.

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
