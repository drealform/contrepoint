# Contrepoint features

What Contrepoint does, as of version 1.1.3. This is the overview: small options and shortcuts are left out. The
[manual](manual.md) explains how to work with each part, the [reference](reference.md) lists every setting and key.

**In one line:** you describe a change, the model designs it as a small set of edits and writes the code, and you decide
what lands, in your own editor.

## 1. Ways to ask

| Mode | What you get |
| :--- | :--- |
| **Task** | One cohesive change, designed as a set of small edits, then written. |
| **Bug** | The same, aimed at the root cause of a defect rather than the symptom. |
| **Plan** | A bigger feature sliced into at most 8 tasks that you edit and approve before any code is written. |
| **Ask** | An answer about the code, with headings, tables and code drawn as they should look; nothing is changed. |
| **Quick Ask** | A side window for a question, on its own or about one change or map node. Works while a task runs; nothing is saved. |

- **Rich prompts:** attach files, screenshots, the open file or a selection, and the editor's current errors.
- **Dictation:** speak the prompt; speech is recognised on your machine (Whisper).
- **Quick mode:** a shorter design, with one alternative and only the major risks.

## 2. Designing a change

- **Three short passes:** find the files, design the change, write the code. No embeddings and no agent loop. Up to about
  30 seconds with fast models.
- **A design you can act on:** the edits as a dependency graph, grouped by file, with notes, risks and a difficulty
  rating. You read it while the code is still being generated.
- **Alternatives:** when the model offers another design, switch to it.
- **Callers included:** when a request renames, removes or changes the signature of a member, your editor's language server
  finds where it is used, and the model gets those places too.
- **Big tasks ask first:** above 15 changes, the app asks before it generates code and suggests a plan or a smaller task.
- **Push back and revise:** answer a risk or add a note, and the task is designed again.
- **Two views of the same design:** the graph, or the Linear Codex, which reads top to bottom like a document.
- **Focus on what matters:** core logic opens by itself, boilerplate stays folded.

## 3. Plans

- **Edit before you run:** change, add, reorder or remove tasks, choose a model per task, or re-plan with a note.
- **Generate ahead:** the next task is written while you apply the previous one, and is marked stale if you change
  something it relied on.
- **Tasks that share code:** two tasks can change the same method; the later one tells you to check that the first one's
  lines are still there.
- **Stops on trouble:** a plan waits when an applied task leaves new compile errors.
- **Resumable:** a stopped plan continues where it was, also after a restart.
- **Craftsman's Stub** (optional, also for a Task): the model builds everything around the core algorithm and leaves that
  method body for you to write.

## 4. Applying changes in your editor

- **Arm & Locate** (the default way): the code goes on the clipboard, already indented, and the editor selects the place.
  You paste, adjust as you like and save; what you save is the change.
- **Direct Apply:** the app writes the change for you. A lock you control adds friction on harder tasks.
- **Inspection Focus:** one change at a time from the keyboard, with a before/after view. After a save, the next change is
  shown first; you decide when to arm it.
- **Error follow-up:** compile errors are compared before and after, with one follow-up task offered to fix new ones.
- **Errors that are not there:** when the C# language server misses a new file, one button restarts it (VS Code, and Neovim
  0.12 or newer).

### Manual changes: the work you do yourself

- **Steps instead of code:** work that no file edit can do, or that you want to keep for yourself, comes as a few short
  steps, in order with the code changes.
- **You decide what stays yours:** say so once in your project rules.
- **At your own pace:** mark where you stopped and continue later, also after a restart.

### Protection against overwriting your code

Nothing is written until you paste or apply it. When the app writes a change itself (Direct Apply), it would rather
refuse than guess:

- **Your edits since the design:** if you changed the target code after the change was generated, it is refused as a
  conflict, with the lines named. Arm & Locate selects the code and warns you instead; a setting makes it refuse too.
- **Unsaved work:** a file with unsaved changes is never written to or deleted.
- **The right place:** a change that fits several places equally well is refused, and the places are listed. Arm & Locate
  selects the first one and names the others.
- **Existing files:** a new file never replaces one that already has content the change was not made from.
- **Checked after writing:** unbalanced brackets or tags, a lost neighbouring method or class, or a duplicate member in C#
  undo the edit, and the app says why. If you typed in the file meanwhile, your typing is kept and you are told.
- **Deleted files go to the trash**, not away for good.
- **Only your project:** files outside the open folders are refused, unless you have them open in the editor.

These checks catch misplaced and outdated edits, not wrong logic, so keep your work in version control.

## 5. Controlling what the model sees

- **Folder scopes:** limit a run to named parts of the repository; they can be detected from its projects.
- **Map pins:** aim a run at one project or step of the architecture map.
- **Exclusions:** keep generated and vendored code out.
- **Project rules:** `CONTREPOINT.md`, `AGENTS.md` and `PROJECT.md` go with every request. Other documents can be listed
  with when to use them, and are sent only when they fit.
- **Always current:** files are read fresh from the editor each turn, unsaved edits included.
- **Editable prompts:** every instruction to the model is a Markdown file you can change, reload or reset.
- **Prompt Composition:** shows each layer of what was sent and how much room it takes.
- **Size guard:** very large requests ask before they are sent.

## 6. Architecture map

- **Projects and dependencies**, drawn from the code at no token cost, with groups you can zoom into.
- **Flows:** on request, the model maps a project's steps and the calls between them, each tied to its code. Large
  projects split into connected rooms.
- **Drift detection:** steps are checked against the code for free, and marked when the code has moved on. You confirm
  the step still holds, or have only those steps redone.
- **Start work from the map:** plan, run a task or ask about the selected part.
- **Design rules:** mark dependencies to avoid; the map hints when the code has them. It never blocks you.
- **Cost up front:** every action that calls the model shows its token estimate first.

## 7. Models and cost

- **Your choice of provider:** OpenAI, Anthropic, Gemini, DeepSeek, Kimi, GLM, Ollama, or any OpenAI-compatible endpoint,
  local servers included.
- **Quick add:** a working setup from a provider and an API key.
- **A model per pass:** for example a strong one for design and a fast one for finding files and writing code, plus a
  thinking level and a fallback when a model keeps failing.
- **Prompt caching** on Claude, Gemini and OpenAI, to cut cost and waiting time.
- **Model benchmark:** 8 built-in cases score a model on finding files, planning and coding, with a leaderboard.

## 8. History and Git

- **Sessions and timeline:** every run is kept and can be reopened. Later tasks know what earlier ones did, and long
  sessions can be summarised.
- **Commit** the workspace from the timeline, with a suggested message; each commit is a marker you can open as a diff.
- **Revert** a commit with a new commit, and **push** to the branch's upstream after a confirmation. No force push.
- **Weekly history backups.**

## 9. Detailed diagnostics and health checks

- **Health at a glance:** the state of the editor connection, your history and the model.
- **Every model call measured:** time, speed, tokens and cache hits, with slow calls, retries and errors marked.
- **A searchable log** of each run, down to the model's raw answer.
- **A report for a bug** in one click.

## 10. Apps and editors

| Part | Options |
| :--- | :--- |
| **App** | Windows app (WPF) · cross-platform app (Godot) for Windows, Linux and macOS (macOS experimental) |
| **Terminal** | The core loop without a window: Task, Bug, Ask, changes, timeline, model and scope. No Plan mode, map or full settings. |
| **Editors** | VS Code 1.128+ and forks (Cursor, VSCodium, Windsurf) · Visual Studio 2022 17.14+ · Neovim 0.10+ (beta) |
| **WSL** | VS Code and Neovim inside WSL work with the Windows app |

- **Guided install:** the editor extension downloads the matching app after you agree, and checks its SHA-256.
- **Read aloud:** right-click anything the model wrote and choose **Read**. **Phonon**, a free English voice
  that runs on your own computer, installs with one click; any OpenAI-compatible speech API works too.
- **Look and sound:** six graph themes, four sound themes, visual effects, and notifications when a task is ready. All
  optional.

## 11. Privacy and trust

- **No server of ours and no telemetry.** Code goes only to the model provider you pick, or stays local with a local
  model. Optional extras go online: the online narrators send the text they read to Microsoft or to the speech API you
  set. The first dictation downloads its speech model, and installing Phonon downloads the program and its voices.
- **API keys** typed in Settings stay in the operating system's key store, never in a settings file or log.
- **Full request log:** every request and answer is written to a local file, deleted after 14 days.
- **Public source and verifiable builds:** releases are built by GitHub Actions, with a hash and attestation per file.

## 12. Licence and price

Pay what you want, $0 included. After the 14-day trial everything keeps working; a key ends the reminder and unlocks two
graph themes and two sound themes. The source is under PolyForm Shield 1.0.0.

## What it leaves out on purpose

- **No autonomous agent:** it does not run on its own, and nothing lands without your action.
- **No mass refactoring:** sweeping mechanical changes suit an agent better.
