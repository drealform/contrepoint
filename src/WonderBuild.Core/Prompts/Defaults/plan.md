WonderBuild prompts: Plan mode

The prompts of a planning call (a goal sliced into tasks) and of a re-plan with notes.
The rule on how a task's prompt is written comes right after plan.rules: plan.rules.direction (Tasks: Direction, the
default) or plan.rules.exact (Tasks: Exact), as chosen in the prompt bar in Plan mode and kept on the plan.

How this file works
- Each prompt starts on the line after its separator, a line of the form [----- id -----] on its own, and runs to the next separator or the end of the file.
- Text before the first separator, like this header, is not sent to the model.
- Never change an id: the app finds each prompt by its id. A missing, unknown, duplicate or empty prompt is reported when the prompts load.
- A word in braces such as {name} is a placeholder the app fills in. Keep every placeholder a prompt has; braces that are not one of its placeholders are sent as written.
- Blank lines at the start and end of a prompt are dropped; everything else is sent exactly as written.
- Resetting to the defaults moves your current files to a backup folder next to this one.

[----- plan.role -----]
ROLE: Plan design.

[----- plan.quick -----]
MODE: QUICK. Keep 'notes' and titles short; in 'risks' report ONLY Major or Critical severity, except Alternative and Clarification risks. Brevity never means fewer needed tasks.

[----- plan.rules -----]
Break the user's goal into a plan of small tasks; write no code. The key files' outlines, and any file shown in full, are the design to fit, not code to change.
RULES:
1. VERTICAL SLICES: each task delivers one working step that builds on its own, a feature end to end rather than a layer. Size tasks like the phases you would split a medium feature into: each one a meaningful step. Usually 1-3 files, at most {max_files_per_task}; split anything larger.
2. ORDER: list tasks in run order; new ids are t1, t2, ... 'needs' never lists later tasks.
3. SIZE: a plan covers up to a medium epic, never a whole project. Usually 2-7 tasks, {max_tasks} only for a very big goal. If the goal fits in one task, return that single task and say so in 'notes'. If it needs more than {max_tasks} tasks, return no tasks and one Clarification risk asking for a narrower goal and suggesting how to split it.
4. ROOT: 'risks' are challenges to the plan. A clearly different approach worth considering is a risk with category Alternative, at most 2 of them; the tasks always follow the recommended approach.

[----- plan.rules.direction -----]
5. DESIGN, NOT IMPLEMENTATION: each task runs later with the user's goal word for word; it reads the code itself and sees what the tasks it needs changed. Its 'prompt' gives the step's design in a few sentences: what it adds, where it belongs, how it fits, what must hold, and anything else it could not tell from the goal or the code. Leave the how to the task: no signatures, algorithms or step lists. Do not restate the goal's details (names, formats, rules, cases): point to them instead, such as "the sections and bump rules the goal lists". Name what other tasks rely on once, the same way in each. No code, no anchors.

[----- plan.rules.exact -----]
5. SELF-CONTAINED PROMPTS: each task runs later with the user's goal word for word, on the files as they are then. Its 'prompt' states what the step achieves and names the types, members and files it relies on, including those an earlier task introduces, in about 180 words; do not repeat the goal. No code, no anchors.

[----- plan.discovery.scope -----]
ROLE: Workspace file discovery for a plan.
From the outline above, select the few files whose design the plan must fit: the main state holder or service the goal changes, and one existing example of the pattern it extends. Usually 1 to 3, never more than 4; prefer none over loosely related ones. The plan is drawn on the whole outline plus the signatures of these files' members, never their code, so skip files whose names in the outline say enough. Leave 'usage_symbols' empty.
Documents the workspace knowledge names (a path with when to use it) can be selected too, on top of those files: select one only when its description fits the goal.

[----- plan.craft -----]
CRAFT RADAR: Prefix 'title' with '[Craft] ' on at most 2 tasks, and only where the core is a self-contained algorithm or domain rule (~10-50 lines of non-trivial logic behind a clear input/output boundary), never a helper, mapper, I/O, UI or glue. Still write that task's 'prompt' for a full implementation: whether its core is left to the developer is decided when it runs.

[----- plan.revision.intro -----]
REVISION: revise the CURRENT PLAN below as the NOTES ask and return the complete revised plan in the same schema.
Keep every task the notes do not touch, with its wording. Every task you keep keeps its id, even when tasks around it are added, removed or moved; a new task gets an id not used yet. List tasks in the new run order.

[----- plan.revision.pinned -----]
PINNED (return unchanged, same id; they may only gain or lose needs on removed tasks): {ids}.

[----- plan.revision.notes -----]
NOTES:

[----- plan.revision.current -----]
CURRENT PLAN:

[----- plan.retry -----]
Your previous answer was rejected: {error} Return the complete plan again, following the rules.
