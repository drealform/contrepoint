using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Core.Prompts;

namespace WonderBuild.Presentation.Services;

/// <summary>
/// Fallback for edits that leave the code broken: records the plan files' errors when a plan loads, compares them once
/// the plan settles (nothing left to apply), and on request submits one follow-up task to fix the new errors. A follow-up task is
/// checked too but never offers another round.
/// </summary>
/// <remarks>
/// Plans are tracked per run (several plan tasks may be staged at once, docs/plan-feature.md step 2.4). A plan waits for
/// the check of each applied task (<see cref="IPlanErrorCheck"/>): new errors hold it before its next task, and a clean
/// follow-up releases it. A typed task's tracking ends when the next run takes the shown session over; a plan task's
/// when it settles without new errors to hold on, is dropped, stopped or revised, or its plan is cancelled or replaced.
/// A result is shown only while its run is the shown one; for a plan task it is recorded on the planned task too
/// (<see cref="PlanCoordinator.AddTaskWarningAsync"/>).
/// </remarks>
public sealed class CorrectionPassService : IDisposable, IPlanErrorCheck
{
    /// <summary>How long a plan waits for a check before it moves on (the result is then kept as a warning).</summary>
    internal static readonly TimeSpan PlanCheckTimeout = TimeSpan.FromSeconds(90);

    private readonly ICorrectionPipeline _pipeline;
    private readonly IStagingAreaCoordinator _staging;
    private readonly IDiagnosticsSource _diagnostics;
    private readonly IDiagnosticsLogSink _log;
    private readonly PlanCoordinator _plans;
    private readonly object _gate = new();

    private string? _startingPrompt;
    private Guid _startingTaskId;
    private Guid? _startingPlanId;
    private PromptType _startingPromptType = PromptType.Task;
    private bool _startingUseCraftStub;
    /// <summary>Set by <see cref="SubmitFixAsync"/> until its task starts; the started task then owns it as <see cref="_activeParent"/>.</summary>
    private TrackedPlan? _pendingParent;
    /// <summary>The plan a running follow-up corrects; kept for the whole task, since a rebound materializes the plan more than once.</summary>
    private TrackedPlan? _activeParent;

    // INVARIANT: one entry per run (its history record id); read and changed under _gate.
    private readonly Dictionary<Guid, TrackedPlan> _tracked = new();
    private int _disposed;

    private readonly IPromptCatalog _prompts;

    public CorrectionPassService(
        ICorrectionPipeline pipeline,
        IStagingAreaCoordinator staging,
        IDiagnosticsSource diagnostics,
        IDiagnosticsLogSink log,
        PlanCoordinator plans,
        IPromptCatalog prompts)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _staging = staging ?? throw new ArgumentNullException(nameof(staging));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _log = log ?? throw new ArgumentNullException(nameof(log));

        _pipeline.TaskStarting += OnTaskStarting;
        _pipeline.ChangeSetMaterialized += OnChangeSetMaterialized;
        _staging.ChangeSetSettled += OnChangeSetSettled;
        _staging.FixErrorsRequested += OnFixErrorsRequested;
        _plans.PlanChanged += OnPlanChanged;
        _plans.ErrorCheck = this;
    }

    /// <summary>The last result for the tracked plan; read by automation.</summary>
    public CorrectionStatus Status { get; private set; } = CorrectionStatus.Hidden;

    public event Action<CorrectionStatus>? StatusChanged;

    /// <summary>Submits the follow-up task for the errors currently found. Returns false when there is nothing to fix.</summary>
    public async Task<bool> SubmitFixAsync()
    {
        TrackedPlan? tracked;
        IReadOnlyList<WorkspaceDiagnostic> errors;
        lock (_gate)
        {
            tracked = Shown();
            errors = Status.Errors;
            if (tracked == null || Status.State != CorrectionState.ErrorsFound || _pipeline.IsGenerating) return false;
            _pendingParent = tracked;
        }

        Publish(new CorrectionStatus(CorrectionState.Submitted, errors));
        _log.AppendLog($"[CORRECTION] Submitting a follow-up task for {errors.Count} new error(s).");
        bool started = false;
        try
        {
            // The follow-up runs as the original run's type (Bug keeps bug prompts). For a Craftsman's Stub run, only
            // the correction prompt adds task.craft.correction ("keep the stub unimplemented"); Phase 1/2 stay on normal
            // minimal-fix rules so the correction pass never tries to re-stub or disagrees if Craft Mode was toggled off.
            var type = PromptTypes.IsTaskLike(tracked.PromptType) ? tracked.PromptType : PromptType.Task;
            bool preserveCraftStub = type == PromptType.Task && tracked.UseCraftStub;
            started = await _pipeline.ExecuteAsync(
                CorrectionPromptComposer.Compose(_prompts, tracked.Prompt, errors, TaskPromptSet.For(type, useCraftStub: preserveCraftStub)),
                type);
        }
        finally
        {
            CorrectionStatus? restoredStatus = null;
            // A submission that never started a task must not mark the next, unrelated task as a follow-up, and must
            // not leave Status stuck on Submitted (which would skip later error checks).
            lock (_gate)
            {
                bool unconsumed = ReferenceEquals(_pendingParent, tracked);
                _pendingParent = null;
                if (!started && unconsumed && Status.State == CorrectionState.Submitted)
                {
                    restoredStatus = IsShown(tracked)
                        ? new CorrectionStatus(CorrectionState.ErrorsFound, errors)
                        : CorrectionStatus.Hidden;
                }
            }

            if (restoredStatus != null) Publish(restoredStatus);
        }
        return started;
    }

    /// <summary>
    /// A run that takes the shown session over hides the shown result and ends the typed tasks' tracking. A plan task
    /// filling a session of its own leaves both, and plan tasks stay tracked until they settle (<see cref="OnPlanChanged"/>).
    /// </summary>
    private void OnTaskStarting(TaskStartInfo info)
    {
        lock (_gate)
        {
            _startingPrompt = info.UserPrompt;
            _startingTaskId = info.TaskId;
            _startingPlanId = info.PlanId;
            _startingPromptType = info.PromptType;
            _startingUseCraftStub = info.UseCraftStub;
            _activeParent = _pendingParent;
            _pendingParent = null;
            if (_staging.SelectedRunId != info.TaskId) return;

            Status = CorrectionStatus.Hidden;
            foreach (var typed in _tracked.Values.Where(t => t.PlanId == null).ToList()) Untrack(typed);
        }
    }

    /// <summary>
    /// A plan task's tracking ends when it settled and nothing waits on its check (no error hold), when it ended
    /// otherwise (rejected, dropped, stopped, failed, revised), or when its plan is no longer approved.
    /// </summary>
    private void OnPlanChanged(PlanRecord plan)
    {
        lock (_gate)
        {
            foreach (var tracked in _tracked.Values.Where(t => t.PlanId == plan.Id).ToList())
            {
                if (IsTrackingOver(plan, tracked)) Untrack(tracked);
            }
        }
    }

    private static bool IsTrackingOver(PlanRecord plan, TrackedPlan tracked)
    {
        if (plan.State != PlanState.Approved) return true;
        if (plan.Tasks.FirstOrDefault(t => t.TaskRecordId == tracked.TaskId) is not { } task)
        {
            return !PlanRunState.IsGenerating(plan); // a generating task gets its run id only when its run ends
        }

        return task.Status switch
        {
            PlanTaskStatus.Generating or PlanTaskStatus.Staged or PlanTaskStatus.Completed => false,
            PlanTaskStatus.Applied => tracked.Result.Task.IsCompleted && !task.HoldsForErrors,
            _ => true
        };
    }

    /// <summary>The tracked plan of the shown session's run, if any.</summary>
    private TrackedPlan? Shown() =>
        _staging.SelectedRunId is { } run && _tracked.TryGetValue(run, out var tracked) ? tracked : null;

    private bool IsShown(TrackedPlan tracked) => _staging.SelectedRunId == tracked.TaskId && _tracked.TryGetValue(tracked.TaskId, out var current) && ReferenceEquals(current, tracked);

    private void Untrack(TrackedPlan tracked)
    {
        Release(tracked);
        if (_tracked.TryGetValue(tracked.TaskId, out var current) && ReferenceEquals(current, tracked)) _tracked.Remove(tracked.TaskId);
    }

    private void OnChangeSetMaterialized(ChangeSet plan, string _)
    {
        lock (_gate)
        {
            if (_startingPrompt == null) return;

            var planFiles = plan.DirectTargets.Concat(plan.Alternatives.SelectMany(a => a.Targets))
                .Select(t => t.FilePath)
                .Where(p => !string.IsNullOrWhiteSpace(p));

            // A follow-up is judged against the original task's starting errors, so errors it left behind still count.
            var parent = _activeParent;
            var files = (parent?.Files ?? Array.Empty<string>()).Concat(planFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var cancellation = new CancellationTokenSource();
            var baseline = parent?.Baseline ?? FetchErrorsAsync(files, cancellation.Token);

            // A rebound materializes the plan again within the same task; the newer tracking replaces the older.
            if (_tracked.TryGetValue(_startingTaskId, out var older)) Release(older);
            _tracked[_startingTaskId] = new TrackedPlan(plan, parent?.Prompt ?? _startingPrompt, files, parent, baseline, cancellation, _startingTaskId, _startingPlanId,
                parent?.PromptType ?? _startingPromptType, parent?.UseCraftStub ?? _startingUseCraftStub);
        }
    }

    /// <summary>Stops tracking a plan: its pending work is cancelled unless its check already started (that one finishes).</summary>
    private static void Release(TrackedPlan? tracked)
    {
        if (tracked == null || tracked.IsChecking) return;
        tracked.Cancellation.Cancel();
        tracked.Result.TrySetResult(null);
    }

    /// <summary>
    /// The new errors of the applied plan task's changes. A task settled in a session that is not shown raised no
    /// settled event, so its check starts here.
    /// </summary>
    public async Task<string?> NewErrorsAfterApplyAsync(Guid planId, Guid taskRecordId)
    {
        TrackedPlan? tracked;
        bool start;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(taskRecordId, out tracked) || tracked.PlanId != planId) return null;
            tracked.HasWaiter = true;
            start = !tracked.IsChecking && !tracked.Result.Task.IsCompleted;
        }

        if (start) _ = CheckAsync(tracked);
        var result = tracked.Result.Task;
        if (await Task.WhenAny(result, Task.Delay(PlanCheckTimeout)) == result) return Describe(await result);

        _log.AppendLog($"[CORRECTION] The error check took over {PlanCheckTimeout.TotalSeconds:0}s; the plan goes on and keeps its result as a warning.");
        _ = result.ContinueWith(async late =>
        {
            if (Describe(late.Result) is { } errors) await _plans.AddTaskWarningAsync(planId, taskRecordId, errors);
        }, TaskScheduler.Default).Unwrap();
        return null;
    }

    private static string? Describe(IReadOnlyList<WorkspaceDiagnostic>? errors) =>
        errors is { Count: > 0 } ? DescribeNewErrors(errors) : null;

    /// <summary>The shown session settled: its run's tracked plan is checked.</summary>
    private async void OnChangeSetSettled()
    {
        TrackedPlan? tracked;
        lock (_gate)
        {
            tracked = Shown() ?? _tracked.Values.FirstOrDefault(t => IsSamePlan(_staging.CurrentChangeSet, t.Plan));
            if (tracked == null) return;
            if (Status.State == CorrectionState.Submitted || !IsSamePlan(_staging.CurrentChangeSet, tracked.Plan))
            {
                tracked.Result.TrySetResult(null);
                return;
            }
        }

        await CheckAsync(tracked);
    }

    private async Task CheckAsync(TrackedPlan tracked)
    {
        try
        {
            CancellationToken ct;
            int version;
            bool shown;
            lock (_gate)
            {
                ct = tracked.Cancellation.Token;
                tracked.IsChecking = true;
                version = ++tracked.CheckVersion;
                shown = IsShown(tracked);
            }

            if (shown) Publish(CorrectionStatus.Checking);
            var before = await tracked.Baseline;
            var after = await FetchErrorsAsync(tracked.Files, ct);
            after = await RecheckCleanNewFilesAsync(tracked.Plan, after, ct);
            var added = DiagnosticsDelta.NewErrors(before, after);

            // Errors about names declared only in generated files may clear on the next build; they are not offered for fixing.
            int stale = added.Count(e => e.DependsOnGeneratedCode);
            added = added.Where(e => !e.DependsOnGeneratedCode).ToList();

            ct.ThrowIfCancellationRequested();
            if (version != tracked.CheckVersion || Volatile.Read(ref _disposed) == 1) return;
            _log.AppendLog($"[CORRECTION] {added.Count} new error(s) after the plan settled ({before.Count} before, {after.Count} after)." +
                           (stale > 0 ? $" {stale} more depend on generated code and are left out until a build regenerates it." : string.Empty));
            await ReportAsync(tracked, added);
        }
        catch (OperationCanceledException)
        {
            tracked.Result.TrySetResult(null);
        }
        catch (Exception ex)
        {
            _log.AppendLog($"[CORRECTION] Error check skipped: {ex.Message}");
            bool isCurrent;
            lock (_gate) isCurrent = IsShown(tracked);
            if (isCurrent) Publish(CorrectionStatus.Hidden);

            await WarnCheckFailedAsync(tracked, ex);
            tracked.Result.TrySetResult(null);
        }
    }

    /// <summary>
    /// A check that failed releases a waiting plan without errors (it is not held on a check that did not run), but
    /// the planned task says so, so the user knows its changes were not checked.
    /// </summary>
    private async Task WarnCheckFailedAsync(TrackedPlan? tracked, Exception ex)
    {
        if (tracked?.PlanId is not { } planId || Volatile.Read(ref _disposed) == 1) return;
        try
        {
            await _plans.AddTaskWarningAsync(planId, tracked.TaskId, DescribeFailedCheck(ex));
        }
        catch (Exception warnEx)
        {
            _log.AppendLog($"[CORRECTION] Could not record the failed check on the plan task: {warnEx.Message}");
        }
    }

    internal static string DescribeFailedCheck(Exception ex) =>
        $"The error check after its changes were applied failed ({ex.Message}); new errors were not checked.";

    /// <summary>
    /// Shows the result while its run is the shown one (and offers the fix). A plan task's new errors are also kept on
    /// the planned task, since the plan may already have moved on to its next task.
    /// </summary>
    private async Task ReportAsync(TrackedPlan tracked, IReadOnlyList<WorkspaceDiagnostic> added)
    {
        bool isCurrent;
        lock (_gate) isCurrent = IsShown(tracked);

        if (isCurrent)
        {
            Publish(added.Count == 0
                ? CorrectionStatus.Clean
                : new CorrectionStatus(tracked.IsCorrection ? CorrectionState.ErrorsRemaining : CorrectionState.ErrorsFound, added));
        }
        else
        {
            _log.AppendLog("[CORRECTION] The check finished while its task is not the shown one; it is not shown on the graph.");
        }

        bool planWaits;
        lock (_gate) planWaits = tracked.HasWaiter;
        tracked.Result.TrySetResult(added);

        // A waiting plan records the errors itself (and holds); otherwise they are kept on the planned task here.
        if (tracked.PlanId is { } planId && added.Count > 0 && !planWaits)
        {
            await _plans.AddTaskWarningAsync(planId, tracked.TaskId, DescribeNewErrors(added));
        }

        // A clean follow-up fixed what a plan task left: the plan held on those errors goes on.
        if (added.Count == 0 && tracked.Parent is { PlanId: { } heldPlan } parent)
        {
            await _plans.ReleaseErrorHoldAsync(heldPlan, parent.TaskId);
        }
    }

    internal static string DescribeNewErrors(IReadOnlyList<WorkspaceDiagnostic> errors)
    {
        const int shown = 3;
        string first = string.Join("; ", errors.Take(shown).Select(e => $"{e.FilePath}:{e.Line} {e.Message}"));
        string more = errors.Count > shown ? $" (+{errors.Count - shown} more)" : string.Empty;
        return $"{errors.Count} new error(s) after its changes were applied: {first}{more}";
    }

    private async void OnFixErrorsRequested()
    {
        try
        {
            await SubmitFixAsync();
        }
        catch (Exception ex)
        {
            _log.AppendLog($"[CORRECTION] Could not submit the fix: {ex.Message}");
        }
    }

    /// <summary>History restores rebuild the plan object, so the loaded plan is matched by content, not reference.</summary>
    private static bool IsSamePlan(ChangeSet? loaded, ChangeSet tracked) =>
        loaded != null && (ReferenceEquals(loaded, tracked) ||
            (loaded.ArchitecturalNotes == tracked.ArchitecturalNotes && TargetIds(loaded).SequenceEqual(TargetIds(tracked))));

    private static IEnumerable<string> TargetIds(ChangeSet plan) =>
        plan.DirectTargets.Concat(plan.Alternatives.SelectMany(a => a.Targets)).Select(t => t.Id);

    /// <summary>
    /// A language server may first analyse a just-created file on its own, outside its project, and report no errors until
    /// the project picks it up; a new file that reads clean is therefore read once more after a pause.
    /// </summary>
    private async Task<IReadOnlyList<WorkspaceDiagnostic>> RecheckCleanNewFilesAsync(ChangeSet plan, IReadOnlyList<WorkspaceDiagnostic> after, CancellationToken ct)
    {
        var clean = CleanCreatedFiles(plan, after);
        if (clean.Count == 0) return after;

        await Task.Delay(NewFileRecheckDelay, ct);
        var late = await FetchErrorsAsync(clean, ct);
        _log.AppendLog($"[CORRECTION] Re-read {clean.Count} new file(s) that first read clean after {NewFileRecheckDelay.TotalSeconds:0}s: {late.Count} error(s).");
        return after.Concat(late).ToList();
    }

    public static readonly TimeSpan NewFileRecheckDelay = TimeSpan.FromSeconds(8);

    /// <summary>Files the plan creates for which the first read found no errors.</summary>
    public static IReadOnlyList<string> CleanCreatedFiles(ChangeSet plan, IReadOnlyList<WorkspaceDiagnostic> errors)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(errors);
        return plan.DirectTargets.Concat(plan.Alternatives.SelectMany(a => a.Targets))
            .Where(t => t.Action == MutationAction.CreateFile && !string.IsNullOrWhiteSpace(t.FilePath))
            .Select(t => t.FilePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => !errors.Any(e => SamePath(e.FilePath, f)))
            .ToList();
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/').Trim('/'), b.Replace('\\', '/').Trim('/'), StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<WorkspaceDiagnostic>> FetchErrorsAsync(IReadOnlyList<string> files, CancellationToken ct)
    {
        if (files.Count == 0) return Array.Empty<WorkspaceDiagnostic>();
        var payload = await _diagnostics.GetDiagnosticsAsync(new DiagnosticsRequest(files), ct);
        return payload.Errors;
    }

    private void Publish(CorrectionStatus status)
    {
        lock (_gate) Status = status;
        _staging.ShowCorrection(status);
        StatusChanged?.Invoke(status);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        _pipeline.TaskStarting -= OnTaskStarting;
        _pipeline.ChangeSetMaterialized -= OnChangeSetMaterialized;
        _staging.ChangeSetSettled -= OnChangeSetSettled;
        _staging.FixErrorsRequested -= OnFixErrorsRequested;
        _plans.PlanChanged -= OnPlanChanged;
        lock (_gate)
        {
            foreach (var tracked in _tracked.Values) tracked.Cancellation.Cancel();
            _tracked.Clear();
        }
    }

    private sealed class TrackedPlan(
        ChangeSet plan,
        string prompt,
        IReadOnlyList<string> files,
        TrackedPlan? parent,
        Task<IReadOnlyList<WorkspaceDiagnostic>> baseline,
        CancellationTokenSource cancellation,
        Guid taskId,
        Guid? planId,
        PromptType promptType,
        bool useCraftStub = false)
    {
        public ChangeSet Plan { get; } = plan;
        public CancellationTokenSource Cancellation { get; } = cancellation;

        /// <summary>The task whose changes these are, and its plan when it is a plan task.</summary>
        public Guid TaskId { get; } = taskId;
        public Guid? PlanId { get; } = planId;

        /// <summary>The original run's type (Task or Bug); a follow-up runs as it.</summary>
        public PromptType PromptType { get; } = promptType;

        /// <summary>The original run used Craftsman's Stub; a follow-up keeps the stub unimplemented.</summary>
        public bool UseCraftStub { get; } = useCraftStub;

        /// <summary>The settle check has started; it then finishes even when the next task starts.</summary>
        public bool IsChecking { get; set; }
        public string Prompt { get; } = prompt;
        public IReadOnlyList<string> Files { get; } = files;
        /// <summary>For a follow-up, the plan it corrects.</summary>
        public TrackedPlan? Parent { get; } = parent;
        public bool IsCorrection => Parent != null;

        /// <summary>The check's new errors; null when it was cancelled or failed. A waiting plan reads it.</summary>
        public TaskCompletionSource<IReadOnlyList<WorkspaceDiagnostic>?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>A plan waits for <see cref="Result"/> and records the errors itself.</summary>
        public bool HasWaiter { get; set; }
        public Task<IReadOnlyList<WorkspaceDiagnostic>> Baseline { get; } = baseline;
        /// <summary>Bumped per check, so only the latest of overlapping checks (re-settled plan) publishes.</summary>
        public int CheckVersion { get; set; }
    }
}
