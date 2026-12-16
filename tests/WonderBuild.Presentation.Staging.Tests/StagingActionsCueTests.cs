using WonderBuild.Core.Models;
using WonderBuild.Presentation.Common.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Tests;

public sealed class StagingActionsCueTests
{
    [Theory]
    [InlineData(MutationAction.ReplaceSymbol, CueSound.Locate)]
    [InlineData(MutationAction.DeleteSymbol, CueSound.Delete)]
    public async Task ArmAsync_PlaysLocateCueOrDeleteCueForDeletions(MutationAction action, CueSound expected)
    {
        var (actions, change, cues, _) = Create(action);

        await actions.ArmAsync(change.Id);

        Assert.Equal([expected], cues.Played);
    }

    // A change left in Conflict by an earlier refusal kept its old reason when it was armed again and the locate then
    // failed for another reason: the status showed that stale conflict instead of why this arm failed.
    [Fact]
    public async Task ArmAsync_ConflictedChangeThatFailsToLocate_ReportsThisArmsReason()
    {
        var dispatcher = new FakeMutationStagingDispatcher { LocateConflictReason = "Conflict: the code changed." };
        var (actions, change, _, status) = Create(MutationAction.ReplaceSymbol, dispatcher);
        Assert.False(await actions.ArmAsync(change.Id));

        dispatcher.LocateConflictReason = null;
        dispatcher.StageAndLocateResult = false;
        dispatcher.LocateFailureReason = "Target 'Run' not found.";
        Assert.False(await actions.ArmAsync(change.Id));

        Assert.Contains("[WARN] Could not locate 'Run'", status.Last);
        Assert.EndsWith(": Target 'Run' not found.", status.Last);
    }

    private static (StagingActions Actions, MutationItemState Change, SpyCueSounds Cues, StagingStatus Status) Create(
        MutationAction action, FakeMutationStagingDispatcher? stagingDispatcher = null)
    {
        var session = new TaskStagingSessionFactory(stagingDispatcher ?? new FakeMutationStagingDispatcher()).Create();
        session.BindRun(Guid.NewGuid(), Guid.NewGuid());
        var change = new MutationItemState
        {
            Id = ScopedMutationId.Direct("c1"), FilePath = "src/C.cs", Action = action, TargetSymbol = "Run",
            Anchor = "void Run()", ReplacementCode = action.NeedsNoCode() ? null : "void Run() { }"
        };
        session.Engine.InitializeChangeSet(new[] { change });
        session.Queue.SetActiveQueue(new[]
        {
            new MutationVertex { Id = "c1", Action = action, TargetSymbol = "Run", ReplacementCode = change.ReplacementCode }
        });

        var dispatcher = new ImmediateUiDispatcher();
        var cues = new SpyCueSounds();
        var status = new StagingStatus(null);
        var actions = new StagingActions(
            session, status, new DirectApplyLimitDecorator(DirectApplyGate.Shared, dispatcher, () => false),
            dispatcher, TestSettings.NewManager(), cues);
        return (actions, change, cues, status);
    }

    private sealed class SpyCueSounds : ICueSoundPlayer
    {
        public List<CueSound> Played { get; } = new();

        public void Play(CueSound cue) => Played.Add(cue);

        public Task PlayAsync(CueSound cue, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            Play(cue);
            return Task.CompletedTask;
        }
    }
}
