using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Common;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// Arm &amp; Locate without Inspection Focus: Arm next (Ctrl+Shift+Space, the root card's button, the HUD) arms the
/// task's next change and the graph marks it Next. Once the armed change is applied the chain arms the one after it with
/// the editor left behind the app, which comes forward to show it; Arm next (Space in Inspection Focus) goes to it.
/// </summary>
public sealed class ArmNextTests : System.IDisposable
{
    private readonly ImmediateUiDispatcher _ui = new();
    private readonly FakeMutationStagingDispatcher _editor = new();
    private readonly StagingAreaCoordinatorViewModel _coord;
    private readonly InspectionFocusModalViewModel _modal;
    private readonly ArmChain _chain;
    private readonly WonderBuild.Core.Configuration.IUserSettingsSource _settings;
    private readonly ActiveArmingHudViewModel _hud;
    private readonly UserIntentRouter _keys;

    public ArmNextTests()
    {
        var sp = PresentationHost.Create();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(_editor));
        _coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(),
            stagingDispatcher: _editor);
        _modal = new InspectionFocusModalViewModel(_coord, _ui);

        _coord.AcceptPayload(new TaskOutlineSchema(targetChanges: new[]
        {
            new TargetChangeItem("m1", "src/A.cs", "d", "Run1", MutationAction.ReplaceSymbol, "void Run1()"),
            new TargetChangeItem("m2", "src/A.cs", "d", "Run2", MutationAction.ReplaceSymbol, "void Run2()"),
            new TargetChangeItem("m3", "src/B.cs", "d", "Run3", MutationAction.ReplaceSymbol, "void Run3()")
        }));

        // m3's code has not arrived: it cannot be armed until LoadCode("m3").
        LoadCode("m1");
        LoadCode("m2");

        _settings = sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>();
        _settings.Current.ArmNextChangeAtOnce = true; // most tests here are about the chain arming; one turns it off
        _chain = new ArmChain(_coord.WorkflowEngine, _coord, _settings);
        _hud = new ActiveArmingHudViewModel(_coord.WorkflowEngine, _ui, sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>(), _coord, _modal, _chain);
        _keys = new UserIntentRouter(_modal, _hud,
            sp.GetRequiredService<PromptExecutionViewModel>(),
            sp.GetRequiredService<SessionHistoryViewModel>(),
            sp.GetRequiredService<ProblemsPillViewModel>());
    }

    public void Dispose()
    {
        _hud.Dispose();
        _chain.Dispose();
        _modal.Dispose();
    }

    private void LoadCode(string id) =>
        _coord.AcceptPayload(new MutationCodeResult(id, ReplacementCode: $"void {id}() {{ }}", Succeeded: true));

    private MutationVertex Change(string id) => _coord.OrderedMutationQueue.Single(m => m.Id == id);

    private ChangeSetRootVertex Root => _coord.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();

    /// <summary>The editor reports the armed change saved, as Hands does; then whatever the chain arms next.</summary>
    private async Task SaveArmedAsync()
    {
        var armed = _coord.CurrentlyArmedItem!;
        _coord.HandleMutationStatusEvent(new MutationStatusEventPayload(
            armed.Id.MutationId, MutationState.Applied, armed.FilePath, ArmSessionToken: armed.CurrentArmSessionToken));
        await _chain.Continuation;
    }

    [Fact]
    public void ALoadedTask_MarksItsFirstChangeNext_AndTheRootOffersArmNext()
    {
        Assert.Same(Change("m1"), _coord.NextToApply);
        Assert.True(Change("m1").IsNextToApply);
        Assert.False(Change("m2").IsNextToApply);

        Assert.True(Root.CanArmNext);
        Assert.Equal("Run1", Root.NextToApplySymbol);
        Assert.Contains("3 left", Root.ArmNextButtonText);
    }

    /// <summary>The Next card keeps the size the user left it at: collapsed, it carries Arm in its header.</summary>
    [Fact]
    public void TheNextCard_KeepsItsExpandedState_AndOffersArmWhileCollapsed()
    {
        var next = Change("m1");
        next.IsDetailExpanded = false;

        Assert.False(next.ShowsDetail);
        Assert.True(next.ShowsCompactArm);
        Assert.False(Change("m2").ShowsCompactArm);

        next.IsDetailExpanded = true;

        Assert.True(next.ShowsDetail);
        Assert.False(next.ShowsCompactArm);
    }

    [Fact]
    public async Task ArmNext_ArmsTheNextChange_AndTheMarkMovesPastTheArmedOne()
    {
        await _coord.ArmNextAsync();

        Assert.True(Change("m1").IsArmed);
        Assert.False(Change("m1").IsNextToApply);
        Assert.Same(Change("m2"), _coord.NextToApply);
        Assert.True(_hud.IsArmed);
        Assert.True(_chain.IsActive);
    }

    [Fact]
    public async Task AfterASave_TheChainArmsTheNextChange_LeavingTheEditorBehindTheApp()
    {
        await _coord.ArmNextAsync();
        Assert.True(_editor.LastLocateBroughtEditorForward);

        await SaveArmedAsync();

        Assert.Equal(MutationState.Applied, Change("m1").State);
        Assert.True(Change("m2").IsArmed);
        Assert.False(_editor.LastLocateBroughtEditorForward);
        Assert.True(_hud.IsArmed);
        Assert.False(_hud.IsNextReady);
        Assert.Contains("2 left", Root.ArmNextButtonText);
        Assert.False(Root.CanArmNext);
    }

    [Fact]
    public async Task WithArmAtOnceOff_TheNextChangeIsOnlyShown_UntilArmNext()
    {
        _settings.Current.ArmNextChangeAtOnce = false;
        Assert.False(new WonderBuild.Core.Configuration.UserSettings().ArmNextChangeAtOnce); // off by default

        await _coord.ArmNextAsync();
        await SaveArmedAsync();
        await _chain.Continuation;

        Assert.Equal(MutationState.Applied, Change("m1").State);
        Assert.False(Change("m2").IsArmed); // no selection, no clipboard: nothing was sent to the editor
        Assert.True(_chain.AwaitsArm);
        Assert.True(_hud.IsNextReady); // the HUD offers Arm next

        await _coord.ArmNextAsync(); // Space
        Assert.True(Change("m2").IsArmed);
        Assert.True(_editor.LastLocateBroughtEditorForward);
    }

    /// <summary>
    /// The chain's arm runs after a yield; a session switch (which ends the chain) in between must not let it arm the
    /// change that is next by then.
    /// </summary>
    [Fact]
    public async Task AChainEndedBeforeItsDeferredArmRuns_ArmsNothing()
    {
        await _coord.ArmNextAsync();
        var queue = new QueuedSynchronizationContext();

        queue.Run(() =>
        {
            var armed = _coord.CurrentlyArmedItem!;
            _coord.HandleMutationStatusEvent(new MutationStatusEventPayload(
                armed.Id.MutationId, MutationState.Applied, armed.FilePath, ArmSessionToken: armed.CurrentArmSessionToken));
        });
        _chain.Stop(); // what SelectedSessionChanged does, before the deferred arm gets to run
        await queue.DrainUntilAsync(_chain.Continuation);

        Assert.False(Change("m2").IsArmed);
        Assert.Null(_coord.CurrentlyArmedItem);
        Assert.False(_chain.IsActive);
    }

    /// <summary>
    /// A deferred arm dropped because the user armed another change meanwhile must not clear the pending flag of the
    /// chain's newer arm: Arm next would show as needed while the chain is about to arm the next change itself.
    /// </summary>
    [Fact]
    public async Task AStaleDeferredArm_LeavesTheNewerArmPending()
    {
        LoadCode("m3");
        await _coord.ArmNextAsync();
        var queue = new QueuedSynchronizationContext();

        queue.Run(() => ApplyArmed()); // m1 applied: arm #1 is deferred
        await _coord.ArmNextAsync();    // the user arms m2 before it runs
        queue.Run(() => ApplyArmed()); // m2 applied: arm #2 is deferred

        queue.RunNext(); // arm #1 runs and is dropped (a newer arm came)
        Assert.False(_chain.AwaitsArm);

        await queue.DrainUntilAsync(_chain.Continuation);
        Assert.True(Change("m3").IsArmed);
    }

    /// <summary>The chain disposed while its arm of the next change is in the editor: that arm raises nothing after.</summary>
    [Fact]
    public async Task AChainDisposedWhileItsArmRuns_RaisesNoChanged()
    {
        await _coord.ArmNextAsync();
        var locate = new TaskCompletionSource();
        _editor.StageAndLocateGate = () => locate.Task;
        var queue = new QueuedSynchronizationContext();
        queue.Run(() => ApplyArmed());
        queue.RunNext(); // the arm of m2 is now in the editor
        int raised = 0;
        _chain.Changed += () => raised++;

        _chain.Dispose();
        locate.SetResult();
        await queue.DrainUntilAsync(_chain.Continuation);

        Assert.Equal(0, raised);
    }

    private void ApplyArmed()
    {
        var armed = _coord.CurrentlyArmedItem!;
        _coord.HandleMutationStatusEvent(new MutationStatusEventPayload(
            armed.Id.MutationId, MutationState.Applied, armed.FilePath, ArmSessionToken: armed.CurrentArmSessionToken));
    }

    /// <summary>Holds posted continuations until drained, so a test can act between a post and its run.</summary>
    private sealed class QueuedSynchronizationContext : System.Threading.SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(System.Threading.SendOrPostCallback, object?)> _posted = new();

        public override void Post(System.Threading.SendOrPostCallback d, object? state) => _posted.Enqueue((d, state));

        public void Run(System.Action action)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { action(); }
            finally { SetSynchronizationContext(previous); }
        }

        public void RunNext()
        {
            Assert.True(_posted.TryDequeue(out var item), "Nothing was posted.");
            Run(() => item.Item1(item.Item2));
        }

        public async Task DrainUntilAsync(Task task)
        {
            var deadline = System.DateTime.UtcNow.AddSeconds(30);
            while (!task.IsCompleted && System.DateTime.UtcNow < deadline)
            {
                while (_posted.TryDequeue(out var item)) Run(() => item.Item1(item.Item2));
                await Task.Delay(10);
            }
            await task.WaitAsync(System.TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>After reading the armed change in the app, Arm next takes the user to it in the editor.</summary>
    [Fact]
    public async Task ArmNext_WhileAChangeIsArmed_GoesToIt()
    {
        LoadCode("m3");
        await _coord.ArmNextAsync();
        await SaveArmedAsync();
        int locates = _editor.StageAndLocateCallCount;

        _hud.ArmNextCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(locates + 1, _editor.StageAndLocateCallCount);
        Assert.True(_editor.LastLocateBroughtEditorForward);
        Assert.True(Change("m2").IsArmed);
        Assert.False(Change("m3").IsArmed);
    }

    /// <summary>The armed card shows its code and buttons, then goes back to the state the user left it in.</summary>
    [Fact]
    public async Task TheArmedCard_IsExpanded_AndReturnsToItsStateAfterward()
    {
        var change = Change("m1");
        change.IsDetailExpanded = false;

        await _coord.ArmNextAsync();
        Assert.True(change.ShowsDetail);
        Assert.False(change.IsDetailExpanded);

        await SaveArmedAsync();
        Assert.False(change.ShowsDetail);
    }

    [Fact]
    public async Task ArmingAnyCardOutsideInspectionFocus_StartsTheChain_FromThatCard()
    {
        LoadCode("m3");
        await _coord.ArmMutationAsync(Change("m2").ScopedId);
        await SaveArmedAsync();

        Assert.True(Change("m3").IsArmed);

        await SaveArmedAsync();

        Assert.True(Change("m1").IsArmed);
    }

    [Fact]
    public async Task MarkDone_OrReject_OnTheArmedChange_AlsoContinues()
    {
        LoadCode("m3");
        await _coord.ArmNextAsync();

        await _coord.MarkDoneMutationAsync(Change("m1").ScopedId);
        await _chain.Continuation;
        Assert.True(Change("m2").IsArmed);

        await _coord.DiscardMutationAsync(Change("m2").ScopedId);
        await _chain.Continuation;
        Assert.True(Change("m2").IsRejected);
        Assert.True(Change("m3").IsArmed);
    }

    [Fact]
    public async Task Disarming_EndsTheChain_ButArmNextStillWorks()
    {
        await _coord.ArmNextAsync();
        await _coord.DisarmMutationAsync();

        Assert.False(_chain.IsActive);
        Assert.False(_hud.IsShown);
        Assert.True(_hud.ArmNextCommand.CanExecute(null));
    }

    /// <summary>Inspection Focus chains too: after the save it shows the next change, which the chain armed.</summary>
    [Fact]
    public async Task InInspectionFocus_TheChainArmsTheChangeItShowsNext()
    {
        _modal.EnterFocusModeFor(Change("m1"));
        await _modal.ExecuteLocateAndCopyAsync();
        await SaveArmedAsync();

        Assert.Same(Change("m2"), _modal.InspectionFocusMutation?.Vertex);
        Assert.True(Change("m2").IsArmed);
        Assert.False(_editor.LastLocateBroughtEditorForward);

        // Space on the change the chain armed takes the user to it in the editor.
        int locates = _editor.StageAndLocateCallCount;
        await _modal.ExecuteLocateAndCopyAsync();
        Assert.Equal(locates + 1, _editor.StageAndLocateCallCount);
        Assert.True(_editor.LastLocateBroughtEditorForward);
        Assert.True(Change("m2").IsArmed);

        _modal.ExitFocusMode();
        Assert.True(_chain.IsActive);
    }

    /// <summary>The next change could not be armed (its code is still loading): the app offers Arm next instead.</summary>
    [Fact]
    public async Task WhenTheNextChangeCannotBeArmed_TheHudOffersArmNext()
    {
        await _coord.ArmMutationAsync(Change("m2").ScopedId);
        await SaveArmedAsync();

        Assert.Null(_coord.CurrentlyArmedItem);
        Assert.True(_chain.AwaitsArm);
        Assert.True(_hud.IsNextReady);
        Assert.Equal("Run3", _hud.NextTargetSymbol);

        _hud.DismissNextCommand.Execute(null);

        Assert.False(_chain.IsActive);
        Assert.False(_hud.IsShown);
    }

    /// <summary>On the graph the armed change takes Inspect's keys: Space goes to it in the editor, D disarms, M marks it done, X rejects it.</summary>
    [Fact]
    public async Task OnTheGraph_SpaceGoesToTheArmedChange_AsInInspect()
    {
        Assert.False(_keys.TryExecuteShortcut(new(AppKey.Space)));

        await _coord.ArmNextAsync();
        await SaveArmedAsync();
        int locates = _editor.StageAndLocateCallCount;

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.Space)));
        await Task.Yield();

        Assert.Equal(locates + 1, _editor.StageAndLocateCallCount);
        Assert.True(_editor.LastLocateBroughtEditorForward);
        Assert.True(Change("m2").IsArmed);
    }

    [Fact]
    public async Task OnTheGraph_TheArmedChangesKeys_LeaveTypingToATextField()
    {
        await _coord.ArmNextAsync();
        int locates = _editor.StageAndLocateCallCount;

        foreach (var key in new[] { AppKey.Space, AppKey.D, AppKey.M, AppKey.X, AppKey.Delete, AppKey.S })
            Assert.False(_keys.TryExecuteShortcut(new(key), textFieldFocused: true));

        Assert.Equal(locates, _editor.StageAndLocateCallCount);
        Assert.True(Change("m1").IsArmed);
        // Ctrl+Shift+Space is not typing: it still works from the prompt.
        Assert.True(_keys.TryExecuteShortcut(new(AppKey.Space, KeyModifier.Ctrl | KeyModifier.Shift), textFieldFocused: true));
    }

    [Fact]
    public async Task OnTheGraph_M_MarksTheArmedChangeDone_AndTheChainArmsTheNext()
    {
        await _coord.ArmNextAsync();

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.M)));
        await Task.Yield();
        await _chain.Continuation;

        Assert.Equal(MutationState.Applied, Change("m1").State);
        Assert.True(Change("m2").IsArmed);
    }

    [Fact]
    public async Task OnTheGraph_X_RejectsTheArmedChange_AndD_Disarms()
    {
        LoadCode("m3");
        await _coord.ArmNextAsync();

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.X)));
        await Task.Yield();
        await _chain.Continuation;
        Assert.True(Change("m1").IsRejected);
        Assert.True(Change("m2").IsArmed);

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.D)));
        await Task.Yield();
        Assert.Null(_coord.CurrentlyArmedItem);
        Assert.False(_chain.IsActive);
        Assert.False(_keys.TryExecuteShortcut(new(AppKey.Space)));
    }

    /// <summary>When the chain could not arm the next change, Space arms it, as the HUD's Arm next does.</summary>
    [Fact]
    public async Task OnTheGraph_SpaceArmsTheChangeTheHudOffers()
    {
        await _coord.ArmMutationAsync(Change("m2").ScopedId);
        await SaveArmedAsync();
        Assert.True(_hud.IsNextReady);
        LoadCode("m3");

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.Space)));
        await Task.Yield();

        Assert.True(Change("m3").IsArmed);
    }

    /// <summary>The footer names the change after the one shown: the one the Arm Chain arms once this one is applied.</summary>
    [Fact]
    public async Task InspectionFocus_NamesTheNextChange_AndTheLastOne()
    {
        _modal.EnterFocusModeFor(Change("m2"));
        Assert.Equal("Next: Run3 · B.cs", _modal.InspectionFocusMutation?.NextUpText);

        LoadCode("m3");
        await _coord.ArmNextAsync();
        await SaveArmedAsync();
        await SaveArmedAsync();
        _modal.EnterFocusModeFor(Change("m3"));

        Assert.Equal("Last open change", _modal.InspectionFocusMutation?.NextUpText);
    }

    /// <summary>
    /// Without a plan the completion card says every change is applied, or handled when some were not, and counts what
    /// happened to them; it names no next task.
    /// </summary>
    [Fact]
    public void InspectionFocus_CompletionCard_WithoutAPlan_CountsWhatHappened()
    {
        _modal.EnterFocusModeFor(Change("m1"));
        Change("m1").State = MutationState.Applied;
        Change("m2").State = MutationState.Applied;
        Change("m3").IsRejected = true;
        _modal.AllIsDone();

        Assert.True(_modal.IsAllDone);
        Assert.Equal(InspectionFocusModalViewModel.AllChangesHandledText, _modal.AllDoneText);
        Assert.Equal("2 applied · 1 rejected · 1 file", _modal.AllDoneSummary);
        Assert.False(_modal.HasAllDoneNext);
        Assert.False(_modal.IsPlanDone);

        Change("m3").IsRejected = false;
        Change("m3").State = MutationState.Applied;
        _modal.AllIsDone();

        Assert.Equal(InspectionFocusModalViewModel.AllChangesAppliedText, _modal.AllDoneText);
        Assert.Equal("3 applied · 2 files", _modal.AllDoneSummary);
    }

    /// <summary>The card stays until the user acts: the change keys do nothing, Esc closes it.</summary>
    [Fact]
    public void InspectionFocus_CompletionCard_OnlyEscAndContinueAct()
    {
        _modal.EnterFocusModeFor(Change("m1"));
        _modal.AllIsDone();

        Assert.False(_keys.TryExecuteShortcut(new(AppKey.Space)));
        Assert.False(_keys.TryExecuteShortcut(new(AppKey.D)));
        Assert.False(_keys.TryExecuteShortcut(new(AppKey.Right)));
        Assert.True(_modal.IsAllDone);

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.Escape)));
        Assert.False(_modal.IsAllDone);
        Assert.False(_modal.IsFocusModeActive);
    }

    [Fact]
    public void CompletionCard_ForAPlanTask_NamesTheNextOpenTask_OrThePlanDone()
    {
        var first = new PlanTask(1, "Store", settled: true);
        var second = new PlanTask(2, "Use it");
        var third = new PlanTask(3, "Wire it");
        var tasks = new IPlanTaskNode[] { first, second, third };

        Assert.Equal(("✓ Task 2/3 done", third, false), Describe(second, 3, tasks));
        // The last task by number with an earlier one still open: that one is next.
        Assert.Equal(("✓ Task 3/3 done", second, false), Describe(third, 3, tasks));

        var allSettled = new IPlanTaskNode[] { first, new PlanTask(2, "Use it", settled: true), third };
        Assert.Equal(("✓ Plan done · all 3 tasks", null, true), Describe(third, 3, allSettled));
        Assert.Equal(("✓ Plan done", null, true), Describe(first, 1, new IPlanTaskNode[] { first }));

        static (string, IPlanTaskNode?, bool) Describe(IPlanTaskNode done, int count, IPlanTaskNode[] all) =>
            InspectionFocusModalViewModel.DescribePlanStep(done, count, all);
    }

    private sealed class PlanTask : IPlanTaskNode
    {
        public PlanTask(int number, string title, bool settled = false) => (Number, Title, HasSettledRun) = (number, title, settled);

        public System.Guid Id { get; } = System.Guid.NewGuid();
        public int Number { get; }
        public string Title { get; }
        public System.Collections.Generic.IReadOnlyList<System.Guid> NeedIds { get; } = System.Array.Empty<System.Guid>();
        public System.Guid? TaskRecordId => null;
        public bool IsActive => false;
        public bool HasSettledRun { get; }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }
    }

    /// <summary>
    /// Before/After (B) shows the anchor beside the new code as a diff; only for a change whose anchor is the old code
    /// (a Replace block), not a Replace symbol (its anchor is the declaration line).
    /// </summary>
    [Fact]
    public void InspectionFocus_BeforeAfter_TogglesOnlyForAChangeWhoseAnchorIsTheOldCode()
    {
        var change = Change("m1");
        change.Action = MutationAction.ReplaceSymbol;
        change.SearchAnchor = "void Run1()";
        _modal.EnterFocusModeFor(change);
        Assert.False(_keys.TryExecuteShortcut(new(AppKey.B)));

        change.Action = MutationAction.ReplaceBlock;
        change.SearchAnchor = "Run(1);";
        _modal.EnterFocusModeFor(change);
        Assert.True(_keys.TryExecuteShortcut(new(AppKey.B)));
        Assert.True(_modal.IsBeforeShown);
        Assert.True(_modal.InspectionFocusMutation!.BeforeAfterDiff.HasChanges);

        Assert.True(_keys.TryExecuteShortcut(new(AppKey.B)));
        Assert.False(_modal.IsBeforeShown);
    }

    /// <summary>
    /// Before Arm &amp; Locate, opening a Replace symbol asks the editor quietly for the code it would replace, so
    /// Before/After shows at once; an applied change is never asked (its file already holds the new code).
    /// </summary>
    [Fact]
    public async Task InspectionFocus_BeforeAfter_ReadsAReplaceSymbolsCodeFromTheEditorBeforeItIsArmed()
    {
        var change = Change("m1");
        change.Action = MutationAction.ReplaceSymbol;
        change.SearchAnchor = "void Run1()";
        change.ReplacementCode = "void Run1() { Run(2); }";
        _editor.ReadReplacedText = "void Run1() { Run(1); }";

        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        change.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MutationVertex.ReplacedText) && change.ReplacedText != null) read.TrySetResult();
        };
        _modal.EnterFocusModeFor(change);
        await read.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("void Run1() { Run(1); }", change.ReplacedText);
        Assert.True(_modal.InspectionFocusMutation!.OffersBeforeAfter);
        Assert.Equal(MutationAction.ReplaceSymbol, Assert.Single(_editor.ReadReplacedTextItems).Action);

        var applied = Change("m2");
        applied.Action = MutationAction.ReplaceSymbol;
        applied.State = MutationState.Applied;
        _modal.EnterFocusModeFor(applied);
        Assert.Single(_editor.ReadReplacedTextItems); // not asked: an applied change returns before the editor is asked
        Assert.Null(applied.ReplacedText);
    }

    /// <summary>
    /// Once the editor located or applied a Replace symbol, the code it replaced is known: Before/After shows it beside
    /// the new code, and the change keeps it in history.
    /// </summary>
    [Fact]
    public void InspectionFocus_BeforeAfter_ShowsAReplaceSymbolsCodeAsTheEditorFoundIt()
    {
        var change = Change("m1");
        change.Action = MutationAction.ReplaceSymbol;
        change.SearchAnchor = "void Run1()";
        change.ReplacementCode = "void Run1() { Run(2); }";
        _modal.EnterFocusModeFor(change);
        Assert.False(_modal.InspectionFocusMutation!.OffersBeforeAfter);

        change.ReplacedText = "void Run1() { Run(1); }";

        Assert.True(_modal.InspectionFocusMutation!.OffersBeforeAfter);
        Assert.True(_keys.TryExecuteShortcut(new(AppKey.B)));
        var diff = _modal.InspectionFocusMutation!.BeforeAfterDiff;
        Assert.True(diff.HasChanges);

        var overlay = change.ToOverlay();
        Assert.Equal("void Run1() { Run(1); }", overlay.ReplacedText);
        var restored = new MutationVertex { Id = "m9", FilePath = "src/A.cs", TargetSymbol = "Run1" };
        MutationOverlayMapper.ApplyOverlayToVertex(overlay, restored);
        Assert.Equal("void Run1() { Run(1); }", restored.ReplacedText);
        Assert.Equal("void Run1() { Run(1); }", restored.ToDomainItem(0).ReplacedText);
    }

    [Fact]
    public void InspectionFocus_ShowsWhichChangeOfHowMany_WithoutAPlan()
    {
        _modal.EnterFocusModeFor(Change("m2"));

        Assert.Equal("Change 2/3", _modal.InspectionFocusMutation?.PositionText);
    }

    /// <summary>The chain arms with the app in front: the graph brings that card into view, as Inspection Focus shows it.</summary>
    [Fact]
    public async Task TheCardTheChainArms_IsBroughtIntoView_ButNotOneArmedWithTheEditorForward()
    {
        var located = new System.Collections.Generic.List<IStagingVertex>();
        var graph = (StagingGraph)_coord.StagingGraph!;
        graph.LocateRequested += located.AddRange;

        await _coord.ArmNextAsync();
        Assert.Empty(located);

        await SaveArmedAsync();

        Assert.Equal(new IStagingVertex[] { Change("m2") }, located);
    }

    /// <summary>With "arm at once" off, a save shows the next change on the graph as Inspection Focus does: to read before Space.</summary>
    [Fact]
    public async Task WithArmAtOnceOff_ASaveOpensTheNextCard_InView_WithoutTouchingTheEditor()
    {
        _settings.Current.ArmNextChangeAtOnce = false;
        var located = new System.Collections.Generic.List<IStagingVertex>();
        ((StagingGraph)_coord.StagingGraph!).LocateRequested += located.AddRange;
        var next = Change("m2");
        next.IsDetailExpanded = false;
        await _coord.ArmNextAsync();
        Assert.False(next.IsOffered);

        await SaveArmedAsync();

        Assert.True(next.IsOffered);
        Assert.True(next.ShowsDetail);
        Assert.False(next.IsArmed);
        Assert.Equal(new IStagingVertex[] { next }, located); // once, however often the strip refreshes

        bool closed = false;
        next.PropertyChanged += (_, _) => closed |= !next.ShowsDetail;
        await _coord.ArmNextAsync(); // Space

        Assert.True(next.IsArmed);
        Assert.False(next.IsOffered);
        Assert.False(closed); // the card stays open while the offer turns into the arm
    }

    [Fact]
    public async Task ADismissedOffer_LeavesTheCardAsTheUserHadIt()
    {
        _settings.Current.ArmNextChangeAtOnce = false;
        Change("m2").IsDetailExpanded = false;
        await _coord.ArmNextAsync();
        await SaveArmedAsync();

        _hud.DismissNextCommand.Execute(null);

        Assert.False(Change("m2").IsOffered);
        Assert.False(Change("m2").ShowsDetail);
    }

    [Fact]
    public async Task InInspectionFocus_NoCardIsOffered_UntilItIsLeft()
    {
        _settings.Current.ArmNextChangeAtOnce = false;
        await _coord.ArmNextAsync();
        _modal.EnterFocusModeFor(Change("m1"));
        await SaveArmedAsync();
        Assert.False(Change("m2").IsOffered); // Inspect shows it itself

        _modal.ExitFocusModeCommand.Execute(null);

        Assert.True(Change("m2").IsOffered);
    }

    /// <summary>Ctrl+Space starts where Arm next does: after the change armed or applied last, not at the top of the queue.</summary>
    [Fact]
    public async Task InspectionFocus_StartsOnTheChangeArmNextWouldArm()
    {
        await _coord.ArmNextAsync();
        await _coord.DisarmMutationAsync();
        Assert.Same(Change("m2"), _coord.NextToApply);

        await _modal.FocusFirstAvailableMutationAsync();

        Assert.Same(Change("m2"), _modal.InspectionFocusMutation?.Vertex);
    }

    [Fact]
    public async Task WhenTheLastChangeIsApplied_TheChainEnds()
    {
        LoadCode("m3");
        await _coord.ArmNextAsync();
        for (int i = 0; i < 3; i++) await SaveArmedAsync();

        Assert.Null(_coord.NextToApply);
        Assert.Null(_coord.CurrentlyArmedItem);
        Assert.False(_chain.IsActive);
        Assert.False(Root.CanArmNext);
        Assert.False(_hud.IsShown);
        Assert.False(await _coord.ArmNextAsync());
    }
}
