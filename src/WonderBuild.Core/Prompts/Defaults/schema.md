WonderBuild prompts: schema

The field descriptions in the JSON schemas of the tools: what the model writes into each field of its JSON answer. They are sent with the tool definitions (or the JSON schema of a JSON reply), next to the field they describe.

The app fixes the shape of the answer: field names, types and allowed values (e.g. the action names) are set in code and cannot be changed here. Only the description text is yours. The entries are ordered by tool: request_workspace_files, submit_change_set (and each of its changes), stage_synthesized_code, submit_task_plan (its risks and tasks), then the Architecture DAG Level 1 flow (its steps, anchors, edges and portals; always asked for as a JSON reply, never as a tool).

How this file works
- Each prompt starts on the line after its separator, a line of the form [----- id -----] on its own, and runs to the next separator or the end of the file.
- Text before the first separator, like this header, is not sent to the model.
- Never change an id: the app finds each prompt by its id. A missing, unknown, duplicate or empty prompt is reported when the prompts load.
- A word in braces such as {name} is a placeholder the app fills in. Keep every placeholder a prompt has; braces that are not one of its placeholders are sent as written.
- Blank lines at the start and end of a prompt are dropped; everything else is sent exactly as written.
- Resetting to the defaults moves your current files to a backup folder next to this one.

[----- schema.discovery.intent -----]
One sentence describing the requested change

[----- schema.discovery.required.files -----]
Workspace-relative POSIX file paths with forward slashes (e.g. src/App/main.ts)

[----- schema.discovery.usage.symbols -----]
Existing members (Type.Member) the request renames, removes, or changes the signature of, so their usages can be updated; [] otherwise

[----- schema.changeset.missing.files -----]
Workspace-relative POSIX file paths (forward slashes, never absolute or backslashes) whose source code is missing from context but required to design the change set accurately; empty array [] if context is sufficient

[----- schema.changeset.notes -----]
1-2 sentences: the approach

[----- schema.changeset.risks -----]
What the user must check before applying (see REPORT in the rules); [] only when there are none

[----- schema.mutation.id -----]
Short unique id of this change, referenced by 'needs'

[----- schema.mutation.path -----]
Workspace-relative POSIX file path with forward slashes (e.g. src/App/main.ts); never absolute or with backslashes

[----- schema.mutation.desc -----]
Concise intent of this mutation

[----- schema.mutation.symbol -----]
Innermost member, type or element edited (a member rather than its enclosing type), named as it is in the file now (a rename names the current name, not the new one); the file name for file operations and for code outside any member (imports, usings, top-level statements)

[----- schema.mutation.action -----]
InsertBefore, ReplaceBlock, DeleteBlock, ReplaceSymbol, DeleteSymbol, CreateFile, ReplaceFile, DeleteFile or Manual

[----- schema.mutation.anchor -----]
Locates the edit; its form depends on 'action' (see ACTIONS in the rules). Empty for file operations

[----- schema.mutation.level -----]
Expected difficulty of this change

[----- schema.mutation.kind -----]
Role of this change in priority order (highest to lowest: CoreLogic > Integration > Presentation > Ui > Helper > Test > Config > Boilerplate). If a change spans multiple roles, pick the highest-ranked one. Any edit inside test code (tests, fixtures, mocks, test helpers) is always Test. Boilerplate is pure wiring/ceremony (imports, DI, DTOs, interfaces, forwarding); Config is build/manifests/settings/scripts/docs; Helper is small pure utilities/mappers; Ui is visual layout/markup/styles/scenes; Presentation is view models/controllers/UI state logic; Integration is persistence/serialization/IPC/HTTP/I/O boundaries; CoreLogic is domain rules, algorithms, state transitions and core behavior.

[----- schema.mutation.needs -----]
IDs of prerequisite mutations that must precede this mutation

[----- schema.mutation.provides -----]
Names this change newly introduces (not existing members it only modifies)

[----- schema.mutation.consumes -----]
Symbols outside this mutation consumed/referenced by it (e.g. types, properties, methods)

[----- schema.synthesis.missing.files -----]
Workspace-relative file paths needed for full context

[----- schema.plan.level -----]
Difficulty of the whole goal

[----- schema.plan.notes -----]
1-3 sentences: the approach and why the goal is sliced this way

[----- schema.plan.risks -----]
Challenges to the plan

[----- schema.plan.tasks -----]
The tasks in run order; [] only when the goal is too big for one plan

[----- schema.plan.risk.description -----]
Up to 2 sentences

[----- schema.plan.task.id -----]
t1, t2, ...; revisions keep ids

[----- schema.plan.task.title -----]
Short label for the plan view, at most 6 words

[----- schema.plan.task.prompt -----]
The step's design; rule 5 says what it carries; no code

[----- schema.plan.task.files -----]
Workspace-relative POSIX paths from the symbol outline that the task will likely edit, plus new files it creates; an estimate, not a promise

[----- schema.plan.task.needs -----]
Ids of earlier tasks whose changes this task builds on, including files it reads that they change

[----- schema.plan.task.level -----]
Difficulty of this task

[----- schema.plan.task.creates -----]
The paths in 'files' that do not exist yet: files this task creates; empty when the task only changes existing files

[----- schema.plan.task.check -----]
One sentence: what the developer tries once this task is applied to see that it works (what to run, open or click, and what to expect); no code

[----- schema.arch.steps -----]
The subsystem's behavioral steps (usually 4 to 12, at most 15), in execution order where there is one

[----- schema.arch.edges -----]
Control flow between steps: which step runs after which

[----- schema.arch.portals -----]
Where the flow leaves this subsystem for another one or enters from it; empty when it does neither

[----- schema.arch.step.id -----]
Stable id of the form step:slug; when updating an existing flow, keep the ids of the steps that remain

[----- schema.arch.step.title -----]
Short title for the step card

[----- schema.arch.step.summary -----]
One line: the step's behavioral contract, what it does and guarantees

[----- schema.arch.step.kind -----]
What the step is: a plain step; a decision that branches; a boundary to the outside (I/O, network, another process); or an error handler, only for a step whose job is handling a failure (recover, retry, report, fall back) and that the flow reaches on an error branch. A step that only has a try/catch or validates its input is a plain step

[----- schema.arch.step.anchors -----]
The code that implements the step, each a file and a symbol from the outline

[----- schema.arch.step.invariant -----]
A rule the step must never break, when the code makes one clear; otherwise null

[----- schema.arch.step.flow -----]
Title of the flow the step belongs to, when the subsystem is mapped as several flows; otherwise null

[----- schema.arch.step.roomhint -----]
A few words on the logic this step hides, when it hides much more than one step can show (a state machine, a long algorithm, a cluster of helpers) and deserves a map of its own; otherwise null. At most 3 steps have one

[----- schema.arch.mainflow -----]
Title of the main flow (the one the subsystem's central entry point starts), when the subsystem is mapped as several flows; otherwise null

[----- schema.arch.anchor.file -----]
Workspace-relative POSIX path exactly as the outline shows it

[----- schema.arch.anchor.symbol -----]
Type.Member path of a symbol the outline shows in that file; empty to anchor to the whole file

[----- schema.arch.edge.source -----]
Id of the step the flow comes from

[----- schema.arch.edge.target -----]
Id of the step the flow goes to

[----- schema.arch.edge.condition -----]
The trigger or condition of this branch, when it is not unconditional; otherwise null

[----- schema.arch.edge.error -----]
True when this edge is taken only on failure

[----- schema.arch.edge.parallel -----]
True only when the source step does not wait for the target: a fire-and-forget task (_ = Task.Run(...)), an event or signal subscription (+=, Connect), a Task.WhenAll fan-out, a queue, a timer or a background worker. An awaited or direct call is false, even when it is async

[----- schema.arch.portal.subsystem -----]
Id of the other subsystem (sub:...), as the neighbor list names it

[----- schema.arch.portal.step -----]
Id of the step in the other subsystem, when known; otherwise null

[----- schema.arch.portal.label -----]
Short label of the form Target ▸ Contract

[----- schema.arch.portal.incoming -----]
True when the flow enters this subsystem from the other one; false when it leaves

[----- schema.arch.portal.fromstep -----]
Id of this subsystem's step the flow leaves from (or, when incoming, enters at); null when no one step does

[----- schema.arch.refine.groups -----]
The subsystem groups: each with at least two members, no subsystem in two groups

[----- schema.arch.refine.renames -----]
Clearer titles or summaries for single subsystems; empty when the current ones are fine

[----- schema.arch.refine.group.title -----]
Short name of the group, two or three words

[----- schema.arch.refine.group.summary -----]
One line: the group's shared responsibility

[----- schema.arch.refine.group.members -----]
Ids of the member subsystems (sub:...), exactly as listed

[----- schema.arch.refine.rename.id -----]
Id of the subsystem (sub:...), exactly as listed

[----- schema.arch.refine.rename.title -----]
New short title for the subsystem card; null to keep the current one

[----- schema.arch.refine.rename.summary -----]
New one-line responsibility summary; null to keep the current one

[----- schema.benchmark.criteria -----]
One verdict entry per rubric criterion id from the prompt

[----- schema.benchmark.drift.flags -----]
Short snake_case drift tags observed (e.g. missed_edge_case, over_engineered, breaking_rename); empty when none

[----- schema.benchmark.summary -----]
One to two sentence overall technical verdict on the candidate answer

[----- schema.benchmark.criterion.id -----]
Exact criterion id copied from the rubric list

[----- schema.benchmark.criterion.verdict -----]
Pass when fully satisfied and quoted, Partial when a real part is missing or wrong, Fail when missed, wrong or unclear

[----- schema.benchmark.criterion.reason -----]
One concise sentence; for Pass, include the answer's own snippet in backticks
