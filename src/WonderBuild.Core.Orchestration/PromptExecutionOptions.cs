using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.Configuration;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Pipelines.Phases;

namespace WonderBuild.Core.Orchestration;

public sealed record PromptExecutionOptions(
    string UserPrompt,
    IReadOnlyList<PromptAttachment>? Attachments = null,
    AttachmentPhases AttachmentPhases = AttachmentPhases.Default,
    string? ReasoningEffort = null,
    PromptType PromptType = PromptType.Task,
    Func<int, int, Task<bool>>? ConfirmLargeAst = null,
    IReadOnlyList<string>? ActiveScopePatterns = null,
    bool IsQuickMode = false,

    // Settings fixed for this run; null captures the current settings when the run starts.
    RunSettings? Settings = null,

    // A Plan run that revises a plan: the current plan, the pinned tasks and the user's notes (PlanDraftingPhase).
    PlanRevisionRequest? PlanRevision = null,

    // Symbols provided by changes this Task run builds on that are not on disk yet (a plan's earlier tasks); soft
    // validation counts them as known. Null: none.
    IReadOnlyList<string>? PredecessorSymbols = null,

    // What an Ask is given (docs/ask-context-modes.md). Null: the outline.
    AskContextRequest? AskContext = null,

    // The prompt still holds problems the errors pill appended: Phase 0 adds the task.discovery.problems hint.
    bool ListsProblems = false,

    // Pinned Architecture DAG nodes and the Plan here / Task here focus, resolved against the run's symbol map (ignored when EnableArchitectureDag is false).
    ArchScopeSelection? ArchSelection = null,

    // Craftsman's Stub: scaffold types and wiring while leaving the core algorithmic body stubbed (Task mode only, gated on EnableCraftMode).
    bool UseCraftStub = false,

    // Asked when usages the task needs could not be looked up (Task and Bug runs). Null: go on without them.
    UsageGapPolicy? ResolveUsageGap = null,

    // Asked before a very large context is sent (LargeContextCheck). Null: go on.
    LargeContextPolicy? ConfirmLargeContext = null,

    // Asked when a task's design has many changes, before their code is generated (TaskSizeCheck). Null: go on.
    TaskSizePolicy? ConfirmTaskSize = null,

    // The run (its task id): the context it stores is named after it, so its history snapshot is never another run's.
    Guid? RunId = null,

    // A Plan run: how the planner writes each task's prompt (plan.rules.direction or plan.rules.exact).
    PlanTaskPromptStyle PlanTaskPromptStyle = PlanTaskPromptStyle.Direction
)
{
    public static PromptExecutionOptions Create(
        string userPrompt,
        PromptType promptType = PromptType.Task,
        bool isQuickMode = false) =>
        new(userPrompt, PromptType: promptType, IsQuickMode: isQuickMode);
}