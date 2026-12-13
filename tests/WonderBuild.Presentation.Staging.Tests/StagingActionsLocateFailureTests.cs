using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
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
    }

    [Fact]
    public async Task ArmAsync_WhenTheEditorRefuses_StillReportsTheConflict()
    {
        var (actions, change, status) = Create(new FakeMutationStagingDispatcher { LocateConflictReason = "Conflict: the code changed." });

        Assert.False(await actions.ArmAsync(change.Id));

        Assert.Contains("[CONFLICT] 'Run': Conflict: the code changed.", status.Last);
    }

    private static (StagingActions Actions, MutationItemState Change, StagingStatus Status) Create(FakeMutationStagingDispatcher editor)
    {
        var session = new TaskStagingSessionFactory(editor).Create();
        session.BindRun(Guid.NewGuid(), Guid.NewGuid());
        var change = new MutationItemState
        {
            Id = ScopedMutationId.Direct("c1"), FilePath = "src/C.cs", Action = MutationAction.ReplaceSymbol, TargetSymbol = "Run",
            Anchor = "void Run()", ReplacementCode = "void Run() { }"
        };
        session.Engine.InitializeChangeSet(new[] { change });
        session.Queue.SetActiveQueue(new[]
        {
            new MutationVertex { Id = "c1", FilePath = "src/C.cs", Action = MutationAction.ReplaceSymbol, TargetSymbol = "Run", ReplacementCode = change.ReplacementCode }
        });

        var dispatcher = new ImmediateUiDispatcher();
        var status = new StagingStatus(null);
        var actions = new StagingActions(
            session, status, new DirectApplyLimitDecorator(DirectApplyGate.Shared, dispatcher, () => false),
            dispatcher, TestSettings.NewManager(), cueSounds: null);
        return (actions, change, status);
    }
}
