using System.Reflection;
using WonderBuild.Core.History;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Plans;
using WonderBuild.Presentation.Services;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>
/// The real <see cref="CorrectionPassService"/> per-task tracking (docs/plan-feature.md, step 2.4 unit (c)). The pipeline
/// is a fake <see cref="ICorrectionPipeline"/> that raises its events on demand; staging is a proxy; the plan coordinator is
/// real, its <c>PlanChanged</c> raised through its backing field.
/// </summary>
public sealed class CorrectionPassServiceTests : IDisposable
{
    private readonly EphemeralInMemorySessionRepository _store = new("test");
    private readonly FakePipeline _pipeline = new();
    private readonly FakeDiagnostics _diagnostics = new();
    private readonly Stub _staging;
    private readonly PlanCoordinator _plans;
    private readonly CorrectionPassService _service;
    private readonly Guid _planId = Guid.NewGuid();

    private Guid? _selectedRun;
    private ChangeSet? _shownChangeSet;

    public CorrectionPassServiceTests()
    {
        var stagingProxy = DispatchProxy.Create<IStagingAreaCoordinator, Stub>();
        _staging = (Stub)(object)stagingProxy;
        _staging.Getters["get_SelectedRunId"] = () => _selectedRun;
        _staging.Getters["get_CurrentChangeSet"] = () => _shownChangeSet;

        _plans = new PlanCoordinator(_store, Stub.Of<IPlanTaskExecutor>(), Stub.Of<IPlanRunSessions>(), Stub.Of<IStagedRunSource>(),
            Stub.Of<IPredecessorDelta>(), new FixedPlanStartPolicy(new SequentialStartPolicy()), new NoPlanCompletionCheck());
        _service = new CorrectionPassService(_pipeline, stagingProxy, _diagnostics, new NullLog(), _plans, TestPrompts.Catalog);
    }

    public void Dispose()
    {
        _service.Dispose();
        _plans.Dispose();
    }

    [Fact]
    public async Task An_applied_task_keeps_its_check_after_the_next_task_started()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Materialize(a, "src/A.cs");
        Materialize(b, "src/B.cs"); // B starts (own session) while A is staged

        _diagnostics.Errors["src/A.cs"] = new[] { Error("src/A.cs") };

        var found = await _service.NewErrorsAfterApplyAsync(_planId, a);

        Assert.NotNull(found);
        Assert.Contains("src/A.cs:3", found);
    }

    [Theory]
    [InlineData(PlanTaskStatus.Dropped)]
    [InlineData(PlanTaskStatus.Rejected)]
    [InlineData(PlanTaskStatus.Cancelled)]
    public async Task An_ended_task_is_untracked_and_the_other_task_keeps_its_check(PlanTaskStatus ended)
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        Materialize(a, "src/A.cs");
        Materialize(b, "src/B.cs");
        _diagnostics.Errors["src/A.cs"] = new[] { Error("src/A.cs") };
        _diagnostics.Errors["src/B.cs"] = new[] { Error("src/B.cs") };

        RaisePlanChanged(Plan(PlanState.Approved, (a, ended), (b, PlanTaskStatus.Staged)));

        Assert.Null(await _service.NewErrorsAfterApplyAsync(_planId, a));
        Assert.Contains("src/B.cs", await _service.NewErrorsAfterApplyAsync(_planId, b));
    }

    [Fact]
    public async Task Errors_present_before_the_task_are_not_new()
    {
        var a = Guid.NewGuid();
        _diagnostics.Errors["src/A.cs"] = new[] { Error("src/A.cs") };
        Materialize(a, "src/A.cs");

        Assert.Null(await _service.NewErrorsAfterApplyAsync(_planId, a));
    }

    [Fact]
    public async Task A_failed_check_releases_the_plan_and_warns_on_the_task()
    {
        var a = Guid.NewGuid();
        await _store.SavePlanAsync(Plan(PlanState.Approved, (a, PlanTaskStatus.Applied)));
        Materialize(a, "src/A.cs");
        _diagnostics.Fail = new InvalidOperationException("editor gone");

        Assert.Null(await _service.NewErrorsAfterApplyAsync(_planId, a));
        var warning = Assert.Single((await _store.GetPlanAsync(_planId))!.Tasks.Single().Warnings!);
        Assert.Equal(CorrectionPassService.DescribeFailedCheck(_diagnostics.Fail), warning);
    }

    [Fact]
    public async Task A_typed_task_is_checked_on_settle_and_its_tracking_ends_when_the_next_run_takes_the_session()
    {
        var typed = Guid.NewGuid();
        var planTask = Guid.NewGuid();
        Materialize(planTask, "src/B.cs"); // a plan task in a session of its own
        _selectedRun = typed;
        _shownChangeSet = Materialize(typed, "src/T.cs", typed: true);
        _diagnostics.Errors["src/T.cs"] = new[] { Error("src/T.cs") };

        var published = NextResult();
        _staging.Raise("ChangeSetSettled");
        var status = await published;

        Assert.Equal(CorrectionState.ErrorsFound, status.State);
        Assert.Equal("src/T.cs", Assert.Single(status.Errors).FilePath);
        Assert.Same(status, _staging.Shown.Last(s => s.State != CorrectionState.Checking));

        var next = Guid.NewGuid();
        _selectedRun = next;
        _pipeline.RaiseTaskStarting(Start(next, null));

        Assert.Equal(CorrectionState.None, _service.Status.State);
        _diagnostics.Errors["src/B.cs"] = new[] { Error("src/B.cs") };
        Assert.NotNull(await _service.NewErrorsAfterApplyAsync(_planId, planTask)); // the plan task keeps its check
    }

    [Fact]
    public void New_errors_are_described_briefly()
    {
        var errors = Enumerable.Range(1, 5).Select(i => new WorkspaceDiagnostic($"src/F{i}.cs", i, "CS0103", $"Name {i} missing")).ToList();

        string text = CorrectionPassService.DescribeNewErrors(errors);

        Assert.Equal("5 new error(s) after its changes were applied: src/F1.cs:1 Name 1 missing; src/F2.cs:2 Name 2 missing; src/F3.cs:3 Name 3 missing (+2 more)", text);
    }

    [Fact]
    public void A_failed_check_says_the_changes_were_not_checked()
    {
        string text = CorrectionPassService.DescribeFailedCheck(new InvalidOperationException("the editor is not connected"));

        Assert.Equal("The error check after its changes were applied failed (the editor is not connected); new errors were not checked.", text);
    }

    [Fact]
    public void Only_created_files_without_errors_are_read_again()
    {
        var changeSet = new ChangeSet("Low", "notes", false, "None", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), new[]
        {
            new MutationTarget("c1", "tests/Core.Tests/PrunerTests.cs", "Add tests", "PrunerTests.cs", MutationAction.CreateFile, ""),
            new MutationTarget("c2", "tests/Core.Tests/OtherTests.cs", "Add tests", "OtherTests.cs", MutationAction.CreateFile, ""),
            new MutationTarget("c3", "src/Core/Pruner.cs", "Fix", "Prune", MutationAction.ReplaceSymbol, ""),
        });
        var errors = new[] { new WorkspaceDiagnostic(@"tests\Core.Tests\OtherTests.cs", 3, "CS0246", "missing") };

        Assert.Equal(new[] { "tests/Core.Tests/PrunerTests.cs" }, CorrectionPassService.CleanCreatedFiles(changeSet, errors));
    }

    [Fact]
    public async Task Correction_of_a_CraftStub_run_includes_keep_stub_guard_and_runs_normal_fix_pipeline()
    {
        var run = Guid.NewGuid();
        var changeSet = new ChangeSet("Moderate", $"notes {run}", false, string.Empty, Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[] { new MutationTarget("m1", "src/Core/Sort.cs", "CRAFTSMAN STUB: sort", "Sort", MutationAction.ReplaceSymbol, "anchor") });
        _pipeline.RaiseTaskStarting(new TaskStartInfo(run, "Implement DAG sort", null, null, null, null, null, PromptType.Task, DateTime.UtcNow, UseCraftStub: true));
        _pipeline.RaiseChangeSetMaterialized(changeSet, string.Empty);

        _diagnostics.Errors["src/Core/Sort.cs"] = new[] { Error("src/Core/Sort.cs") };
        _selectedRun = run;
        _shownChangeSet = changeSet;

        var statusTask = NextResult();
        _staging.Raise("ChangeSetSettled");
        var status = await statusTask;
        Assert.Equal(CorrectionState.ErrorsFound, status.State);

        bool submitted = await _service.SubmitFixAsync();

        Assert.True(submitted);
        Assert.Contains("CRAFTSMAN STUB", Assert.Single(_pipeline.Prompts));
        Assert.Equal(PromptType.Task, Assert.Single(_pipeline.Types));
    }

    [Fact]
    public async Task Refused_fix_submission_restores_ErrorsFound_so_later_checks_still_run()
    {
        var run = Guid.NewGuid();
        var changeSet = Materialize(run, "src/A.cs", typed: true);
        _diagnostics.Errors["src/A.cs"] = new[] { Error("src/A.cs") };
        _selectedRun = run;
        _shownChangeSet = changeSet;

        var firstCheck = NextResult();
        _staging.Raise("ChangeSetSettled");
        Assert.Equal(CorrectionState.ErrorsFound, (await firstCheck).State);

        _pipeline.AcceptExecution = false;
        bool submitted = await _service.SubmitFixAsync();

        Assert.False(submitted);
        Assert.Equal(CorrectionState.ErrorsFound, _service.Status.State);
        Assert.Empty(_pipeline.Prompts);

        // Subsequent settle still runs the error check instead of skipping on a stale Submitted status.
        _diagnostics.Errors.Clear();
        var recheck = NextResult();
        _staging.Raise("ChangeSetSettled");
        Assert.Equal(CorrectionState.Clean, (await recheck).State);
    }

    // --- Harness ---

    private ChangeSet Materialize(Guid run, string file, bool typed = false)
    {
        var changeSet = new ChangeSet("Moderate", $"notes {run}", false, string.Empty, Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(),
            new[] { new MutationTarget(Guid.NewGuid().ToString(), file, "edit", "Symbol", MutationAction.InsertBefore, "anchor") });
        _pipeline.RaiseTaskStarting(Start(run, typed ? null : _planId));
        _pipeline.RaiseChangeSetMaterialized(changeSet, string.Empty);
        return changeSet;
    }

    private static TaskStartInfo Start(Guid run, Guid? planId) =>
        new(run, $"prompt {run}", null, null, null, null, null, default, DateTime.UtcNow, PlanId: planId);

    private static WorkspaceDiagnostic Error(string file) => new(file, 3, "CS0001", $"broken in {file}");

    private PlanRecord Plan(PlanState state, params (Guid Run, PlanTaskStatus Status)[] tasks) =>
        new(_planId, Guid.NewGuid(), "Goal", DateTime.UtcNow, DateTime.UtcNow, null, null, false,
            tasks.Select((t, i) => new PlannedTask(Guid.NewGuid(), i, $"task {i}", null, null, null, false, null, null, t.Status, t.Run)).ToList(),
            State: state);

    private Task<CorrectionStatus> NextResult()
    {
        var result = new TaskCompletionSource<CorrectionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        _service.StatusChanged += s => { if (s.State != CorrectionState.Checking) result.TrySetResult(s); };
        return result.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private void RaisePlanChanged(PlanRecord plan) => RaiseField(_plans, typeof(PlanCoordinator), nameof(PlanCoordinator.PlanChanged), plan);

    private static void RaiseField(object target, Type type, string eventName, params object?[] args)
    {
        var field = type.GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"No backing field for {type.Name}.{eventName}.");
        (field.GetValue(target) as Delegate)?.DynamicInvoke(args);
    }

    private sealed class FakeDiagnostics : IDiagnosticsSource
    {
        public Dictionary<string, IReadOnlyList<WorkspaceDiagnostic>> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Exception? Fail { get; set; }

        public Task<DiagnosticsPayload> GetDiagnosticsAsync(DiagnosticsRequest request, CancellationToken ct = default)
        {
            if (Fail != null) return Task.FromException<DiagnosticsPayload>(Fail);
            var errors = request.FilePaths.SelectMany(f => Errors.TryGetValue(f, out var e) ? e : Array.Empty<WorkspaceDiagnostic>()).ToList();
            return Task.FromResult(new DiagnosticsPayload(errors));
        }
    }

    private sealed class FakePipeline : ICorrectionPipeline
    {
        public event Action<TaskStartInfo>? TaskStarting;
        public event Action<ChangeSet, string>? ChangeSetMaterialized;

        public bool IsGenerating { get; set; }
        public bool AcceptExecution { get; set; } = true;
        public List<string> Prompts { get; } = new();
        public List<PromptType> Types { get; } = new();

        public void RaiseTaskStarting(TaskStartInfo info) => TaskStarting?.Invoke(info);
        public void RaiseChangeSetMaterialized(ChangeSet changeSet, string notes) => ChangeSetMaterialized?.Invoke(changeSet, notes);

        public Task<bool> ExecuteAsync(string promptText, PromptType promptType)
        {
            if (!AcceptExecution) return Task.FromResult(false);
            Prompts.Add(promptText);
            Types.Add(promptType);
            return Task.FromResult(true);
        }
    }

    private sealed class NullLog : IDiagnosticsLogSink
    {
        public void AppendLog(string message) { }
    }

    /// <summary>Any interface: events are kept and can be raised, named getters answer, everything else returns a default.</summary>
    public class Stub : DispatchProxy
    {
        private readonly Dictionary<string, Delegate?> _events = new();
        public Dictionary<string, Func<object?>> Getters { get; } = new();
        public List<CorrectionStatus> Shown { get; } = new();

        public static T Of<T>() where T : class => DispatchProxy.Create<T, Stub>();

        public void Raise(string eventName, params object?[] args) =>
            (_events.GetValueOrDefault(eventName))?.DynamicInvoke(args);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(method);
            if (method.Name.StartsWith("add_", StringComparison.Ordinal))
            {
                var name = method.Name[4..];
                _events[name] = Delegate.Combine(_events.GetValueOrDefault(name), (Delegate?)args![0]);
                return null;
            }
            if (method.Name.StartsWith("remove_", StringComparison.Ordinal))
            {
                var name = method.Name[7..];
                _events[name] = Delegate.Remove(_events.GetValueOrDefault(name), (Delegate?)args![0]);
                return null;
            }
            if (method.Name == nameof(IStagingAreaCoordinator.ShowCorrection)) Shown.Add((CorrectionStatus)args![0]!);
            if (Getters.TryGetValue(method.Name, out var getter)) return getter();
            return DefaultOf(method.ReturnType);
        }

        private static object? DefaultOf(Type type)
        {
            if (type == typeof(void)) return null;
            if (type == typeof(Task)) return Task.CompletedTask;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var result = type.GetGenericArguments()[0];
                return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(result).Invoke(null, new[] { DefaultOf(result) });
            }
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }
}
