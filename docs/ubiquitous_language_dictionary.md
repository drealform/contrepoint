# Ubiquitous Language Dictionary

The shared vocabulary of Contrepoint: what each domain word means, which code element carries it, and which
synonyms to avoid. When a word in this file and a name in code disagree, the **Canonical term** column is the target
and the code name is listed as-is (see [§11 Naming debt](#11-naming-debt)).

**Classification legend.** *Aggregate*: consistency boundary, saved as a unit. *Entity*: has identity inside an
aggregate. *Value object*: immutable, compared by value. *Domain service*: stateless rule or algorithm.
*Application service*: orchestrates a use case. *Port / Adapter*: boundary to the outside (editor, LLM, storage).
*DTO*: LLM or wire schema. *Projection*: UI view of domain state.

---

## 0. Context map

| Bounded context | Projects | Owns |
| :--- | :--- | :--- |
| **Planning** (goal → tasks) | `Core/History` (records), `Core/Plans` and `Core.Orchestration/Plans` (rules), `Presentation/Services` (runner) | Plan, Planned Task, Plan State |
| **Task run** (prompt → change set) | `Core.Orchestration`, `Core/Models` | Pipeline, Phases, Change Set, Change, Alternative, Challenge |
| **LLM & prompt cache** | `Core.Llm`, `Core/Llm` | Agent Profile, Ledger, Run Segment, Phase Tail, provider transports |
| **Staging** (review and apply) | `Presentation.Staging`, `Presentation.Common` | Staging Session, Workflow Engine, Arming, Settlement, graph projections |
| **Editor peripheral** ("Hands") | `Core/Ipc`, `WonderBuild.Hands.Host` (.NET: the in-app editor host and its C# core), `WonderBuild.Hands.Plugin` (.NET plugin side, for Visual Studio), thin plugins: `WonderBuild.Hands` (TS, VS Code), `WonderBuild.Hands.VisualStudio`, `contrepoint.nvim` (Lua) | Locate, Arm/Disarm, Apply, Snapshot baseline, Diagnostics, Editor Protocol |
| **History** | `Core/History`, `Persistence.LiteDb` | Session, Task Record, Graph Snapshot, Context Snapshot, Blobs |
| **Distribution** | `Hands.Plugin/Brain`, `WonderBuild.Hands/src/launcher` (TS), `contrepoint.nvim` (`install.lua`), `Presentation/Licensing` | App Install, Release Manifest, Stale App Check, License |
| **Shells** | `Brain.Wpf`, `Brain.Godot` | Views only, bound to Presentation view models |

**Brain** is the desktop app (WPF or Godot shell plus everything above it). **Hands** is the editor side: it reads the
workspace and edits files for the Brain. Since 1.0.3 it runs inside the app, one editor host for every editor, and each
editor (VS Code, Visual Studio, Neovim) has a thin plugin that talks the Editor Protocol to it
([§7a](#7a-editor-protocol-thin-plugins)).

Names: in code and developer docs the app is the Brain and the editor side is Hands; users see "Contrepoint" (the app),
"the Contrepoint extension" (VS Code, Visual Studio) and "contrepoint.nvim" or "the plugin" (Neovim). User-facing text
uses only the user names.

---

## 1. Core glossary (read this first)

| Canonical term | Meaning | Code element(s) | Avoid / also seen as |
| :--- | :--- | :--- | :--- |
| **Session** | A conversation in one workspace; owns its task runs and plans. | `SessionRecord` | "conversation" (`ConversationJournalCoordinator`) |
| **Prompt Mode** | What a submitted prompt asks for: **Plan · Task · Bug · Ask**. Task and Bug are *task-like* (`PromptTypes.IsTaskLike`): they run the task pipeline and produce a change set. | `PromptType` | "Architecture" (legacy value, read as Ask); a Bug record without `TaskRecord.RanTaskPipeline` is a legacy Bug consultation, read as Ask (`RecordedPromptType`) |
| **Plan** | A goal broken into 1–8 contained tasks, edited and approved by the user, then run task by task. | `PlanRecord` | Never use for Phase 1 output (that is a *change set*) |
| **Planned Task** | One step of a plan: planned prompt, needs, expected files, status. | `PlannedTask` | "plan task" |
| **Task Run** (Task) | One execution of a prompt of any mode, recorded in history. | `TaskRecord`, `TaskId`, `TaskTabViewModel` | — |
| **Change Set** | Phase 1's design for one task run: challenges, alternatives and the changes to make. | `ChangeSet` (domain), `TaskOutlineSchema` (DTO), `SovereignFlowResponse` (assembled) | "plan", "task plan", "mutation plan" |
| **Change** (Mutation) | One atomic edit at one anchor in one file, or one Manual Change. | `MutationTarget` (planned), `CodeMutation` (with code), `MutationVertex` (staged) | "target", "change item" |
| **Change Action** | What a change does, which also fixes what its anchor means. | `MutationAction` | legacy `Replace`/`Delete` + `IsFullSymbol` |
| **Manual Change** | A change the user makes by hand outside the editor extension's reach (a scene in the Godot editor, a tool to install, a key to create), planned and ordered with the others. It is marked done or rejected, never armed or applied. Not *manual apply*, which is Arm & Locate and paste. | `MutationAction.Manual`, `MutationActions.IsManual` | "instruction", "manual apply" |
| **Manual Step** | One numbered line of a Manual Change: what the user reads in place of code. | `ManualSteps`, `ManualStepsViewModel` (shown on the change) | "step" alone (a step of an Architecture flow) |
| **Resume Step** | The Manual Step the user marked to continue from; one per Manual Change. | `MutationOverlay.ResumeStep` | "bookmark" (marks a whole change) |
| **Change Lane** | What changes are grouped under: the file they edit, or Manual. It stands where its first change falls in the apply order; there is one Manual lane. | `ChangeLane` | "file group" for Manual |
| **Anchor** | Verbatim text that locates a change in its file. | `SearchAnchor`, `Anchor`, `anchor` | — |
| **Needs** | A change's or planned task's prerequisites. | `DependsOn` | — |
| **Challenge** | A risk, edge case or question surfaced by the model. | `PlanChallenge` (change set), `PlanRootChallenge` (plan) | "risk" (JSON key), "Proactive Defense" (UI) |
| **Alternative** | A competing design inside a change set, with its own changes. | `PlanAlternative`, `AlternativeVertex` | "branch" |
| **Staging** | Reviewing a change set and applying its changes to the editor one by one. | `TaskStagingSession`, `StagingAreaCoordinatorViewModel` | "Visual Staging Area" (UI) |
| **Arm / Disarm** | Arm: the change's code is on the clipboard, the editor shows its target and watches for the paste. Disarm: release it. | `ArmAsync`, `armSessionToken`, `MutationStateMachine.arm` | "activate", "locate & copy" |
| **Direct Apply** | Hands writes the change itself, without a paste. | `DirectApplyAsync`, `editor/applyMutation` | — |
| **Reject** | The user drops a change (the UI's word: Reject / Unreject, Reject task). | `ToggleReject`, `IsRejected`; engine `DiscardAsync` → `MutationLifecycleState.Discarded`; saved as `MutationState.Skipped` | Discard, Skip |
| **Mark Done** | The user counts a change as applied without the tool checking the file; history keeps it ("Marked done") and the journal leaves its code out. | `MarkDoneAsync`, `IsManuallyOverridden`, `MutationOverlay.IsMarkedDone`, `MutationHints.MarkDone` | "manual override" |
| **Bookmark** | The one change the user marked to come back to: one per plan while a plan is shown, otherwise one per task. | `ToggleBookmark`, `MutationVertex.IsBookmarked`, `PlanRecord.BookmarkedChange`, `TaskGraphSnapshot.BookmarkedChange` | "favourite", "pin" |
| **Settled** | Every change of a staged task run is Applied (Mark Done counts) or Discarded. | `TaskSettlement` | "completed", "plan settled" |
| **Linear Manuscript** | A linear reading view of the staging graph. | `LinearManuscriptCoordinator` | "Linear Codex", "folio" |
| **Inspection Focus** | A modal that walks the changes one by one (Space to apply). | `InspectionFocusModalViewModel` | "Spotlight", "Dagaz" |
| **Correction Pass** | Compares editor diagnostics before and after apply, and offers one "fix errors" follow-up. | `CorrectionPassService` | — |
| **Push back / Revise** | Push back adds a challenge to the revision note; Revise reruns the staged task's prompt with that note, producing a new change set. | `ChangeSetRevisionNote`, `ChangeSetRevisionService` | "Spar" (`SparCommand`) |
| **Quick Ask** | A side question in a non-modal window, with picked context; nothing is saved and staging is untouched. | `QuickAskViewModel`, `QuickAskContextBuilder` | — |
| **Model Choice** | The model + reasoning effort picked for one prompt, without changing the active profile. | `IModelChoice`, `ModelChoiceViewModel` | — |
| **Agent Profile** | A named model configuration (provider, model, key, fallback, per-phase overrides: `DiscoveryProfileName`/`DiscoveryReasoningEffort` for Phase 0, `SynthesisProfileName`/`SynthesisReasoningEffort` for Phase 2, saved in settings as `Hydration*`/`CodeGeneration*`). | `ModelProviderConfig` | "profile" (also the Brain's `--profile-root`) |
| **Quick add** | One ordinary agent profile made from a provider and its API key: the provider's endpoint, its quick model and the matching request preset, all editable afterwards. Shown at start while no profile exists. Whether one model covers the work depends on the model, the tasks and how they are cut; a stronger planning model can be mixed in. | `QuickAddModels`, `QuickAddModel`, `QuickAddModelViewModel`, `FirstStartQuickAdd` | — |
| **Plan Thinking** | The reasoning level of Plan mode's drafting call alone, set on the profile; the prompt bar's level applies when empty. | `ModelProviderConfig.PlanReasoningEffort`, `PhaseProfileResolver.ResolvePlanReasoningEffort` | — |

---

## 2. Planning context (goal → tasks)

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Plan** | Aggregate root | `PlanRecord` (`Core/History/PlanHistoryModels.cs`) | Goal, approach, challenge level, root challenges, default profile and reasoning level, large-outline confirmation, ordered planned tasks. Saved on creation and after every task change, so it can be resumed. |
| **Planned Task** | Entity | `PlannedTask` | Planned prompt (editable; the prompt *as sent* lives on the `TaskRecord`), profile/reasoning overrides, `DependsOn` (needs), parallel hint, expected/actual/new files, status, `TaskRecordId`, `DraftId` (t1, t2…), `IsPinned` ("Keep as is"), `HoldsForErrors`, `IsCraftCandidate` (Plan Craft radar `[Craft]`), `UseCraftStub` (Craftsman's Stub). |
| **Plan State** | Value object (enum) | `PlanState` | `Draft` (editable, never runs) → `Approved` (runs) → `Corrected` (replaced by a revision; read-only). A draft can instead become `Discarded` (kept in history; read-only). |
| **Planned Task Status** | Value object (enum) | `PlanTaskStatus` | `Pending`, `Generating`, `Staged`, `Applied`, `Rejected`, `Failed`, `Cancelled` (stopped), `Paused` (a task it needs was rejected), `Dropped` (a paused task the user dropped). Phase 2 of the plan feature adds `Stale`/`Completed` (not built). |
| **Plan Root Challenge** | Value object | `PlanRootChallenge` | A challenge on the plan root. `PassToTasks` appends it to every task's prompt at run time (`PlanTaskPrompt.Compose`); `Alternative` challenges never pass. |
| **Plan Draft** | DTO | `PlanDraftSchema`, `PlanDraftTask`, `PlanChallengeItem` (tool `submit_task_plan`) | The planning call's answer. Validated by `PlanDraftValidator` (≤ 8 tasks, ≤ 5 files per task), mapped by `PlanDraftMapper`. |
| **Planning Call** | Application service | `PlanDraftingPhase` | One LLM call on the lean outline; *not* part of the 0/1/2 task pipeline. Its run is a `TaskRecord` with mode Plan (`PlanRecord.PlanningTaskId`). |
| **Revision** (Re-plan) | Domain service | `PlanRevision`, `PlanRevisionRun` (`Core.Orchestration/Plans`) | Re-plans with a note or an accepted Alternative challenge. Pinned and already-run tasks are restored in code. The new plan links back via `RevisedFromPlanId`; the old one becomes `Corrected`. |
| **Plan Run Rules** | Domain service | `PlanRunState` (`Core/Plans`) | Invariants: open, resumable, busy, may start next task, can continue / cancel / revise. |
| **Plan Runner** | Application service | `PlanCoordinator` | Runs the active approved plan one task at a time: start → wait for settlement → error check → record → next. Handles pause, retry, cancel and resume. |
| **Planned Task actions** | Commands | `PlanCoordinator.RejectTaskAsync`, `ReopenTaskAsync`, `RetryTaskAsync`, `ResolvePausedAsync`, `ReviseStagedRunAsync` | **Reject task** (asks first) discards a staged task's open changes and settles it. **Reopen** stages a rejected task again with its changes back and its paused dependents pending. **Retry** reruns a failed, cancelled or dropped task. **Resolve paused**: regenerate or drop. |
| **Revision Note** | Rule | `RevisionNotes.AddChallenge` | Shared by re-plan notes and change-set revision notes: a pushed-back challenge is appended once, never replacing the text. |
| **Error Hold** | Policy | `PlannedTask.HoldsForErrors`, `IPlanErrorCheck` | Applied changes left new diagnostics, so the plan waits before its next task until a clean fix or Continue. |
| **Plan Draft Store** | Application service | `PlanDrafts` | Creates drafts and revisions from planning answers, saves edits. |

---

## 3. Task-run context (prompt → change set)

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Change Set** | Aggregate (read model) | `ChangeSet` (`Core/Models/PlanDomainModels.cs`) | Challenge level, architectural notes, incomplete-context flag, challenges, alternatives, direct changes, hydrated files. Snapshotted into `TaskGraphSnapshot.ChangeSet` (saved under the JSON key `Plan`). |
| **Change** (planned) | Entity | `MutationTarget` | Id, file, description, symbol, action, anchor, level, kind, execution order, `DependsOn`, `Provides`, `Consumes`. |
| **Change Kind** | Value object (enum) | `MutationKind`, `MutationExpandThreshold` | Ranked role of a change (`Boilerplate` 1 to `CoreLogic` 8); drives card badges and `DefaultMutationExpandThreshold` auto-expand. |
| **Change** (synthesized) | DTO | `CodeMutation` (`Orchestration/Schemas/SynthesisSchemas.cs`) | A change with its replacement code, as assembled at the end of the pipeline. |
| **Scoped Change Id** | Value object | `ScopedMutationId` | `ScopeId` (`"direct"` or the alternative id) + `MutationId`; serialised `scope:id`. Case-insensitive. Keeps ids unique across alternatives. |
| **Change Action** | Value object (enum) | `MutationAction` | `InsertBefore`, `ReplaceBlock`, `DeleteBlock`, `ReplaceSymbol`, `DeleteSymbol`, `CreateFile`, `ReplaceFile`, `DeleteFile`, `Manual`. Only a Delete may remove code, and a Manual Change never goes to the editor (`EnsureDispatchable`). File-scope code names the file as its symbol. |
| **Challenge** | Value object | `PlanChallenge` | Category, description, severity (`ChallengeSeverity`: Minor/Major/Critical). |
| **Alternative** | Entity | `PlanAlternative` | Id, title, rationale, recommended flag, its own changes. Synthesized on demand. |
| **Challenge Level** | Value object | `ChallengeLevel` (DTO enum), `PlanLevel`; `string` on domain records | `Trivial`, `Low`, `Moderate`, `High`, `Complex`. Drives profile hints and the Direct Apply limit. |
| **Apply Order** | Domain service | `MutationDagOrderResolver` | Kahn topological sort over needs, with file-locality tie-breaks. |
| **Change Set Mapper** | Anti-corruption mapper | `ChangeSetMapper` | `TaskOutlineSchema`/`ChallengeItem`/`AlternativeOption`/`TargetChangeItem` (DTO) ↔ `ChangeSet`/`PlanChallenge`/`PlanAlternative`/`MutationTarget` (domain). |
| **Task Runner** | Application service | `TaskRunner` (`TaskRequest` → `TaskOutcome`) | Stateless wrapper running one task through the engine; does not stage. |
| **Task Run Status** | Value object (enum) | `TaskRunStatus` | `Running`, `Completed`, `Cancelled`, `Failed`, `Interrupted`. |
| **Run Settings** | Value object | `RunSettings` | Settings frozen for one run (profiles, active profile, synthesis mode, outline narrowing). Never persisted (holds keys). |

---

## 4. Pipeline (a Task-mode run)

`PromptExecutionEngine.ExecuteStreamAsync` routes by mode: **Task/Bug** → `SovereignPipelineOrchestrator` (a Bug run adds
the `bug.*` prompts after the matching Task prompts, `TaskPromptSet`); **Plan** → `PlanDraftingPhase`; **Ask** →
free-text consultation.

A **Stage** is a step of the orchestrator (`IPipelineStage`). A **Phase** is the numbered LLM call a stage makes,
used to attribute calls and prompt compositions (`PipelinePhases`).

| Stage (`Pipelines/Stages`) | Phase id | Worker(s) (`Pipelines/Phases`) | Output |
| :--- | :--- | :--- | :--- |
| **Discovery** `DiscoveryStage` | Phase 0 | `WorkspaceDiscoveryPhase` (LLM, tool `request_workspace_files`), then `WorkspaceHydrationPhase` (read files) and `ReferenceExcerptPhase` (LSP usages) | `DiscoveryResult` → Run Segment R0 |
| **Planning** `PlanningStage` | Phase 1 | `TaskPlanningPhase` (tool `submit_change_set`); on missing files a **Rebound** (`RunContextExpander`) and a terminal **Pass 2** | `Phase1Result` (`TaskOutlineSchema`) |
| **Synthesis** `SynthesisStage` | Phase 2 | `MutationSynthesisPhase` → `ParallelMutationSynthesisStrategy` (one call per change, via `SingleMutationGenerator`) or `BatchMutationSynthesisStrategy` | `SynthesisOutcome` (code per change) |
| **Completion** `CompletionStage` | — | `ChangeSetAssemblyService` (anchor overrides, `ChangeSetSoftValidator` warnings, apply order) | `SovereignFlowResponse` |

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Pipeline Run** | Mutable run state | `PipelineRun` | Ledger, run segment, prompt, scope, settings, hydrated files, symbol map, Phase 1 result, synthesis outcome. |
| **Hydration** | Process | `WorkspaceHydrationPhase` | Reading file contents into the run context. Not Phase 0: the agent profile's `Discovery*` fields configure Phase 0 (saved in settings as `Hydration*`). |
| **Rebound** | Process | `RunContextExpander`, `RunSegment.R1_ReboundContext` | Loading files the model asked for mid-run, then re-composing R1. |
| **Missing-file Resolution** | Domain service | `MissingFileResolutionService` | Maps model-requested paths to real ones: exact/suffix, unique name, declared symbol, fuzzy ≥ 0.80. |
| **Failover** | Policy | `StageFailoverExecutor` | Retries, then switches to the profile's `FallbackProfileName`. |
| **Synthesis Mode** | Setting (enum) | `MutationSynthesisMode` | `Parallel` or `Batch`. |
| **Outline** (AST) | Value object | `WorkspaceSymbolMapPayload`, `AstDetailLevel` (`LeanPlus`, `Extended`, `Discovery`) | Symbol outline of the workspace: *lean* for Phase 0 and planning, *targeted extended* for Phase 1. **Large-outline confirmation** asks before a too-large outline is sent. |
| **Model Output** | Value object | `TaskModelOutput`, `ModelOutputEntry`, `ToolAdjustment` | What the model produced per phase, and what the tool changed (`Meaning` or `Format`). |

---

## 5. LLM and prompt-cache context

A prompt is laid out as stable-to-volatile segments so provider prompt caching hits on the shared prefix:

`T0` tools → `L0` system instruction → `L1` workspace knowledge → `H0` conversation journal → `R0` base run context →
`R1` rebound context → `T1` phase tail.

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Session Ledger** | Value object | `LedgerSnapshot` | L0 + L1. `SessionPrefixHash` = SHA-256 of L1. |
| **Run Segment** | Value object | `RunSegment` | `R0_BaseContext`, `R1_ReboundContext`, `H0_ConversationJournal`. |
| **Phase Tail** | Value object | `PhaseTail` | User prompt, target scope, output spec/directive, attachments. |
| **Composed Prompt** | Value object | `PromptLayoutComposer.Compose` → `ComposedPrompt`, `PromptCompositionRecord` | The laid-out request, its prefix proof and cache verdict. |
| **Prompt Cache Ledger** | Domain state | `PromptCacheLedger` (`IPrefixHashTracker`) | Thread-safe holder of the committed prefix hash and the active ledger/run segment. |
| **Context Source** | Port | `IContextSource` → `WorkspaceKnowledgeSource` (L1 from `CONTREPOINT.md`, `agents.md`, `project.md`) | A snapshot of content with hash and token estimate. |
| **Core Knowledge Files** | Value object | `WorkspaceKnowledge` (`Hands.Host/Workspace`); `WorkspaceExclusionRecord.CoreKnowledgeFiles` | The workspace's own rules for the model, sent in L1: `CONTREPOINT.md`, `AGENTS.md` and `PROJECT.md` at the workspace root, matched whatever their case, plus the files listed in Settings › Workspace (kept per workspace) or under `wb.knowledgeFiles` in the workspace's `package.json`. |
| **Harness Fallback** | Rule | `WorkspaceKnowledge.Harness`, `HarnessKnowledgeNotice` | With none of those files, the first agent-harness file at the root (`CLAUDE.md`, `GEMINI.md`) stands in, and a notice offers **Create CONTREPOINT.md** to tune the rules. Once `CONTREPOINT.md` exists the harness file is no longer read. |
| **Repository Knowledge** (opt-in) | Rule | `RepositoryContext`, `WorkspaceChoices`, `WorkspaceChoiceStore` | A workspace folder inside a larger git repository is warned once that the app sees only the folder. On opt-in, the repository root's knowledge files (same rule, labelled by their path from the folder, e.g. `../../agents.md`) join L1; nothing else outside the folder is read. A plugin that offers `openFolder` also gets **Open repository root**. The choice is kept per workspace in the app's workspace record; **Reset Repository Choice** (Settings → Workspace) withdraws it. |
| **Workspace Symbol Source** | Domain service | `WorkspaceSymbolContextSource` | Builds the Phase 0 lean and Phase 1 targeted outlines; owns the large-outline threshold. |
| **Conversation Journal** | Value object | `ConversationJournalCoordinator` → `H0` | Text summary of the session's last task runs; a plan counts as one slot. **Compact Journal** replaces older runs with a model-written summary (`JournalCompaction`, `JournalCompactor`). |
| **Prompt Cache Key** | Value | `LlmRequest.CachedContentName` (the session prefix hash) | Sent to OpenAI as `prompt_cache_key` and carried in `PromptCacheScope` (`OpenAiPromptCachePolicy`). |
| **Discovery Outline Cache** (Cache A) | Domain service | `DiscoveryOutlineChunker`, `DiscoveryOutlineCacheTracker`, `OutlineOrder` | Profile setting `CacheDiscoveryOutline`: the Phase 0 outline sent as chunks, each its own message, with entries changed since the last Phase 0 moved last, so the next task hits up to the first changed chunk; logs `[P0 CACHE]`. |
| **Run Context Cache** (Cache B) | Value | `RunSegment.CacheParts` | Profile setting `CacheRunContext`: the run context as append-only parts that Phase 1 and Phase 2 send unchanged, and Phase 2 keeps the whole outline. On a proxy-chat profile it means Phase 2 continues the Phase 1 chat instead. |
| **Cache Markers** | Domain service | `PromptCacheMarkers.Choose` | The at most 4 messages a request marks for the cache: `cache_control` on Claude (`ClaudeClient`), `prompt_cache_breakpoint` on OpenAI's own API (`OpenAiPromptCachePolicy`, when `LlmServiceFactory.UsesOpenAiCacheBreakpoints`). |
| **Prompt Cache Shape** | Domain service | `PromptCacheShape` | Why Phase 2 cannot reuse Phase 1's cache (another profile, tools or thinking level): the `[P2 CACHE]` log line and the note in the profile settings. |
| **Request Preset** | Value object | `ProfileRequestPresets`, `RequestPreset`, `StructuredOutputMode` | A named set of profile request flags (structured output, kept proxy chats, the two cache settings). Read from the flags, never saved; *Custom* when none matches. |
| **LLM Client** | Port / Adapter | `ILlmClient` → `GeminiClient`, `ClaudeClient` (provider `anthropic`), `ExtensionAiChatClientAdapter`; `LlmServiceFactory` | Provider-neutral generate/stream with usage, including cache reads and writes. |
| **Provider Usage Limits** | Value object | `ProviderUsageLimits`, `ProviderUsageWindow`, `ProviderUsageLimitsPolicy` | A provider's usage windows (e.g. 5h, weekly) and how much is used; shown in the context tooltip. |
| **Structured Output** | Value object | `StructuredOutputSpec`, `UnifiedToolRegistry` | Tool name + schema a phase forces the model to call. Tools: `request_workspace_files`, `submit_change_set`, `stage_synthesized_code`, `stage_batch_synthesized_code`, `submit_task_plan`. |
| **Prompt Catalog** | Application service | `IPromptCatalog` → `PromptCatalogService`; `PromptIds`, `PromptDefinitions`, `PromptFileParser` | The user-editable instruction prompts, tool descriptions and schema field descriptions, by id, read from `system/task/plan/ask/schema.md` (see [prompt-catalog.md](prompt-catalog.md)). |

---

## 6. Change lifecycle (staging ↔ editor)

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Change Lifecycle State** (domain) | Value object (enum) | `MutationLifecycleState` | `Pending` → `Ready` (code + verified anchor) → `Armed` → `Applied`; or `Discarded`; or `Conflict`. |
| **Change State** (wire / UI / history) | Value object (enum, TS-generated, persisted) | `MutationState` | `Pending`, `Active`, `Copied`, `Applied`, `Skipped`, `Conflict`, `Error`. Mapped to the lifecycle by `MutationStateMapper`. The split is deliberate: the lifecycle is the engine's model, this enum is what views, history and Hands see. `Active`/`Copied` both mean Armed; `Error` (synthesis failed) is not a lifecycle state and survives the round trip through the `fallbackState` argument. |
| **Change Item** | Entity | `MutationItemState` | The engine's view of one change: id, file, action, anchor, code, needs, lifecycle state, arm token, manual-override and blocked-by-discarded flags. |
| **Workflow Engine** | Domain service (state machine) | `MutationWorkflowEngine` (`IMutationWorkflowEngine`) | Arm, direct apply, disarm, mark done, discard, locate again; reacts to Hands status and disarm events. One per staging session. |
| **Arm Session Token** | Value object | `armSessionToken`, `CurrentArmSessionToken` | Identifies one arming of one change, so late events from an older arming are ignored. |
| **Prerequisite Lock** | Policy | `StagingGraphEvaluator.RefreshPrerequisiteLocks` | A change cannot be armed while a file creation it needs, directly or through other needs, is unapplied (`PrerequisiteChain`). Only declared needs count, not list order or a shared file. A discarded prerequisite blocks but does not settle its dependents. |
| **Next to Apply** | Policy | `ApplyCursor`, `TaskStagingSession.ApplyCursorAfter`, `MutationVertex.IsNextToApply` | The first open change (pending, armed or in conflict; not rejected) after the one armed or applied last, wrapping around; never the armed one. Inspection Focus starts on it (`Ctrl+Space`, when nothing is armed) and moves on with it, Arm next (`Ctrl+Shift+Space`, the root card, the HUD) arms it and the graph marks it Next. |
| **Settlement** | Domain service | `TaskSettlement` → `TaskSettlementResult` | `NotSettled`, `Applied` (all final, at least one applied), `Rejected` (all discarded). |
| **Direct Apply Limit** | Policy | `DirectApplyGate` | Complex never; Moderate at most 5 per 30 minutes. |
| **Conflict / Drift** | Rule | `assertNoDrift`, `assertFileUnchanged` (Hands) | The target differs from the change baseline after normalizing the BOM and line endings. Whitespace within the target counts as text. |
| **Change Baseline** | Value object (persisted) | `FileBaseline`, `ChangeSet.FileBaselines`, `FileBaselineStore`, `baselineText` / `nextBaselineText` (wire) | The text of a target file a change was generated from (the run's first read; a retry's own read for that one change). Sent on locate/apply so Hands refuses when the lines the change replaces were edited since; replaced by the copy Hands returns after an apply, dropped once every change in the file is applied. A plan task's baselines also follow the changes of the tasks it needs. |
| **Applied Edit** | Value object | `AppliedEdit`, `FileBaselineStore.AppliedEdits` / `Follow`, `PredecessorBaselines` | One applied change as the file's change baseline sees it: the text before and after. A plan task written on top of the change moves its own baselines with it. |

---

## 7. Editor peripheral context (Hands)

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Editor Peripheral** | Port | `IEditorPeripheral` | Active editor, workspace info, batch file reads, symbol map, knowledge, reference excerpts, locate/apply/disarm/replace-selection; events for status, disarm, focus/close/dock. |
| **Diagnostics Source** | Port | `IDiagnosticsSource`, `DiagnosticsDelta.NewErrors` | Editor diagnostics; only the correction pass depends on it. |
| **Problems List** | Port | `IWorkspaceProblemsSource`, `ProblemsSummaryPayload`, `WorkspaceProblem` | The editor's whole Problems list (language servers and build-task problem matchers): counts pushed on change (`workspace/problemsChanged`), entries on request (`workspace/getProblems`). Feeds the **Errors Pill** (`ProblemsPillViewModel`), which appends them below the prompt (Ctrl+Shift+E). |
| **Language Index** | Value object | `LanguageIndexStatusPayload`, `IWorkspaceProblemsSource.LanguageIndex` | Whether the editor's language server loaded every project: one file per C# project is probed (a type it declares must be found by the workspace symbol search). Projects not loaded have no usages in reference lookups; pushed as `workspace/languageIndexChanged`, shown beside the errors pill and noted in the usage excerpts. |
| **Usage Gap** | Value object | `UsageGap`, `UsageGapPolicy`, `PromptPipelineCoordinator.ResolveUsageGapAsync` | Usages a task asked for (Phase 0 `usage_symbols`, the symbols the prompt names) that the editor could not look up: projects it has not loaded, or a failed lookup. Usages asked for are required: discovery stops and asks "Usages Unavailable" (Retry, Run without usages, Cancel; an unattended run cancels). Not a gap: nothing asked, a symbol not found in a complete index, an editor without `workspace/findReferenceExcerpts`, symbols the editor could not look up within its 8 s deadline or because its index is out of date (`notCheckedSymbols`: the prompt says their usages may be missing, no question). |
| **Usages Off** | State | `ReferenceExcerpts.TurnedOffBy`, `ReferenceExcerptsPayload.UsagesOff`, `IWorkspaceProblemsSource.UsagesOff` | Usage lookups stopped for this editor connection because they kept running out of time: a second request that ran the whole 8 s, two minutes or more after the first with none in time between (not in the first minute of a connection, nor while projects are not loaded). Tasks no longer wait; the prompt says the usages were not looked up, and a note beside the problems pill says "Usages off: too slow". On again when the editor reconnects. |
| **Hands Bridge** | Adapter | `HandsBridgeClient` over `NamedPipeBridgeClient` | Typed JSON-RPC 2.0 adapter over the named pipe `WonderBuildBridge`. |
| **Pipe Server / Router** | Adapter | `HandsPipeServer`, `CommandRouter` | Hands side of the pipe, inside the app: each editor session's Hands pipe. Methods are `workspace/*`, `editor/*`, `window/*`. |
| **Brain Scope** | Value object (TS) | `BrainScope` | Per-window pipe name and profile root (automation isolation). |
| **Editor Host** | Port | `IEditorHost` (`WonderBuild.Hands.Plugin/Editor`) | What Hands needs from an editor: its workspace, documents, live text, edits and highlights. In the app it is a `RemoteEditorHost` (§7a); the pipe (`HandsPipeServer`), the Hands methods (`HandsCommands`, `CommandRouter`) and the core sit on top of it. |
| **Visual Studio Plugin** | Adapter | `HandsPackage`, `VsEditorHost`, `HandsOptions` (`WonderBuild.Hands.VisualStudio`) over `EditorPluginConnection`, `EditorPluginClient` (`WonderBuild.Hands.Plugin`) | The thin plugin for Visual Studio 2022 17.14+: answers the editor protocol from the solution's folder (or the open folder), the running document table and the text buffers. Leaves the app when the solution closes. Menu **Tools › Contrepoint**; settings under **Tools › Options › Contrepoint**, the counterparts of the `wb.*` settings. |
| **Hands Core** | Domain service | `Core/**` (`WonderBuild.Hands.Host`), `CoreLocator` | The locator, edit plan, drift and post-edit checks, indentation and outline, in C#: a port of the TypeScript core, removed in 1.0.3 except the few helpers the VS Code plugin imports (`WonderBuild.Hands/src/core`). The file-kind table `fileKinds.json` stays there as the one source; .NET reads it through `FileKindsJson` (`WonderBuild.Contracts`). |
| **Syntax-only Symbols** | Domain service | `CSharpSymbols` | C# document symbols from Roslyn's syntax tree alone (no project or compilation), shaped as VS Code's C# language server reports them, so outlines and locating match across editors. |
| **Symbol Locator** | Domain service | `SymbolLocator.LocateSymbolRange`, `AnchorMatcher.ResolveTargetRange`, `MarkupLocator.LocateMarkupElement` | Finds the target range: AST/LSP → markup → anchor → brace heuristic (`ResolutionSource`). |
| **Change Tracker** | Domain service | `MutationTracker` | Hands' view of the armed change (idle / armed / edited → Applied); disarms with reason `DocumentClosed`. Any edit of the highlighted place, once saved, is the change; what the user wrote is never judged. |
| **Post-edit Verification** | Rule | `AstVerifier.VerifyPostEditIntegrity`, `IndentationAligner.AlignIndentation` | Delimiter balance and AST integrity after apply; failures revert. |
| **Simulated Hands** | Test double | `SimulatedHandsServer` | A fake pipe server for tests and demos. |
| **Instance Lock** | Infrastructure | `BrainInstanceLockService` | One Brain per profile root (mutex + database lock). |

### 7a. Editor protocol (thin plugins)

A thin plugin (VS Code, Visual Studio and Neovim; JetBrains next) does not run Hands: the app runs a Hands host for it,
and the plugin only answers the [editor protocol](editor-protocol.md). The app's Hands client connects to that in-app host as to any
editor's Hands, so planning, applying and attaching do not change.

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Editor Protocol** | Wire contract | `EditorProtocol` (`Hands.Plugin/Remote`), `docs/editor-protocol.md` | JSON-RPC 2.0, one JSON object per line, between the in-app host and a plugin. Its own version (`EditorProtocol.Version`, 1), apart from the Hands protocol's. The method names are also written in the plugins: change both. |
| **Thin Plugin** | Adapter | `WonderBuild.Hands/src/plugin` (VS Code), `WonderBuild.Hands.VisualStudio`, `contrepoint.nvim` | An editor's part of Contrepoint: answers the editor protocol from the editor's own APIs, reports its events, and finds, installs and starts the app. It holds no Hands logic. |
| **In-app Editor Host** | Application service | `InAppEditorHosts` (`Presentation/Services`) | The Hands host inside the app: serves the editor pipe (`ContrepointEditor`; an isolated profile's Hands pipe name plus `.editor`) and, on Windows, watches the WSL discovery folder. Each plugin that connects becomes an editor session, handed to the attach rules as an editor window's `brain/attach` is. |
| **Editor Session** | Entity | `EditorSession` | One connected plugin: the handshake, a remote editor host, the Hands methods on top of it, and a Hands pipe of its own. Ends when the plugin disconnects: when it said it was leaving (`editor/leaving`), the app is told `window/hostDetaching`, as when an editor window closes; a drop without it reaches the app as a lost connection. |
| **Remote Editor Host** | Adapter | `RemoteEditorHost` (an `IEditorHost`) | Every `IEditorHost` member is one request to the plugin; the plugin's notifications raise the events. A method the plugin lacks (-32601) reads as "not offered" where the contract allows. |
| **Editor Hello** | Value object (wire) | `EditorHello`, `editor/hello` | The handshake answer: protocol, host kind and version, plugin version, workspace, capabilities, `reveal`, `titleMarker`, keys, and the **attach reason** (`startup`: the plugin connected on its own; `command`: the user ran a Contrepoint command), which decides whether the app connects at once or asks first. |
| **Editor Keys** | Value object | `EditorKeys`, `EditorKeysConverter` | What the user presses to paste, save and delete ("p", ":w"), named in the app's hints; read leniently, key by key, so a bad value never fails the hello. |
| **Pipe Token** | Value (wire) | `EditorPipeToken` (`Hands.Plugin/Remote`), `pipeToken` (hello) | Windows: a fresh random token the app writes, once it has claimed the editor pipe, to `Contrepoint\pipe\<pipe>.token` (readable only by the user, SYSTEM and Administrators) and sends in its hello. A plugin answers only a hello that carries it; no file or no token, and it answers nothing and says once to update or restart the app. |
| **Title Marker** | Value | `titleMarker` (hello) | Text the plugin keeps in its terminal or window title (`[Contrepoint:app]`), so the app finds the window to bring forward. |
| **Plugin Project Folder** | Rule (Lua) | `contrepoint.nvim`: `workspace.resolve`, option `root` | The workspace a plugin reports: the `root` setting, else Neovim's folder (the tab's `:tcd`, else `:cd`) or its git root, else the open file's language-server root or project marker. Never the home folder or a drive root (`/mnt/c` included): then the plugin refuses to connect. A `:cd`/`:tcd` to another project reconnects; `:lcd` does not. |
| **WSL Mode** | Policy | `config.is_wsl` (Lua, `$WSL_DISTRO_NAME`, option `wsl`), `WslEditorDiscovery`, `WslEditorEndpoint` | Neovim inside WSL with the app on Windows: the plugin listens on `127.0.0.1` and writes a **discovery file** (port, random token, distro, pid) to `%LOCALAPPDATA%\Contrepoint\wsl`; the app watches that folder, connects and sends the token first (`editor/auth`). The plugin installs and starts the Windows app. |
| **Path Mapping** | Domain service | `EditorPathMapper` → `WslMapper`, `NativeMapper` | The app maps every path field both ways for a WSL session (`/mnt/c/…` ↔ `C:\…`, `/home/…` ↔ `\\wsl.localhost\<distro>\…`); the plugin never translates. |

---

## 8. Staging context (presentation)

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Staging Session** | Aggregate (presentation) | `TaskStagingSession` | One task run's staging state: change set, queue, workflow engine, graph, model output. |
| **Staging Sessions** | Application service | `StagingSessions`, `SelectedSessionTracker`, `SelectedSessionWorkflowEngine` | All staging sessions and the selected one; switching is locked while a change is armed. |
| **Staging Area** | Façade / Projection | `StagingAreaCoordinatorViewModel` (`IStagingAreaCoordinator`) | Graph lifecycle (loading, draft root, build, restore, snapshot); delegates to `StagingActions`, `SynthesisResults`, `AlternativeBranches`, `AskResponsePresenter`. |
| **Change Queue** | Read model | `MutationQueueStore` (`IMutationQueueStore`) | Ordered active queue of changes of the selected alternative. |
| **Staging Graph** | Projection | `StagingGraph` (QuikGraph) built by `StagingGraphBuilder`; `PlanGraphOverlay` for plans | Nodes (`IStagingVertex`) and edges (`StagingEdge`). |
| **Vertices** | Projection | `PlanGoalVertex` (plan root), `PlanTaskVertex` (planned task, nests its change set), `ChangeSetRootVertex` (change-set root, shown as "Task Root"), `ChallengesHubVertex`/`ChallengeVertex`, `AlternativesHubVertex`/`AlternativeVertex`, `FileGroupVertex`, `MutationVertex`, `AskResponseVertex`, `LoadingNodeVertex` | One node type per concept. |
| **Edge Kinds** | Projection | `StagingEdgeKind` on `StagingEdge` (`Kind`) | Structure (parent → child: root → hub, hub → challenge/alternative, parent → file, plan root → task, task → nested change set), File Thread (a file → its changes chained in apply order), Dependency (cross-file change → change, prerequisite → dependent; same-file order is the thread), Plan Need (a task → a task that needs it). |
| **Change Vertex** | Projection | `MutationVertex` | A staged change: state, queue position, locks, code, new-error badge, commands. Projected to domain by `StagingGraphEvaluator.ProjectToDomain`. |
| **Inspection Focus** | Projection | `InspectionFocusModalViewModel` (controller), `InspectionFocusViewModel` (one change's card) | Walks the queue; Locate & Copy, Direct Apply (hold), Skip, Disarm, Mark Done, Discard, Retry. |
| **Arming HUD** | Projection | `ActiveArmingHudViewModel` | Shows the one armed change; offers Arm next when the Arm Chain could not arm the next change. |
| **Arm Chain** | Application service | `ArmChain` | After the armed change is applied (saved, marked done) or rejected, arms the Next to Apply at once with the editor left behind the app (`bringEditorForward: false`), so the app shows it to read first. Runs in Inspection Focus and outside it. Waits at a Manual Change, which it only shows, until that one is done or rejected. Ends on a disarm, a conflict, another task shown, or no change left. |
| **Linear Manuscript** | Projection | `LinearManuscriptCoordinator`, `ManuscriptPlanTask`, `ManuscriptFileGroup`, `ManuscriptAlternativeSection` | Linear reading view of the graph. |
| **Correction Pass** | Application service | `CorrectionPassService`, `CorrectionPromptComposer`, `CorrectionState` | Diagnostics before/after; offers one fix-errors follow-up. |
| **Change Set Revision** | Application service | `ChangeSetRevisionService`, `ChangeSetRevisionPrompt`, `ChangeSetRevisionNote` | Push back on challenges into a note, then rerun the staged task with it (a plan task reruns as itself, any other as a typed Task). |
| **Plan Head Run** | Value object | `PlanHeadRun`, `PlanHeadRuns` | A plan's own tab: its plan and the run the staging area holds under it. |
| **Quick Ask** | Application service | `QuickAskLauncher`, `QuickAskContextBuilder`, `QuickAskSubject`, `QuickAskSource`, `QuickAskExchange`, `QuickAskViewModel` | Opened on nothing, one change, or the change set. Sources: Journal, Outline, Hydrated files, This change, This change set. A thread of exchanges, forgotten on close. |
| **Prompt Pipeline** | Application service | `PromptPipelineCoordinator` | Runs any prompt from the UI; raises the change-set and plan-draft events. |
| **Peripheral Sync** | Application service | `PeripheralSyncCoordinator` | Connection to Hands and its window events. |
| **Interaction Gate** | Policy | `SessionInteractionGate` | Blocks session/task switching while generating, synthesizing or focused. |
| **User Intent** | Value object | `UserIntentAction`, `IntentDefinition`, `UserIntentRouter` | Keyboard shortcuts mapped to commands by context. |

---

## 9. History context

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Session** | Aggregate root | `SessionRecord` | Title, workspace, task count, token totals, context state (committed prefix hash, explicit cache handle). |
| **Task Record** | Aggregate | `TaskRecord` (+ `TaskHeaderRecord` list projection) | One run: prompt as sent, mode, profile/model, status, usage, change summary, graph JSON, LLM calls, scope, `PlanId`. |
| **Task Graph Snapshot** | Value object | `TaskGraphSnapshot`, `MutationOverlay` | Change set + per-change state overlay (incl. rejection and `IsMarkedDone`) + selected alternative + active queue + model output; serialised by `TaskSnapshotSerializer` (schema v2). **Its JSON keys are the C# property names** (`Plan`, `DirectTargets`, `State` values such as `Skipped`): renaming these members or enum values breaks saved history unless the old names are pinned. |
| **Context Snapshot** | Value object | `TaskContextSnapshot` | L0/L1/R0/R1 blob refs, prefix hash, cache verdict, hydrated files. Kept in full only for the last N tasks (`RollingContextPruner`). |
| **Task Log** | Value object | `TaskLogDocument` | Log lines and prompt compositions. |
| **Blob** | Infrastructure | `ContextBlobStore` | Content-addressed, reference-counted storage for context layers. |
| **Workspace Commit** | Entity | `WorkspaceCommitRecord` (`CommittedFile`), `WorkspaceCommitCoordinator`, `IWorkspaceGit` → `GitCliWorkspace`, `CommitMarkerViewModel` | A git commit of everything in the workspace folder, made from the timeline and drawn as a marker after the task it follows; can be reverted with a new commit. |
| **Repositories** | Ports / Adapters | `ISessionRepository`, `IPlanRepository`, `IWorkspaceCommitRepository`, `IWorkspaceExclusionRepository` → `LiteDbSessionRepository`, `EphemeralInMemorySessionRepository` (fallback when the DB is locked) | — |
| **History Service** | Application service | `SessionHistoryService`, `HistoryWriteQueue` (`TaskDirtyFlags`) | Active session/task state; debounced write-behind. |
| **Retention** | Policy | `SessionRetentionPruner` | Deletes old sessions by age or count; never the current one. |

---

## 10. Domain model relations

```mermaid
classDiagram
    direction TB

    class SessionRecord { <<Aggregate Root>> }
    class PlanRecord { <<Aggregate Root>> +Goal +Approach +PlanState State }
    class PlannedTask { <<Entity>> +Prompt +DependsOn +PlanTaskStatus Status +TaskRecordId }
    class PlanRootChallenge { <<Value Object>> +PassToTasks }
    class TaskRecord { <<Aggregate>> +PromptType +TaskRunStatus Status +PlanId }
    class TaskGraphSnapshot { <<Value Object>> }
    class ChangeSet { <<Change Set>> +ChallengeLevel +ArchitecturalNotes }
    class PlanChallenge { <<Value Object>> }
    class PlanAlternative { <<Entity>> }
    class MutationTarget { <<Entity>> +MutationAction Action +SearchAnchor +DependsOn }
    class ScopedMutationId { <<Value Object>> }
    class MutationItemState { <<Entity>> +MutationLifecycleState State }
    class TaskStagingSession { <<Staging Aggregate>> }
    class MutationWorkflowEngine { <<State Machine>> }
    class IEditorPeripheral { <<Port>> }
    class HandsBridgeClient { <<Adapter>> }
    class SovereignPipelineOrchestrator { <<Application Service>> }
    class PlanCoordinator { <<Application Service>> }

    SessionRecord "1" o-- "0..*" TaskRecord : runs
    SessionRecord "1" o-- "0..*" PlanRecord : plans
    PlanRecord "1" *-- "1..8" PlannedTask : tasks
    PlanRecord "1" *-- "0..*" PlanRootChallenge
    PlannedTask "0..1" --> "0..1" TaskRecord : TaskRecordId
    TaskRecord "1" *-- "0..1" TaskGraphSnapshot
    TaskGraphSnapshot --> ChangeSet : change set
    ChangeSet "1" *-- "0..*" PlanChallenge
    ChangeSet "1" *-- "0..*" PlanAlternative
    ChangeSet "1" *-- "0..*" MutationTarget : direct
    PlanAlternative "1" *-- "1..*" MutationTarget
    MutationTarget ..> ScopedMutationId : identified by
    SovereignPipelineOrchestrator ..> ChangeSet : produces
    PlanCoordinator ..> PlanRecord : runs
    PlanCoordinator ..> TaskStagingSession : waits for settlement
    TaskStagingSession "1" *-- "1" MutationWorkflowEngine
    MutationWorkflowEngine "1" o-- "0..*" MutationItemState
    MutationWorkflowEngine ..> IEditorPeripheral : arm / apply / disarm
    HandsBridgeClient ..|> IEditorPeripheral
```

---

## 11. Naming debt

Known gaps between this vocabulary and the code. Rename when the files are touched. **Persisted names stay:** history JSON and BSON use member names and enum values as keys
(`TaskGraphSnapshot.ChangeSet` is saved as `Plan`, the `ChangeSet` members, `MutationState` values, BSON field names), and `MutationState`/`MutationAction`
are generated into Hands' TypeScript. A rename there pins the old name (`[JsonPropertyName]`, a tolerant enum reader)
or ships a migration; tool names and schema keys the model sees are prompt-cache-relevant and change only on purpose.

| Canonical term | Code still says | Note |
| :--- | :--- | :--- |
| Change Set | `TaskOutlineSchema`, `TaskPlanningPhase` (schema and phase behind `submit_change_set`, kept); `PlanChallenge`/`PlanAlternative` (used at both levels), `HasPlan` (XAML-bound) | "Plan" must mean the goal-level `PlanRecord` only. |
| Reject | `Discarded`, `DiscardAsync` (engine only, may follow); `Skipped`, `SkippedMutations`, `IsRejected` (persisted, keep) | One word for "user dropped a change". |
| Outline | `Ast` in `PrecomputedPhase0Ast`, `LargeAstTokenThreshold`, `ConfirmLargeAst` | `LargeOutlinePolicy` already uses "outline". |
| Linear Manuscript | "Linear Codex", "folio" | — |
| Inspection Focus | "Spotlight", "Dagaz" | — |
| Push back | `SparCommand`, `HasSpar` (label already "Push back") | — |
| Revision | `PlanRevision` (goal plan) vs `ChangeSetRevision*` (change set) | Two revisions at two levels; keep the prefix. |
| Staging Session vs Session | `SelectedSession*`, `SessionSelectionChange` | Prefer "staging session" in names. |
| Avoid rule | `ForbiddenLevel0Edges`, `ArchForbiddenEdges`, `IsForbidden`, `ForbidEdge` | Persisted LiteDB key (`ForbiddenLevel0Edges`) stays; UI says "Avoid" / "should not depend on" (a soft hint, never a block). |
| Hints | `ArchIssueItem`, `ArchIssuesBuilder`, `IssuesChip` | UI says "Hints"; code still names the list `Issues`. |
| Code Anchor | `ArchAnchor` | Distinct from a Change's `SearchAnchor` (`MutationTarget`). |
| Project link | `ArchExternalPortal`, `ArchPortalVertex`, `HopColorHex` | UI says "project link"; stored as portals (keep). |
| Room | `ArchLevel1Flow` (a flow seen as a room), `ArchRoomTree`, `ArchRoom` | The flows of one map are stored as flows; the UI and room code say room. |
| Connected room card | `ArchRoomLinkVertex` with `ArchRoomLinkKind.Door` | "Door" is the code's word only. |
| Step edge id | `ArchEdgeIds.FlowPrefix` (`"flow:"`) | Shares its prefix with flow ids (`flow:{sub}:{slug}`); never mixed today (flow cards use their own prefix). |

---

## 12. Architecture Bounded Context

| Canonical term | Code element | Meaning |
| :--- | :--- | :--- |
| **Architecture Map** | `WorkspaceArchitectureRecord` (`workspace_architecture` LiteDB collection) | Per-workspace persisted map of projects/subsystems, groups, approved/avoid edges, flows, pins, and saved layout coordinates. |
| **Subsystem** (UI: **Project**) | `ArchSubsystemNode` | One Level 0 unit (`Primary`, `SharedFoundation` or `TestSuite`) owning a disjoint partition of workspace files (`ArchSubsystemMembership`). |
| **Subsystem Group** | `ArchSubsystemGroup` | Optional Level 0 grouping overlay of `Primary` subsystems (auto-grouped, LLM-refined, or user-edited). |
| **Flow** (internal: Level 1) | `ArchLevel1Graph`, `ArchStepNode`, `ArchStepEdge` | On-demand behavioral step DAG inside a subsystem, grounded by `ArchAnchor`s. |
| **Files view** (internal: Level 2 when step-focused) | `ArchViewLevel.StructuralFiles`, `ArchStructuralFileVertex` | 0-token structural file/class view of a subsystem (optionally focused on a step's anchored files). |
| **Step id** | `ArchStepIds` (`step:{subsystem}:{slug}`) | A step's stored id carries its project, so no two projects of a workspace share one (pins, lookups and edits name a step by its id alone). The model is shown and returns the short `step:{slug}`; the validator stores it with the project. Maps saved with bare ids are rewritten once on load (`ArchStepIds.Migrate`). |
| **Outline index** | `ArchOutlineIndex.For(symbolMap)` | The one lookup from a workspace-relative path to its file outline, built once per symbol map and shared by every reader (staleness, anchors, scope, call checks, the tab). A path two workspace roots hold keeps the earlier root's outline, the root its text is read from. New code asks this, never builds its own dictionary. |
| **Code Anchor** | `ArchAnchor` | Ground-truth `(RelativeFilePath, SymbolPath, SignatureHash, BodyHash, HashVersion)` binding a step to live source code. |
| **Staleness** | `ArchNodeStaleness` (`Clean`, `Edited`, `Drifted`, `Broken`, `Unanchored`) | Deterministic health of an anchor/step/subsystem against the live workspace outline, file text, unsaved buffers, and git baseline. |
| **Divergence** | `ArchDivergenceEdge` (`L0`, `L1-Lite`, `L1-Exact`) | Level 0: an observed reference an Avoid rule names (every other dependency is allowed). Level 1: a call the mapped flow does not show. Shown as a soft hint. |
| **Avoid Rule** | `WorkspaceArchitectureRecord.ForbiddenLevel0Edges`, `ArchForbiddenEdges` | User-marked Level 0 dependency to prefer not adding (surfaced as a hint in the map, plan, and codegen; never blocks). |
| **Pinned Node Scope** | `ArchScopeSelection`, `ArchRunScope`, `ArchNodeScopeMode` (`Seeded`, `StrictNode`) | Pinned map nodes attached to the next Task/Plan run. A pin works as a folder scope: its project's folders join the run's folder scope. `Seeded` runs Phase 0 there and names the pinned steps' anchored files in its scope text, but loads only what Phase 0 picks; `StrictNode` skips Phase 0 and loads anchors + 1-hop contract outlines. |
| **Focus** (UI: **Plan here… / Task here…**) | `ArchScopeSelection.FocusNodeIds`, `ArchScopeChipViewModel.PendingFocusNodeIds`, `IArchHostBridge.FocusNextRun` | A real project or step the next Plan or Task run starts from: one-shot, scoped like a pin for that run, never stored; leaving the mode or its × drops it. |
| **Ghost Card** | `ArchPlannedProjects`, `ArchGhostVertex` | A dashed Level 0 card for a project the active plan creates where no subsystem owns code yet ("New: src/Billing · #3"); never stored, gone once the code lands. |
| **Task Lens** | `ArchTaskLens` | Temporary opacity highlight on the Architecture map tab lighting only the nodes touched by a planned task or uncommitted working-tree changes. |
| **Room** | `ArchLevel1Flow`, `ArchRoomTree`, `ArchRoom` | One flow of a project's map that has two or more: a part of the behaviour shown on its own, opened like a place. |
| **Lobby** (UI: **Main flow**) | `ArchLevel1Flow.IsMain`, `ArchRoomTree.Main` | The room the map opens on; a map's loose steps belong to it. |
| **Expanded room** | `ArchLevel1Flow.ParentStepId` (stored), `ArchPatchReconciler.ExpandRoom` | A room made with **Expand into a room** from one step: what happens inside that step. The step stands for the room (**room step**: `ArchStepVertex.RoomFlowId`, Go in). A whole-flow Remap keeps it. |
| **Expand with …** | `ArchPatchReconciler.TakeIntoRoomStep` | Expand into a room together with a neighbouring step: the neighbour goes into the room; its code, edges, note and pin move to the room step. |
| **Connected room card** | `ArchRoomLinkVertex` (`Door`, `Other`, `More`) | A card in a room for another room its steps hand over to (or, in the lobby, one nothing hands over to). |
| **Ghost step** | `ArchRoomLinkVertex` (`Ghost`) | A faded card for the step of another room an edge reaches, beside its connected room card. Not a **Ghost Card** (a planned project). |
| **Jump card** | `ArchRoomLinkVertex` (`Jump`) | A small capsule standing in for an edge too long to draw across the flow; Show selects where it leads. |
| **Unmapped area** | `ArchRoomLinkVertex` (`Area`) | Code no step covers or reaches; Map this area makes it a room. |
| **Project link** | `ArchExternalPortal`, `ArchPortalVertex` | A card for a call into (or from) another project; double-click goes there. |
| **Room pin** | `ArchRoomPins` (`room:{sub}\|{flow}`) | A pin that scopes the next runs to every step of a room. |
| **Map focus** | `ArchSubsystemNode.MapFocus`, `ArchLevel1Flow.MapFocus` | Optional text the user gives Map, Remap or a room's map call to say what to look at. Saved per project and per room; the last one used is kept with the map. |
| **Work in progress** (badge) | `ArchStatusBadgeKind.Unsaved`, `ArchStatusBadgeKind.Uncommitted` | A step whose code has changes not yet saved (filled badge) or saved but not committed (outlined badge); the counts add up on projects and rooms. **Edited** is the committed kind. |
| **Room marks** | `ArchRoomLinkVertex.IsHere`, `ArchFlowCardVertex.IsHere`, `ArchStepVertex.RoomDirtyStepCount` / `RoomPlannedText` / `RoomIsHere` | What a connected room card, a Flows overview card or a room step shows about the room behind it: its steps to update, the active plan's tasks that change it ("Planned: #3"), and "● here" when the file open in the editor is in it. The view never moves by itself. |
| **Map change** | `ArchPatchReconciler.UpdateLevel1` | The one way a project's map changes: the change, then the map's rules (flows normalized, edge ids unique, dead pins dropped). |
| **Edge key** | `ArchEdgeKeys` (`a->b`, `a->b\|error`) | The stored text of a step pair or one branch of it (deleted pairs, allowed divergences); parsed and rewritten only there. |

---

## 13. Distribution (install, update, licence)

| Term | Classification | Code element | Description |
| :--- | :--- | :--- | :--- |
| **Release Manifest** | Value object (wire) | `contrepoint-manifest.json` (`scripts/release-manifest.ps1`); read by `AppRelease` (.NET), `appRelease.ts`, `install.lua` | The list of a release's files (kind, platform, size, SHA-256) that the editors read. Always at the fixed URL `releases/latest/download/contrepoint-manifest.json`, so an editor learns the newest version from it. Every release file is attached twice, under its versioned name and a fixed one. |
| **App Install** | Application service | `AppInstaller`, `AppRelease` (`Hands.Plugin/Brain`, Visual Studio); `appDownload.ts`, `appInstall.ts` (VS Code); `install.lua` (Neovim, `:Contrepoint install`) | The editor downloads the app: picks the build for this machine from the manifest, checks its size and SHA-256 before unpacking, unpacks beside its final folder and moves it in. All editors share one folder per version (`Contrepoint/app/<version>` under the local app data); after an install, the new version and the newest older one stay, and older versions go, in the shared folder and every editor's own folder of 1.0.2 and before, unless one is running. From WSL the plugin installs the Windows app. |
| **Brain Launcher** | Application service | `BrainLauncher` (.NET), `brainlauncher.ts`, `launcher.lua` | Finds and starts the app for an editor (WPF or Godot as the settings say), bound to that editor's bridge and told which editor and workspace it serves. |
| **Stale App Check** | Policy | `StaleAppCheck`, `StaleAppNotice` (.NET), `appVersionCheck.ts` | Each extension version starts the app of its own version, but an app already running is kept; the check warns, once per connection, when the running app is older than the extension or speaks another protocol (from `host/getInfo`), and says to close and reopen it. An app set by path is warned about only on a protocol change. Development builds are never compared. |
| **License** | Application service | `LicenseService`, `LicenseStore`, `LicenseRecord`, `PolarLicenseValidator` (`Presentation/Licensing`) | A 14-day trial, then a reminder that can always be dismissed; a key validated once against Polar and kept. Any key, $0 included, unlocks the key benefits. INVARIANT: nothing in the work is ever locked, and a validated key is never checked again (offline forever after). |
| **License Status** | Value object (enum) | `LicenseStatus` | `Trial`, `TrialEnded` (everything still works; the reminder can be dismissed for a day), `Licensed`. |
| **License Activation** | Value object (enum) | `LicenseActivation`, `LicenseCheck` | The answer to entering a key: `Registered`, `NotAKey`, `Rejected` (Polar: invalid, revoked, disabled or expired), `Unreachable`. |
