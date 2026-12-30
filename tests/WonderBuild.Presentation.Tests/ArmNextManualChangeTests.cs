using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;
using WonderBuild.Presentation.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The Arm Chain at a Manual change (code, by hand, code): it is shown and never armed, whatever "Arm the next change at
/// once" says, and the chain goes on once the user has done or rejected it.
/// </summary>
public sealed class ArmNextManualChangeTests : IDisposable
{
    private readonly FakeMutationStagingDispatcher _editor = new();
    private readonly StagingAreaCoordinatorViewModel _coord;
    private readonly IUserSettingsSource _settings;
    private readonly ArmChain _chain;
    private readonly ActiveArmingHudViewModel _hud;

    public ArmNextManualChangeTests()
    {
        var sp = PresentationHost.Create();
        _settings = sp.GetRequiredService<IUserSettingsSource>();
        _coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            new StagingSessions(new TaskStagingSessionFactory(_editor)),
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            _settings,
            stagingDispatcher: _editor);

        _coord.BuildInitialGraph(new ChangeSet("Moderate", "notes", false, "", Array.Empty<PlanChallenge>(), Array.Empty<PlanAlternative>(), new[]
        {
            new MutationTarget("m1", "src/A.cs", "d", "Run1", MutationAction.ReplaceSymbol, "void Run1()"),
            new MutationTarget("h1", "", "d", "combat.tscn", MutationAction.Manual, "", DependsOn: new[] { "m1" }),
            new MutationTarget("m2", "src/B.cs", "d", "Run2", MutationAction.ReplaceSymbol, "void Run2()", DependsOn: new[] { "h1" })
        }));
        foreach (string id in new[] { "m1", "h1", "m2" })
        {
            _coord.AcceptPayload(new MutationCodeResult(id, ReplacementCode: $"1. text of {id}", Succeeded: true));
        }

        _chain = new ArmChain(_coord.WorkflowEngine, _coord, _settings);
        _hud = new ActiveArmingHudViewModel(_coord.WorkflowEngine, new ImmediateUiDispatcher(), _settings, _coord, armChain: _chain);
    }

    public void Dispose()
    {
        _hud.Dispose();
        _chain.Dispose();
    }

    private MutationVertex Change(string id) => _coord.OrderedMutationQueue.OfType<MutationVertex>().Single(m => m.Id == id);

    private async Task ArmAndSaveTheFirstAsync()
    {
        await _coord.ArmNextAsync();
        var armed = _coord.CurrentlyArmedItem!;
        _coord.HandleMutationStatusEvent(new MutationStatusEventPayload(
            armed.Id.MutationId, MutationState.Applied, armed.FilePath, ArmSessionToken: armed.CurrentArmSessionToken));
        await _chain.Continuation;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_chain_shows_a_Manual_change_and_does_not_arm_it(bool armAtOnce)
    {
        _settings.Current.ArmNextChangeAtOnce = armAtOnce;

        await ArmAndSaveTheFirstAsync();

        Assert.Same(Change("h1"), _coord.NextToApply);
        Assert.True(Change("h1").IsOffered);
        Assert.Null(_coord.CurrentlyArmedItem);
        Assert.Equal(1, _editor.StageAndLocateCallCount); // m1 only
        Assert.True(_hud.IsNextReady);
        Assert.Contains("Show steps", _hud.NextActionText);
        Assert.Equal("Manual", _hud.NextFilePath);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Once_it_is_done_or_rejected_the_chain_arms_the_change_after_it(bool isDone)
    {
        _settings.Current.ArmNextChangeAtOnce = true;
        await ArmAndSaveTheFirstAsync();

        if (isDone) await _coord.MarkDoneMutationAsync(Change("h1").ScopedId);
        else await _coord.DiscardMutationAsync(Change("h1").ScopedId);
        await _chain.Continuation;

        // As after any rejected change, what needs it is armed with a warning.
        Assert.True(Change("m2").IsArmed);
        Assert.Equal(!isDone, Change("m2").ShowDiscardedPrerequisiteAlert);
        Assert.False(Change("h1").IsOffered);
    }

    [Fact]
    public async Task In_Inspection_Focus_1_to_9_mark_the_step_and_Space_never_marks_it_done()
    {
        var sp = PresentationHost.Create();
        using var modal = new InspectionFocusModalViewModel(_coord, new ImmediateUiDispatcher());
        var keys = new UserIntentRouter(modal, _hud,
            sp.GetRequiredService<PromptExecutionViewModel>(),
            sp.GetRequiredService<SessionHistoryViewModel>(),
            sp.GetRequiredService<ProblemsPillViewModel>());
        await _coord.MarkDoneMutationAsync(Change("m1").ScopedId);
        _coord.AcceptPayload(new MutationCodeResult("h1", ReplacementCode: "1. Open it.\n2. Add a Panel.\n3. Check: it shows.", Succeeded: true));
        var change = Change("h1");
        modal.EnterFocusModeFor(change);
        var shown = modal.InspectionFocusMutation!;
        Assert.True(shown.ShowsDone);
        Assert.False(shown.ShowsArmAndApply);

        Assert.True(keys.TryExecuteShortcut(new(AppKey.D2)));
        Assert.Equal(2, change.ResumeStep);
        Assert.Equal("step 2 of 3", change.Steps!.ProgressText);
        Assert.False(keys.TryExecuteShortcut(new(AppKey.D4))); // it has three
        Assert.Equal(2, change.ResumeStep);
        Assert.True(keys.TryExecuteShortcut(new(AppKey.D2)));
        Assert.Null(change.ResumeStep);

        keys.TryExecuteShortcut(new(AppKey.Space));
        Assert.False(change.IsApplied);
        Assert.True(keys.TryExecuteShortcut(new(AppKey.M)));
        Assert.True(change.IsApplied);
    }

    [Fact]
    public void In_Inspection_Focus_the_digits_do_nothing_on_a_code_change()
    {
        var sp = PresentationHost.Create();
        using var modal = new InspectionFocusModalViewModel(_coord, new ImmediateUiDispatcher());
        var keys = new UserIntentRouter(modal, _hud,
            sp.GetRequiredService<PromptExecutionViewModel>(),
            sp.GetRequiredService<SessionHistoryViewModel>(),
            sp.GetRequiredService<ProblemsPillViewModel>());
        modal.EnterFocusModeFor(Change("m1"));

        Assert.False(keys.TryExecuteShortcut(new(AppKey.D1)));
        Assert.True(modal.InspectionFocusMutation!.ShowsArmAndApply);
        Assert.False(modal.InspectionFocusMutation.ShowsDone);
    }

    [Fact]
    public async Task Arm_next_opens_its_card_and_says_what_to_do()
    {
        await _coord.MarkDoneMutationAsync(Change("m1").ScopedId);
        var change = Change("h1");
        change.IsDetailExpanded = false;
        Assert.False(change.ShowsCompactArm);
        var root = _coord.StagingGraph!.Vertices.OfType<ChangeSetRootVertex>().Single();
        Assert.Contains("Show next", root.ArmNextButtonText);

        Assert.False(await _coord.ArmNextAsync());

        Assert.True(change.ShowsDetail);
        Assert.Null(_coord.CurrentlyArmedItem);
        Assert.Equal(0, _editor.StageAndLocateCallCount);
    }
}
