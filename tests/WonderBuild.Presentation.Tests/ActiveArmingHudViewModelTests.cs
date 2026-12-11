using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using System;
using System.IO;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public sealed class ActiveArmingHudViewModelTests
{
    private static MutationItemState CreateItem(
        string id,
        MutationAction action = MutationAction.ReplaceSymbol,
        string? anchor = "int count = 0;\nreturn count;",
        string? filePath = "c:\\dev\\app\\Worker.cs")
    {
        return new MutationItemState
        {
            Id = ScopedMutationId.Direct(id),
            FilePath = filePath ?? "Worker.cs",
            Action = action,
            TargetSymbol = $"Process_{id}",
            Anchor = anchor ?? string.Empty,
            ReplacementCode = "int count = 1;"
        };
    }

    private static void AssertUnarmed(ActiveArmingHudViewModel hud)
    {
        Assert.False(hud.IsArmed);
        Assert.Empty(hud.ArmedTargetSymbol);
        Assert.Empty(hud.ArmedFilePath);
        Assert.Empty(hud.ActionBadgeText);
        Assert.Empty(hud.AnchorPreviewLine);

        Assert.False(hud.DisarmCommand.CanExecute(null));
        Assert.False(hud.LocateAgainCommand.CanExecute(null));
        Assert.False(hud.MarkDoneCommand.CanExecute(null));
        Assert.False(hud.DiscardCommand.CanExecute(null));
    }

    [Fact]
    public async Task ArmedItemChanged_UpdatesPropertiesAndEnablesCommands()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var uiDispatcher = new ImmediateUiDispatcher();
        using var hud = new ActiveArmingHudViewModel(engine, uiDispatcher, TestSettings.NewManager());

        var item = CreateItem("m1", filePath: Path.Combine(Path.GetTempPath(), "Projects", "Engine.cs"), anchor: "  void Execute() \n  { }");
        engine.InitializeChangeSet(new[] { item });

        await engine.ArmAsync(item.Id);

        Assert.True(hud.IsArmed);
        Assert.Equal("Process_m1", hud.ArmedTargetSymbol);
        Assert.Equal("Engine.cs", hud.ArmedFilePath);
        Assert.Equal("void Execute()", hud.AnchorPreviewLine);
        Assert.Equal("☉ Replace symbol", hud.ActionBadgeText);

        Assert.True(hud.DisarmCommand.CanExecute(null));
        Assert.True(hud.LocateAgainCommand.CanExecute(null));
        Assert.True(hud.MarkDoneCommand.CanExecute(null));
        Assert.True(hud.DiscardCommand.CanExecute(null));
    }

    [Fact]
    public async Task Disarm_ReturnsHudFromItsInitialStateBackToUnarmed()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var uiDispatcher = new ImmediateUiDispatcher();
        using var hud = new ActiveArmingHudViewModel(engine, uiDispatcher, TestSettings.NewManager());
        AssertUnarmed(hud);

        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });
        await engine.ArmAsync(item.Id);
        Assert.True(hud.IsArmed);

        await engine.DisarmAsync();

        AssertUnarmed(hud);
    }

    [Fact]
    public async Task Commands_ExecuteMatchingOperationsOnWorkflowEngine()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var uiDispatcher = new ImmediateUiDispatcher();
        using var hud = new ActiveArmingHudViewModel(engine, uiDispatcher, TestSettings.NewManager());

        var item1 = CreateItem("m1");
        var item2 = CreateItem("m2");
        engine.InitializeChangeSet(new[] { item1, item2 });

        // 1. LocateAgain
        await engine.ArmAsync(item1.Id);
        Assert.Equal(1, dispatcher.StageAndLocateCallCount);
        hud.LocateAgainCommand.Execute(null);
        Assert.Equal(2, dispatcher.StageAndLocateCallCount);

        // 2. Disarm
        hud.DisarmCommand.Execute(null);
        Assert.False(hud.IsArmed);
        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Ready, engine.Items[0].State);

        // 3. MarkDone
        await engine.ArmAsync(item1.Id);
        hud.MarkDoneCommand.Execute(null);
        Assert.False(hud.IsArmed);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);

        // 4. Discard
        await engine.ArmAsync(item2.Id);
        hud.DiscardCommand.Execute(null);
        Assert.False(hud.IsArmed);
        Assert.Equal(MutationLifecycleState.Discarded, engine.Items[1].State);
    }

    [Fact]
    public async Task Dispose_UnsubscribesFromArmedItemChanged()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var uiDispatcher = new ImmediateUiDispatcher();
        var hud = new ActiveArmingHudViewModel(engine, uiDispatcher, TestSettings.NewManager());

        hud.Dispose();

        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });
        await engine.ArmAsync(item.Id);

        // Disposed HUD should not receive the update
        Assert.False(hud.IsArmed);
    }

    [Fact]
    public async Task CoordinatorWiredHud_InspectDisarmAndDiscard_SyncGraphAndFocusModal()
    {
        var sp = PresentationHost.Create();
        var sessions = new StagingSessions(new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()));
        var coord = new StagingAreaCoordinatorViewModel(
            sp.GetRequiredService<IUiDispatcher>(),
            sessions,
            sp.GetRequiredService<IStagingGraphBuilder>(),
            sp.GetRequiredService<IStagingBranchSynthesisService>(),
            sp.GetRequiredService<IAgentProfileProvider>(),
            sp.GetRequiredService<IClipboardService>(),
            sp.GetRequiredService<ICodeHighlightingService>(),
            sp.GetRequiredService<WonderBuild.Core.Configuration.IUserSettingsSource>());
        var uiDispatcher = new ImmediateUiDispatcher();
        using var modal = new InspectionFocusModalViewModel(coord, uiDispatcher);

        coord.AcceptPayload(new WonderBuild.Core.Orchestration.Schemas.TaskOutlineSchema(
            targetChanges: new[]
            {
                new WonderBuild.Core.Orchestration.Schemas.TargetChangeItem("m1", "src/A.cs", "d", "Run1", MutationAction.ReplaceSymbol, "void Run1()"),
                new WonderBuild.Core.Orchestration.Schemas.TargetChangeItem("m2", "src/A.cs", "d", "Run2", MutationAction.ReplaceSymbol, "void Run2()")
            }));
        coord.AcceptPayload(new WonderBuild.Core.Orchestration.Schemas.MutationCodeResult("m1", ReplacementCode: "void Run1() { }", Succeeded: true));
        coord.AcceptPayload(new WonderBuild.Core.Orchestration.Schemas.MutationCodeResult("m2", ReplacementCode: "void Run2() { }", Succeeded: true));

        using var hud = new ActiveArmingHudViewModel(coord.WorkflowEngine, uiDispatcher, sp.GetRequiredService<IUserSettingsSource>(), coord, modal);

        var m1 = coord.OrderedMutationQueue[0];
        var m2 = coord.OrderedMutationQueue[1];

        await coord.ArmMutationAsync(m1.ScopedId);
        Assert.True(hud.IsArmed);
        Assert.True(hud.InspectCommand.CanExecute(null));

        hud.InspectCommand.Execute(null);
        Assert.True(modal.IsFocusModeActive);
        Assert.Same(m1, modal.InspectionFocusMutation?.Vertex);

        hud.DisarmCommand.Execute(null);
        Assert.False(hud.IsArmed);
        Assert.Equal(MutationState.Pending, m1.State);

        await coord.ArmMutationAsync(m2.ScopedId);
        Assert.True(hud.IsArmed);
        hud.DiscardCommand.Execute(null);
        Assert.False(hud.IsArmed);
        Assert.True(m2.IsRejected);
        Assert.Equal(MutationState.Skipped, m2.State);
    }
}
