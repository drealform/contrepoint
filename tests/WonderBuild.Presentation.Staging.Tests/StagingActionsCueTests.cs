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
        var (actions, change, cues) = Create(action);

        await actions.ArmAsync(change.Id);

        Assert.Equal([expected], cues.Played);
    }

    private static (StagingActions Actions, MutationItemState Change, SpyCueSounds Cues) Create(MutationAction action)
    {
        var session = new TaskStagingSessionFactory(new FakeMutationStagingDispatcher()).Create();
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
        var actions = new StagingActions(
            session, new StagingStatus(null), new DirectApplyLimitDecorator(DirectApplyGate.Shared, dispatcher, () => false),
            dispatcher, TestSettings.NewManager(), cues);
        return (actions, change, cues);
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
