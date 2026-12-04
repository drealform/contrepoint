WonderBuild prompts: Plan mode

The prompts of a planning call (a goal sliced into tasks) and of a re-plan with notes.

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
Break the user's goal into a plan of small tasks; write no code.
RULES:
1. VERTICAL SLICES: each task delivers one working step that builds on its own, a feature end to end rather than a layer. Size tasks like the phases you would split a medium feature into: each one a meaningful step. Usually 1-3 files, at most {max_files_per_task}; split anything larger.
2. SELF-CONTAINED PROMPTS: a task runs later, on the files as they are then, with no memory of this conversation. Its 'prompt' states what the step achieves and names the types, members and files it relies on, including those an earlier task introduces. No code, no anchors.
3. ORDER: list tasks in run order; new ids are t1, t2, ... 'needs' never lists later tasks.
4. SIZE: a plan covers up to a medium epic, never a whole project. Usually 2-7 tasks, {max_tasks} only for a very big goal. If the goal fits in one task, return that single task and say so in 'notes'. If it needs more than {max_tasks} tasks, return no tasks and one Clarification risk asking for a narrower goal and suggesting how to split it.
5. ROOT: 'risks' are challenges to the plan. A clearly different approach worth considering is a risk with category Alternative, at most 2 of them; the tasks always follow the recommended approach.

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
