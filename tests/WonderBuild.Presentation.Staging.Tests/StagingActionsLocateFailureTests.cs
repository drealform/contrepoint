using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

/// <summary>Arm &amp; Locate that finds nothing in the editor says which change and why, where Peek says it.</summary>
public sealed class StagingActionsLocateFailureTests
{
    [Fact]
    public async Task ArmAsync_WhenTheEditorFindsNothing_WarnsWithTheChangeAndTheEditorsReason()
    {
        const string Reason = "Surgical anchor not found inside target symbol 'Run' (lines 7-644).";
        var (actions, change, status) = Create(new FakeMutationStagingDispatcher { StageAndLocateResult = false, LocateFailureReason = Reason });

        Assert.False(await actions.ArmAsync(change.Id));

        Assert.Contains($"[WARN] Could not locate 'Run' in C.cs: {Reason}", status.Last);
        Assert.Equal($"Could not locate 'Run' in C.cs: {Reason}", _vertex!.RefusalText); // Inspect covers the status line
    }

    [Fact]
    public async Task ArmAsync_WhenTheEditorRefuses_StillReportsTheConflict()
    {
        var (actions, change, status) = Create(new FakeMutationStagingDispatcher { LocateConflictReason = "Conflict: the code changed." });

        Assert.False(await actions.ArmAsync(change.Id));

        Assert.Contains("[CONFLICT] 'Run': Conflict: the code changed.", status.Last);
        Assert.False(_vertex!.HasRefusal); // a conflict has its own alert there
    }

    [Fact]
    public async Task RefusalText_GoesOnceTheChangeIsTriedAgain()
    {
        var editor = new FakeMutationStagingDispatcher { StageAndLocateResult = false, LocateFailureReason = "Not there." };
        var (actions, change, _) = Create(editor);
        await actions.ArmAsync(change.Id);
        var shown = new InspectionFocusViewModel(_vertex!, string.Empty, string.Empty);
        var changed = new List<string?>();
        shown.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(shown.HasRefusal);

        editor.StageAndLocateResult = true;
        Assert.True(await actions.ArmAsync(change.Id));

        Assert.False(shown.HasRefusal);
        Assert.Contains(nameof(InspectionFocusViewModel.HasRefusal), changed);
        Assert.Contains(nameof(InspectionFocusViewModel.RefusalText), changed);
    }

    [Theory]
    [InlineData(false, true)]  // a task cut off before its code came: nothing will arrive, and the change is shown as READY
    [InlineData(true, false)]  // still being generated: the answer can correct the anchor
    public async Task ArmAsync_DeleteBlockWithoutAnAnswer_WaitsOnlyWhileItIsGenerated(bool isSynthesizing, bool armed)
    {
        var editor = new FakeMutationStagingDispatcher();
        var (actions, change, status) = Create(editor, MutationAction.DeleteBlock, code: null, isSynthesizing);

        Assert.Equal(armed, await actions.ArmAsync(change.Id));

        Assert.Equal(!armed, status.Last!.Contains("still loading code"));
        Assert.Equal(!armed, _vertex!.HasRefusal);
    }

    private MutationVertex? _vertex;

    private (StagingActions Actions, MutationItemState Change, StagingStatus Status) Create(
        FakeMutationStagingDispatcher editor, MutationAction action = MutationAction.ReplaceSymbol,
        string? code = "void Run() { }", bool isSynthesizing = false)
    {
        var session = new TaskStagingSessionFactory(editor).Create();
        session.BindRun(Guid.NewGuid(), Guid.NewGuid());
        var change = new MutationItemState
        {
            Id = ScopedMutationId.Direct("c1"), FilePath = "src/C.cs", Action = action, TargetSymbol = "Run",
            Anchor = "void Run()", ReplacementCode = code
        };
        session.Engine.InitializeChangeSet(new[] { change });
        session.Queue.SetActiveQueue(new[]
        {
            _vertex = new MutationVertex { Id = "c1", FilePath = "src/C.cs", Action = action, TargetSymbol = "Run", ReplacementCode = code, IsSynthesizing = isSynthesizing }
        });

        var dispatcher = new ImmediateUiDispatcher();
        var status = new StagingStatus(null);
        var actions = new StagingActions(
            session, status, new DirectApplyLimitDecorator(DirectApplyGate.Shared, dispatcher, () => false),
            dispatcher, TestSettings.NewManager(), cueSounds: null);
        return (actions, change, status);
    }
}
