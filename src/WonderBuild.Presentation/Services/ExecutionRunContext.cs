using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Runs;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Services;

internal sealed class ExecutionRunContext
{
    public Guid TaskId { get; } = Guid.NewGuid();
    public Stopwatch Stopwatch { get; } = Stopwatch.StartNew();
    public CancellationTokenSource Cts { get; }

    public ExecutionRunContext(CancellationToken ct = default)
    {
        Cts = ct.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(ct) : new CancellationTokenSource();
    }
    public string PromptText { get; init; } = string.Empty;
    /// <summary>The editor's open file when the run started: recorded in the task's history header only, never sent to a model.</summary>
    public string? OpenEditorFile { get; init; }
    public IReadOnlyList<PromptAttachment>? Attachments { get; init; }
    public AttachmentPhases AttachmentPhases { get; init; } = AttachmentPhases.Default;
    public string Reasoning { get; init; } = "None";
    public PromptType PromptType { get; init; }
    public ModelProviderConfig? Profile { get; init; }
    public IReadOnlyList<string>? ActiveScopePatterns { get; init; }
    public IReadOnlyList<string> ActiveScopeNames { get; init; } = Array.Empty<string>();
    public bool IsQuickMode { get; init; }

    /// <summary>The prompt still holds problems the errors pill appended (see <see cref="ProblemsPromptTracker"/>).</summary>
    public bool ListsProblems { get; init; }

    /// <summary>Craftsman's Stub is active for this Task run (scaffold around a stubbed core algorithm).</summary>
    public bool UseCraftStub { get; init; }

    /// <summary>True when this run took the prompt bar's one-shot Craft stub tick; cleared only when the run completes.</summary>
    public bool ConsumedStandaloneCraftStub { get; init; }

    /// <summary>What an Ask is given; null for the outline and for every other prompt type.</summary>
    public AskContextRequest? AskContext { get; init; }

    /// <summary>Pinned Architecture DAG nodes and the Plan here / Task here focus; the pipeline resolves them (null when disabled or unpinned).</summary>
    public ArchScopeSelection? ArchSelection { get; init; }

    /// <summary>
    /// Whether a staged change's file is outside the scope this run was given (<see cref="OutOfScopeFilter"/>); null
    /// when the run had no scope. Marks the change, never blocks it.
    /// </summary>
    public Func<string, bool>? IsOutsideScope { get; init; }

    /// <summary>The staging session this run fills; every staging call of the run goes through it.</summary>
    public IStagingRunTarget Staging { get; set; } = null!;

    /// <summary>The run's own panels state (its session's); the panels show it while the session is selected.</summary>
    public RunDisplayState Display => Staging.Display;

    // --- Set when a plan runs this task ---
    public Guid? PlanId { get; init; }

    /// <summary>The plan task's own profile, captured into the run's settings.</summary>
    public string? ProfileOverride { get; init; }

    /// <summary>The plan's large-outline answer; null asks the user.</summary>
    public WonderBuild.Core.Orchestration.Tasks.LargeOutlinePolicy? ConfirmLargeOutline { get; init; }

    /// <summary>Symbols the predecessor changes in the prompt provide; soft validation counts them as known.</summary>
    public IReadOnlyList<string>? PredecessorSymbols { get; init; }

    /// <summary>Set when this Plan run revises a plan with the user's notes.</summary>
    public PlanRevisionRun? PlanRevision { get; init; }

    /// <summary>A Plan run: how the planner writes each task's prompt (the plan's own on a re-plan, else the prompt bar's).</summary>
    public WonderBuild.Core.Configuration.PlanTaskPromptStyle PlanTaskPromptStyle { get; init; }

    /// <summary>The user said yes to the large-outline question during this run (a Plan run hands it to its plan).</summary>
    public bool LargeOutlineConfirmed { get; set; }

    /// <summary>How the task runner said the run ended.</summary>
    public WonderBuild.Core.Orchestration.Tasks.TaskOutcome? Outcome { get; set; }

    public TaskRunStatus Status { get; private set; } = TaskRunStatus.Running;
    public string? ErrorMessage { get; private set; }
    /// <summary>What all the run's model calls used, as the task runner reported it.</summary>
    public TokenUsageInfo? RunUsage { get; set; }
    public string? ActiveCompositionPhaseId { get; set; }

    private readonly HashSet<string> _countedCalls = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether a call's final usage is new to this run's compositions: false when <paramref name="callId"/> was counted
    /// already (a usage passed on twice); a usage without a call id always counts.
    /// </summary>
    public bool CountCall(string? callId)
    {
        if (callId == null) return true;
        lock (_countedCalls) return _countedCalls.Add(callId);
    }

    /// <summary>Every LLM call of this run, in completion order; appended from dispatcher threads.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<TaskLlmCallRecord> LlmCalls { get; } = new();
    public bool HasLoadedChangeSet { get; set; }

    /// <summary>
    /// The run's latest model call stopped at the model's output limit (<see cref="PromptExecutionProgress.CutAtOutputLimit"/>),
    /// so the answer it left is cut off. Cleared when the next call of the run starts.
    /// </summary>
    public bool AnswerCutAtOutputLimit { get; set; }

    public void MarkCompleted() => Status = TaskRunStatus.Completed;

    /// <summary>Takes the end state the task runner decided.</summary>
    public void ApplyOutcome(WonderBuild.Core.Orchestration.Tasks.TaskOutcome outcome)
    {
        Status = outcome.Status;
        ErrorMessage = outcome.ErrorMessage;
        RunUsage = outcome.Usage ?? RunUsage;
    }

    public void RecordCancellation(string? reason = null)
    {
        Status = TaskRunStatus.Cancelled;
        ErrorMessage = reason;
    }

    public void RecordFailure(Exception ex)
    {
        // Any failure arriving after a user-requested cancellation is a consequence of stopping, not a task error
        if (Cts.IsCancellationRequested)
        {
            Status = TaskRunStatus.Cancelled;
            ErrorMessage = null;
        }
        else if (ex is TimeoutException || ex is OperationCanceledException)
        {
            Status = TaskRunStatus.Failed;
            ErrorMessage = ex is TimeoutException ? ex.Message : "Operation timed out.";
        }
        else
        {
            Status = TaskRunStatus.Failed;
            ErrorMessage = ex.Message;
        }
    }
}
