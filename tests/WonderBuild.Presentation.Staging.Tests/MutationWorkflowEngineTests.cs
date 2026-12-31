using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Core.Ipc;
using WonderBuild.Core.Models;

namespace WonderBuild.Presentation.Tests;

public sealed class MutationWorkflowEngineTests
{
    private static MutationItemState CreateItem(string id, MutationAction action = MutationAction.ReplaceSymbol, string? filePath = "test.cs", IReadOnlyList<string>? dependsOn = null)
    {
        return new MutationItemState
        {
            Id = ScopedMutationId.Direct(id),
            FilePath = filePath ?? "test.cs",
            Action = action,
            TargetSymbol = $"Symbol_{id}",
            Anchor = "int x = 0;",
            ReplacementCode = "int x = 1;",
            DependsOn = dependsOn ?? Array.Empty<string>()
        };
    }

    /// <summary>An engine holding one item, m1, that has been armed.</summary>
    private static async Task<(FakeMutationStagingDispatcher Dispatcher, MutationWorkflowEngine Engine, MutationItemState Item)> ArmedEngine(
        FakeMutationStagingDispatcher? dispatcher = null)
    {
        dispatcher ??= new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });
        await engine.ArmAsync(item.Id);
        return (dispatcher, engine, item);
    }

    [Theory]
    [InlineData(true)]   // m1 still in the plan: stays armed, same token
    [InlineData(false)]  // m1 removed from the plan: cleared
    public async Task InitializePlan_KeepsTheArmedItemOnlyWhileItIsStillInThePlan(bool m1StillInPlan)
    {
        var (_, engine, item1) = await ArmedEngine();
        var originalToken = engine.CurrentlyArmedItem!.CurrentArmSessionToken;
        Assert.NotNull(originalToken);

        var item2 = CreateItem("m2");
        engine.InitializeChangeSet(m1StillInPlan ? new[] { CreateItem("m1"), item2 } : new[] { item2 });

        if (!m1StillInPlan)
        {
            Assert.Null(engine.CurrentlyArmedItem);
            return;
        }

        Assert.NotNull(engine.CurrentlyArmedItem);
        Assert.Equal(item1.Id, engine.CurrentlyArmedItem.Id);
        Assert.Equal(MutationLifecycleState.Armed, engine.CurrentlyArmedItem.State);
        Assert.Equal(originalToken, engine.CurrentlyArmedItem.CurrentArmSessionToken);
    }

    [Fact]
    public async Task AManualChange_IsNeverArmedOrApplied_AndTheArmedChangeStaysArmed()
    {
        var log = new TestDiagnosticsLogSink();
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher, log);
        var code = CreateItem("m1");
        var manual = CreateItem("h1", MutationAction.Manual);
        engine.InitializeChangeSet(new[] { code, manual });
        await engine.ArmAsync(code.Id);

        Assert.False(await engine.ArmAsync(manual.Id));
        Assert.False(await engine.DirectApplyAsync(manual.Id));

        Assert.Equal(code.Id, engine.CurrentlyArmedItem!.Id);
        Assert.Equal(1, dispatcher.StageAndLocateCallCount);
        Assert.Equal(0, dispatcher.DirectApplyCallCount);
        Assert.Equal(2, log.Messages.Count(m => m.Contains("done by the user")));

        await engine.MarkDoneAsync(manual.Id);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items.Single(i => i.Id.Equals(manual.Id)).State);
    }

    [Fact]
    public async Task ArmAsync_StagesAndLocates_SetsArmedStateAndSessionToken()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        MutationItemState? armedNotification = null;
        engine.ArmedItemChanged += armed => armedNotification = armed;

        bool result = await engine.ArmAsync(item.Id);

        Assert.True(result);
        Assert.Equal(1, dispatcher.StageAndLocateCallCount);
        Assert.NotNull(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Armed, engine.CurrentlyArmedItem.State);
        Assert.NotNull(engine.CurrentlyArmedItem.CurrentArmSessionToken);
        Assert.Same(engine.CurrentlyArmedItem, armedNotification);
    }

    [Fact]
    public async Task The_code_the_editor_reports_replacing_is_kept_on_the_change_and_an_answer_without_it_keeps_it()
    {
        var dispatcher = new FakeMutationStagingDispatcher { LocatedReplacedText = "void Old() { }" };
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        Assert.True(await engine.ArmAsync(item.Id));
        Assert.Equal("void Old() { }", engine.CurrentlyArmedItem!.ReplacedText);

        // A direct apply whose editor sends nothing keeps what the locate found.
        dispatcher.LocatedReplacedText = null;
        Assert.True(await engine.DirectApplyAsync(item.Id));
        var applied = Assert.Single(engine.Items);
        Assert.Equal(MutationLifecycleState.Applied, applied.State);
        Assert.Equal("void Old() { }", applied.ReplacedText);
    }

    [Fact]
    public async Task ArmAsync_WhenDifferentItemAlreadyArmed_DisarmsPreviousFirst()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var item1 = CreateItem("m1");
        var item2 = CreateItem("m2");
        engine.InitializeChangeSet(new[] { item1, item2 });

        await engine.ArmAsync(item1.Id);
        var item1Token = engine.CurrentlyArmedItem!.CurrentArmSessionToken!.Value;

        await engine.ArmAsync(item2.Id);

        Assert.Equal(1, dispatcher.DisarmCallCount);
        Assert.Equal("m1", dispatcher.LastDisarmedMutationId);
        Assert.Equal(item1Token, dispatcher.LastDisarmedToken);

        Assert.Equal(item2.Id, engine.CurrentlyArmedItem.Id);
        Assert.Equal(MutationLifecycleState.Armed, engine.CurrentlyArmedItem.State);
    }

    [Fact]
    public async Task ArmAsync_WhenStageAndLocateFails_ReturnsFalseAndLeavesItemUnarmed()
    {
        var dispatcher = new FakeMutationStagingDispatcher { StageAndLocateResult = false };
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        bool result = await engine.ArmAsync(item.Id);

        Assert.False(result);
        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Pending, engine.Items[0].State);
    }

    [Fact]
    public async Task ArmAsync_WhenTheEditorFindsNothing_KeepsItsReasonForTheChangeUntilTheNextArm()
    {
        const string Reason = "Surgical anchor not found inside target symbol 'X' (lines 7-644).";
        var dispatcher = new FakeMutationStagingDispatcher { StageAndLocateResult = false, LocateFailureReason = Reason };
        var log = new TestDiagnosticsLogSink();
        var engine = new MutationWorkflowEngine(dispatcher, log);
        var item = CreateItem("m1");
        var other = CreateItem("m2");
        engine.InitializeChangeSet(new[] { item, other });

        Assert.False(await engine.ArmAsync(item.Id));

        Assert.Equal(Reason, engine.LocateFailureReason(item.Id));
        Assert.Null(engine.LocateFailureReason(other.Id));
        Assert.Equal(MutationLifecycleState.Pending, engine.Items[0].State);
        Assert.Contains(log.Messages, m => m.Contains(Reason, StringComparison.Ordinal));

        dispatcher.StageAndLocateResult = true;
        Assert.True(await engine.ArmAsync(item.Id));
        Assert.Null(engine.LocateFailureReason(item.Id));
    }

    [Fact]
    public async Task ArmAsync_BlockedByUnappliedFileCreation_ReturnsFalse()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);

        var fileItem = CreateItem("f1", action: MutationAction.CreateFile, filePath: "NewFile.cs");
        var dependentItem = CreateItem("m2", action: MutationAction.ReplaceSymbol, filePath: "NewFile.cs", dependsOn: new[] { "f1" });

        engine.InitializeChangeSet(new[] { fileItem, dependentItem });

        // Dependent should be blocked because f1 is not Applied yet
        bool result = await engine.ArmAsync(dependentItem.Id);

        Assert.False(result);
        Assert.Equal(0, dispatcher.StageAndLocateCallCount);
        Assert.Null(engine.CurrentlyArmedItem);
    }

    [Fact]
    public async Task ArmAsync_BlockedByUnappliedFileCreationThroughAnotherNeed_ReturnsFalse()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);

        // m3 needs m2 (an edit), which needs the new file f1.
        var fileItem = CreateItem("f1", action: MutationAction.CreateFile, filePath: "NewFile.cs");
        var middle = CreateItem("m2", action: MutationAction.ReplaceSymbol, filePath: "Program.cs", dependsOn: new[] { "f1" });
        var last = CreateItem("m3", action: MutationAction.ReplaceSymbol, filePath: "Program.cs", dependsOn: new[] { "m2" });

        engine.InitializeChangeSet(new[] { fileItem, middle, last });

        bool result = await engine.ArmAsync(last.Id);

        Assert.False(result);
        Assert.Equal(0, dispatcher.StageAndLocateCallCount);
    }

    [Fact]
    public async Task ArmAsync_BlockedByUnappliedFileCreation_KeepsTheCurrentArm()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var armed = CreateItem("m1");
        var fileItem = CreateItem("f1", action: MutationAction.CreateFile, filePath: "NewFile.cs");
        var blocked = CreateItem("m2", filePath: "NewFile.cs", dependsOn: new[] { "f1" });
        engine.InitializeChangeSet(new[] { armed, fileItem, blocked });
        Assert.True(await engine.ArmAsync(armed.Id));
        var token = engine.CurrentlyArmedItem!.CurrentArmSessionToken;

        bool result = await engine.ArmAsync(blocked.Id);

        Assert.False(result);
        Assert.Equal(0, dispatcher.DisarmCallCount);
        Assert.Equal(armed.Id, engine.CurrentlyArmedItem?.Id);
        Assert.Equal(token, engine.CurrentlyArmedItem!.CurrentArmSessionToken);
    }

    [Fact]
    public async Task DisarmAsync_DispatchesPeripheralDisarm_AndRevertsToReady()
    {
        var (dispatcher, engine, _) = await ArmedEngine();
        var token = engine.CurrentlyArmedItem!.CurrentArmSessionToken!.Value;

        bool result = await engine.DisarmAsync("User canceled");

        Assert.True(result);
        Assert.Equal(1, dispatcher.DisarmCallCount);
        Assert.Equal("m1", dispatcher.LastDisarmedMutationId);
        Assert.Equal(token, dispatcher.LastDisarmedToken);

        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Ready, engine.Items[0].State);
        Assert.Null(engine.Items[0].CurrentArmSessionToken);
    }

    [Fact]
    public async Task DisarmAsync_WhenCurrentlyArmedNull_SelfHealsOrphanArmedItems()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var orphanItem = CreateItem("m1") with { State = MutationLifecycleState.Armed };
        engine.InitializeChangeSet(new[] { orphanItem });

        // CurrentlyArmedItem is null because plan was loaded with an orphan state
        Assert.Null(engine.CurrentlyArmedItem);

        bool result = await engine.DisarmAsync();

        Assert.True(result);
        Assert.Equal(MutationLifecycleState.Ready, engine.Items[0].State);
    }

    [Fact]
    public async Task MarkDoneAsync_MarksApplied_AndReleasesPeripheralIfArmed()
    {
        var (dispatcher, engine, item) = await ArmedEngine();

        await engine.MarkDoneAsync(item.Id);

        Assert.Equal(1, dispatcher.DisarmCallCount);
        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
        Assert.True(engine.Items[0].IsManuallyOverridden);
    }

    [Fact]
    public async Task DiscardAsync_MarksDiscarded_AndCascadesDiscardPrerequisitesToDependents()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var item1 = CreateItem("m1");
        var item2 = CreateItem("m2", dependsOn: new[] { "m1" });
        engine.InitializeChangeSet(new[] { item1, item2 });

        await engine.DiscardAsync(item1.Id);

        Assert.Equal(MutationLifecycleState.Discarded, engine.Items[0].State);
        Assert.True(engine.Items[1].IsBlockedByDiscardedPrerequisite);
    }

    /// <summary>
    /// Records each ItemStateChanged and whether another thread could read Items and CurrentlyArmedItem while it was
    /// raised, as the UI thread does when a listener marshals to it and waits. An event raised under the engine's lock
    /// would block that read (a deadlock in the app).
    /// </summary>
    private static List<(string Id, bool OtherThreadCouldRead)> RecordEventsWithCrossThreadReads(MutationWorkflowEngine engine)
    {
        var events = new List<(string, bool)>();
        engine.ItemStateChanged += item =>
        {
            var reader = new Thread(() => { _ = engine.Items.Count; _ = engine.CurrentlyArmedItem; }) { IsBackground = true };
            reader.Start();
            events.Add((item.Id.MutationId, reader.Join(TimeSpan.FromSeconds(30))));
        };
        return events;
    }

    [Fact]
    public async Task Discard_cascade_raises_its_events_without_the_lock_and_in_order()
    {
        var engine = new MutationWorkflowEngine(new FakeMutationStagingDispatcher());
        engine.InitializeChangeSet(new[]
        {
            CreateItem("m1"), CreateItem("m2", dependsOn: new[] { "m1" }), CreateItem("m3", dependsOn: new[] { "m2" })
        });
        var events = RecordEventsWithCrossThreadReads(engine);

        await engine.DiscardAsync(ScopedMutationId.Direct("m1"));

        Assert.Equal(new[] { ("m1", true), ("m2", true), ("m3", true) }, events);
    }

    [Fact]
    public async Task Unblocking_dependents_raises_its_events_without_the_lock_and_in_order()
    {
        var engine = new MutationWorkflowEngine(new FakeMutationStagingDispatcher());
        engine.InitializeChangeSet(new[]
        {
            CreateItem("m1"), CreateItem("m2", dependsOn: new[] { "m1" }), CreateItem("m3", dependsOn: new[] { "m1" })
        });
        await engine.DiscardAsync(ScopedMutationId.Direct("m1"));
        var events = RecordEventsWithCrossThreadReads(engine);

        await engine.ArmAsync(ScopedMutationId.Direct("m1"));

        Assert.Equal(new[] { ("m1", true), ("m2", true), ("m3", true) }, events);
        Assert.All(engine.Items.Skip(1), i => Assert.False(i.IsBlockedByDiscardedPrerequisite));
    }

    [Fact]
    public async Task Healing_an_orphan_arm_raises_its_event_without_the_lock()
    {
        var engine = new MutationWorkflowEngine(new FakeMutationStagingDispatcher());
        engine.InitializeChangeSet(new[] { CreateItem("m1") with { State = MutationLifecycleState.Armed } });
        var events = RecordEventsWithCrossThreadReads(engine);

        await engine.DisarmAsync();

        Assert.Equal(new[] { ("m1", true) }, events);
        Assert.Equal(MutationLifecycleState.Ready, engine.Items[0].State);
    }

    [Fact]
    public async Task ReevaluateDiscardedPrerequisites_WhenPrerequisiteReArmed_UnblocksDownstream()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var item1 = CreateItem("m1");
        var item2 = CreateItem("m2", dependsOn: new[] { "m1" });
        engine.InitializeChangeSet(new[] { item1, item2 });

        await engine.DiscardAsync(item1.Id);
        Assert.True(engine.Items[1].IsBlockedByDiscardedPrerequisite);

        // Re-arming m1 unblocks m2
        await engine.ArmAsync(item1.Id);
        Assert.False(engine.Items[1].IsBlockedByDiscardedPrerequisite);
    }

    [Fact]
    public async Task LocateAgainAsync_WhenArmed_ReArmsCurrentItem()
    {
        var (dispatcher, engine, _) = await ArmedEngine();
        Assert.Equal(1, dispatcher.StageAndLocateCallCount);

        await engine.LocateAgainAsync();
        Assert.Equal(2, dispatcher.StageAndLocateCallCount);
    }

    [Fact]
    public async Task HandleStatusEvent_WhenApplied_TransitionsStateAndClearsArmedItem()
    {
        var (_, engine, _) = await ArmedEngine();
        var token = engine.CurrentlyArmedItem!.CurrentArmSessionToken;

        var statusEvent = new MutationStatusEventPayload(
            MutationId: "m1",
            State: MutationState.Applied,
            FilePath: "test.cs",
            ArmSessionToken: token);

        engine.HandleStatusEvent(statusEvent);

        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
    }

    [Fact]
    public async Task HandleStatusEvent_WhenStaleToken_IgnoresEvent()
    {
        var (_, engine, _) = await ArmedEngine();

        var staleEvent = new MutationStatusEventPayload(
            MutationId: "m1",
            State: MutationState.Applied,
            FilePath: "test.cs",
            ArmSessionToken: Guid.NewGuid());

        engine.HandleStatusEvent(staleEvent);

        Assert.NotNull(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Armed, engine.Items[0].State);
    }

    [Theory]
    [InlineData(true)]   // a token no change here holds: another session's change, or a stale event
    [InlineData(false)]  // no token: only the armed change can be meant, and none is armed
    public void HandleStatusEvent_DoesNotPickAChangeByItsMutationIdAlone(bool withToken)
    {
        var engine = new MutationWorkflowEngine(new FakeMutationStagingDispatcher());
        engine.InitializeChangeSet(new[] { CreateItem("m1") });

        engine.HandleStatusEvent(new MutationStatusEventPayload(
            MutationId: "m1",
            State: MutationState.Applied,
            FilePath: "other.cs",
            ArmSessionToken: withToken ? Guid.NewGuid() : null));

        Assert.Equal(MutationLifecycleState.Pending, engine.Items[0].State);
    }

    [Fact]
    public async Task DirectApply_ItsEditorStatusEventReachesTheAppliedChange_NotAnotherWithTheSameMutationId()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var engine = new MutationWorkflowEngine(dispatcher);
        var direct = CreateItem("m1");
        var alternative = CreateItem("m1") with { Id = ScopedMutationId.ForAlternative("alt1", "m1") };
        engine.InitializeChangeSet(new[] { direct, alternative });
        var statesAtTheEvent = new List<MutationLifecycleState>();
        dispatcher.DuringDirectApply = (item, token) =>
        {
            engine.HandleStatusEvent(new MutationStatusEventPayload(item.Id.MutationId, MutationState.Applied, item.FilePath, ArmSessionToken: token));
            statesAtTheEvent.AddRange(engine.Items.Select(i => i.State));
        };

        Assert.True(await engine.DirectApplyAsync(alternative.Id));

        Assert.Equal(new[] { MutationLifecycleState.Pending, MutationLifecycleState.Applied }, statesAtTheEvent);
        Assert.Equal(MutationLifecycleState.Pending, engine.Items[0].State);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items[1].State);
        Assert.All(engine.Items, item => Assert.Null(item.CurrentArmSessionToken));
    }

    [Fact]
    public async Task DirectApply_ThatThrows_ReleasesItsArmToken()
    {
        var dispatcher = new FakeMutationStagingDispatcher { DuringDirectApply = (_, _) => throw new InvalidOperationException("pipe broke") };
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DirectApplyAsync(item.Id));

        Assert.Null(engine.Items[0].CurrentArmSessionToken);
        Assert.Equal(MutationLifecycleState.Pending, engine.Items[0].State);
    }

    [Fact]
    public async Task DirectApply_TheEditorDidNotConfirm_IsAConflictThatTheEditorsLateEventStillSettles()
    {
        var dispatcher = new FakeMutationStagingDispatcher
        {
            DirectApplyResult = false,
            DirectApplyFailureStage = WonderBuild.Core.Ipc.ApplyFailureStages.Unconfirmed,
            DirectApplyFailureReason = "Not confirmed by the editor."
        };
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        Assert.False(await engine.DirectApplyAsync(item.Id));
        Assert.Equal(MutationLifecycleState.Conflict, engine.Items[0].State);

        engine.HandleStatusEvent(new MutationStatusEventPayload(
            MutationId: "m1", State: MutationState.Applied, FilePath: "test.cs", ArmSessionToken: dispatcher.LastDirectAppliedToken));

        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
        Assert.Null(engine.Items[0].CurrentArmSessionToken);
    }

    [Fact]
    public async Task DirectApply_TheEditorDidNotConfirm_KeepsAnAppliedStateItsEventAlreadyReported()
    {
        MutationWorkflowEngine? engine = null;
        var dispatcher = new FakeMutationStagingDispatcher
        {
            DirectApplyResult = false,
            DirectApplyFailureStage = WonderBuild.Core.Ipc.ApplyFailureStages.Unconfirmed,
            DuringDirectApply = (_, token) => engine!.HandleStatusEvent(new MutationStatusEventPayload(
                MutationId: "m1", State: MutationState.Applied, FilePath: "test.cs", ArmSessionToken: token))
        };
        engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        Assert.True(await engine.DirectApplyAsync(item.Id));

        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectApply_OfAChangeASyncRemovedMeanwhile_DoesNotWriteItBack(bool editorApplied)
    {
        MutationWorkflowEngine? engine = null;
        var dispatcher = new FakeMutationStagingDispatcher
        {
            DirectApplyResult = editorApplied,
            // A sync from the staging graph (e.g. another alternative selected) drops the change while it is applied.
            DuringDirectApply = (_, _) => engine!.InitializeChangeSet(Array.Empty<MutationItemState>())
        };
        engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        Assert.Equal(editorApplied, await engine.DirectApplyAsync(item.Id));

        Assert.Empty(engine.Items);
    }

    [Theory]
    [InlineData(true, null, MutationLifecycleState.Applied)]
    [InlineData(false, null, MutationLifecycleState.Conflict)]
    [InlineData(false, WonderBuild.Core.Ipc.ApplyFailureStages.Unconfirmed, MutationLifecycleState.Conflict)]
    public async Task DirectApply_KeepsTheNewerCopyASyncBroughtMeanwhile(bool editorApplied, string? failureStage, MutationLifecycleState expected)
    {
        MutationWorkflowEngine? engine = null;
        var item = CreateItem("m1");
        var dispatcher = new FakeMutationStagingDispatcher
        {
            DirectApplyResult = editorApplied,
            DirectApplyFailureStage = failureStage!,
            // A sync from the staging graph brings the change's new code while the old one is applied.
            DuringDirectApply = (_, _) => engine!.InitializeChangeSet(new[] { item with { ReplacementCode = "int x = 2;" } })
        };
        engine = new MutationWorkflowEngine(dispatcher);
        engine.InitializeChangeSet(new[] { item });

        Assert.Equal(editorApplied, await engine.DirectApplyAsync(item.Id));

        Assert.Equal(expected, engine.Items[0].State);
        Assert.Equal("int x = 2;", engine.Items[0].ReplacementCode);
    }

    [Theory]
    [InlineData("disarm")]
    [InlineData("mark done")]
    [InlineData("discard")]
    public async Task A_transition_on_an_armed_change_a_sync_removed_meanwhile_does_not_write_it_back(string transition)
    {
        var (dispatcher, engine, item) = await ArmedEngine();
        // A sync from the staging graph (e.g. another alternative selected) drops the change while the editor disarms it.
        dispatcher.DuringDisarm = () => engine.InitializeChangeSet(Array.Empty<MutationItemState>());

        var run = transition switch
        {
            "disarm" => engine.DisarmAsync(),
            "mark done" => engine.MarkDoneAsync(item.Id),
            _ => engine.DiscardAsync(item.Id)
        };
        await run;

        Assert.Equal(1, dispatcher.DisarmCallCount);
        Assert.Empty(engine.Items);
        Assert.Null(engine.CurrentlyArmedItem);
    }

    [Fact]
    public async Task DirectApply_ThatTheEditorRefused_ReleasesItsArmToken()
    {
        var dispatcher = new FakeMutationStagingDispatcher { DirectApplyResult = false };
        var engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1");
        engine.InitializeChangeSet(new[] { item });

        Assert.False(await engine.DirectApplyAsync(item.Id));

        Assert.Equal(MutationLifecycleState.Conflict, engine.Items[0].State);
        Assert.Null(engine.Items[0].CurrentArmSessionToken);
    }

    [Fact]
    public async Task HandleDisarmEvent_WithMatchingOrEmptyToken_RevertsToReadyAndClearsArmedItem()
    {
        var (_, engine, _) = await ArmedEngine();

        var disarmEvent = new MutationDisarmedEventPayload(
            MutationId: "m1",
            ArmSessionToken: Guid.Empty, // Passive editor disarm
            Reason: "Editor cursor moved");

        engine.HandleDisarmEvent(disarmEvent);

        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Ready, engine.Items[0].State);
    }

    [Fact]
    public async Task DirectApplyAsync_AppliesDirectly_TransitionsStateToAppliedAndClearsArmedItem()
    {
        var (dispatcher, engine, item) = await ArmedEngine();
        Assert.NotNull(engine.CurrentlyArmedItem);

        bool applied = await engine.DirectApplyAsync(item.Id);

        Assert.True(applied);
        Assert.Equal(1, dispatcher.DirectApplyCallCount);
        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
    }

    [Fact]
    public async Task DirectApplyAsync_WhenAstVerificationReverts_TransitionsStateToConflictAndPreservesFailureReason()
    {
        const string expectedReason = "[Reverted] AST verification failed: mutation corrupted or removed adjacent symbol 'Dispose'.";
        var (dispatcher, engine, item) = await ArmedEngine(new FakeMutationStagingDispatcher
        {
            DirectApplyResult = false,
            DirectApplyFailureReason = expectedReason
        });
        Assert.NotNull(engine.CurrentlyArmedItem);

        bool applied = await engine.DirectApplyAsync(item.Id);

        Assert.False(applied);
        Assert.Equal(1, dispatcher.DirectApplyCallCount);
        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(MutationLifecycleState.Conflict, engine.Items[0].State);
        Assert.Equal(expectedReason, engine.Items[0].StateReason);
    }

    [Theory]
    [InlineData(MutationState.Applied, MutationLifecycleState.Applied, true)]   // an empty new file, a file already deleted
    [InlineData(MutationState.Conflict, MutationLifecycleState.Conflict, false)]
    public async Task An_editor_event_sent_before_the_locate_answer_is_kept(MutationState reported, MutationLifecycleState expected, bool armReturns)
    {
        MutationWorkflowEngine? engine = null;
        var dispatcher = new FakeMutationStagingDispatcher
        {
            DuringStageAndLocate = (_, token) => engine!.HandleStatusEvent(new MutationStatusEventPayload(
                MutationId: "m1", State: reported, FilePath: "test.cs", ArmSessionToken: token))
        };
        engine = new MutationWorkflowEngine(dispatcher);
        var item = CreateItem("m1", MutationAction.CreateFile);
        engine.InitializeChangeSet(new[] { item });

        bool armed = await engine.ArmAsync(item.Id);

        Assert.Equal(armReturns, armed);
        Assert.Equal(expected, engine.Items[0].State);
        Assert.Null(engine.CurrentlyArmedItem);
    }

    [Fact]
    public async Task An_editor_event_sent_before_the_locate_answer_is_kept_when_the_change_set_is_synced_meanwhile()
    {
        MutationWorkflowEngine? engine = null;
        var item = CreateItem("m1", MutationAction.CreateFile);
        var dispatcher = new FakeMutationStagingDispatcher
        {
            DuringStageAndLocate = (_, token) =>
            {
                // A sync from the staging graph (e.g. a synthesis result) projects the change without its arm token.
                engine!.InitializeChangeSet(new[] { item });
                engine.HandleStatusEvent(new MutationStatusEventPayload(
                    MutationId: "m1", State: MutationState.Applied, FilePath: "test.cs", ArmSessionToken: token));
            }
        };
        engine = new MutationWorkflowEngine(dispatcher);
        engine.InitializeChangeSet(new[] { item });

        await engine.ArmAsync(item.Id);

        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
        Assert.Null(engine.CurrentlyArmedItem);
    }

    [Fact]
    public async Task An_editor_event_sent_before_a_locate_again_answer_is_kept_when_the_change_set_is_synced_meanwhile()
    {
        var (dispatcher, engine, item) = await ArmedEngine();
        dispatcher.DuringStageAndLocate = (_, token) =>
        {
            // The sync keeps the token the change holds now, the new locate's, not the one it was armed with before.
            engine.InitializeChangeSet(new[] { item });
            engine.HandleStatusEvent(new MutationStatusEventPayload(
                MutationId: item.Id.MutationId, State: MutationState.Applied, FilePath: "test.cs", ArmSessionToken: token));
        };

        await engine.LocateAgainAsync();

        Assert.Equal(MutationLifecycleState.Applied, engine.Items[0].State);
        Assert.Null(engine.CurrentlyArmedItem);
    }

    [Fact]
    public async Task A_failed_locate_gives_back_the_token_of_the_change_located_again()
    {
        var (dispatcher, engine, item) = await ArmedEngine();
        var originalToken = engine.CurrentlyArmedItem!.CurrentArmSessionToken;
        dispatcher.StageAndLocateResult = false;

        Assert.False(await engine.ArmAsync(item.Id));

        Assert.Equal(originalToken, engine.Items[0].CurrentArmSessionToken);
        Assert.Equal(MutationLifecycleState.Armed, engine.Items[0].State);
    }

    [Fact]
    public async Task Two_arms_requested_together_leave_one_change_armed()
    {
        var release = new TaskCompletionSource();
        var dispatcher = new FakeMutationStagingDispatcher { StageAndLocateGate = () => release.Task };
        var engine = new MutationWorkflowEngine(dispatcher);
        var item1 = CreateItem("m1");
        var item2 = CreateItem("m2");
        engine.InitializeChangeSet(new[] { item1, item2 });

        var first = engine.ArmAsync(item1.Id);
        var second = engine.ArmAsync(item2.Id);
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(engine.Items, i => i.State == MutationLifecycleState.Armed);
        Assert.Equal(item2.Id, engine.CurrentlyArmedItem!.Id);
        Assert.Equal(MutationLifecycleState.Ready, engine.Items.Single(i => i.Id.Equals(item1.Id)).State);
    }

    [Fact]
    public async Task A_failed_apply_in_a_file_with_predecessor_changes_names_them()
    {
        var dispatcher = new FakeMutationStagingDispatcher { DirectApplyResult = false, DirectApplyFailureReason = "Anchor not found." };
        var session = new WonderBuild.Presentation.Staging.Coordination.TaskStagingSessionFactory(dispatcher).Create();
        session.ConflictHints = new Dictionary<string, string> { ["src/A.cs"] = "This file also has task 1's change Foo: check it was applied as generated." };
        var item = CreateItem("m1", filePath: "src\\A.cs");
        session.Engine.InitializeChangeSet(new[] { item });

        await session.Engine.DirectApplyAsync(item.Id);

        Assert.Equal(MutationLifecycleState.Conflict, session.Engine.Items[0].State);
        Assert.Equal("Anchor not found. This file also has task 1's change Foo: check it was applied as generated.", session.Engine.Items[0].StateReason);
    }

    [Fact]
    public async Task Switching_or_loading_another_alternative_branch_disarms_the_editor()
    {
        var dispatcher = new FakeMutationStagingDispatcher();
        var session = new WonderBuild.Presentation.Staging.Coordination.TaskStagingSessionFactory(dispatcher).Create();
        var branches = new WonderBuild.Presentation.Staging.Coordination.AlternativeBranches(
            session,
            new ImmediateUiDispatcher(),
            () => { });

        var v1 = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex
        {
            ScopeId = "alt1", Id = "m1", FilePath = "src/A.cs", TargetSymbol = "Foo",
            Action = MutationAction.ReplaceBlock, ReplacementCode = "void Foo() { }"
        };
        var v2 = new WonderBuild.Presentation.Staging.ViewModels.Graph.MutationVertex
        {
            ScopeId = "alt2", Id = "m2", FilePath = "src/B.cs", TargetSymbol = "Bar",
            Action = MutationAction.ReplaceBlock, ReplacementCode = "void Bar() { }"
        };
        var alt1 = new WonderBuild.Presentation.Staging.ViewModels.Graph.AlternativeVertex
        {
            Id = "alt1", Title = "Option 1", IsSelected = true
        };
        alt1.MutationVertices.Add(v1);
        var alt2 = new WonderBuild.Presentation.Staging.ViewModels.Graph.AlternativeVertex
        {
            Id = "alt2", Title = "Option 2"
        };
        alt2.MutationVertices.Add(v2);

        session.Queue.SetActiveQueue(alt1.MutationVertices);
        session.SyncEngine();
        Assert.True(await session.Engine.ArmAsync(v1.ScopedId));
        Assert.NotNull(session.Engine.CurrentlyArmedItem);

        // LoadAsync to alt2 must disarm the peripheral before switching.
        await branches.LoadAsync(alt2, () => Task.CompletedTask);
        Assert.Equal(1, dispatcher.DisarmCallCount);
        Assert.Null(session.Engine.CurrentlyArmedItem);

        // Arm v2 on alt2, then synchronous Switch back to alt1 must also disarm the peripheral.
        Assert.True(await session.Engine.ArmAsync(v2.ScopedId));
        branches.Switch(alt1);
        Assert.Equal(2, dispatcher.DisarmCallCount);
        Assert.Null(session.Engine.CurrentlyArmedItem);
    }

    [Fact]
    public async Task InitializeChangeSet_dropping_an_armed_item_disarms_the_peripheral()
    {
        var (dispatcher, engine, _) = await ArmedEngine();
        engine.InitializeChangeSet(new[] { CreateItem("m2") });

        Assert.Null(engine.CurrentlyArmedItem);
        Assert.Equal(1, dispatcher.DisarmCallCount);
    }
}
