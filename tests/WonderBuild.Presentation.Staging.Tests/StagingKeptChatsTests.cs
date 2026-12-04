using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using WonderBuild.Core.Orchestration.Schemas;
using WonderBuild.Presentation.Staging.ViewModels.Components;

namespace WonderBuild.Presentation.Tests;

/// <summary>The proxy chats a run kept, on its session's change set (docs/ask-context-modes.md, Continue chat).</summary>
public sealed class StagingKeptChatsTests
{
    private static readonly KeptChatHandle Planning = new("wbchat-planning01", "Gemini", "Phase 1", null);
    private static readonly KeptChatHandle M1 = new("wbchat-changem1", "Gemini", "Phase 2", "m1");

    private static TaskOutlineSchema Outline() =>
        new(targetChanges: new[] { new TargetChangeItem("m1", "src/A.cs", "a", "Run", MutationAction.ReplaceSymbol, string.Empty) });

    [Fact]
    public void Chats_kept_before_and_after_the_change_set_arrived_reach_it_and_its_snapshot()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        var run = staging.BeginRun(Guid.NewGuid(), null, inOwnSession: true);
        run.UpdateKeptChats(new[] { Planning }); // no change set yet: nothing to update
        Assert.Null(run.CurrentChangeSet);

        run.AcceptPayload(Outline(), keptChats: new[] { Planning });
        Assert.Equal(new[] { Planning }, run.CurrentChangeSet!.KeptChats);

        run.UpdateKeptChats(new[] { Planning, M1 });

        Assert.Equal(new[] { Planning, M1 }, run.CurrentChangeSet!.KeptChats);
        Assert.Equal(new[] { Planning, M1 }, run.CaptureGraphSnapshot()!.ChangeSet.KeptChats);
    }

    [Fact]
    public void A_change_set_built_without_chats_keeps_none()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        var run = staging.BeginRun(Guid.NewGuid(), null, inOwnSession: true);

        run.AcceptPayload(Outline(), keptChats: Array.Empty<KeptChatHandle>());

        Assert.Null(run.CurrentChangeSet!.KeptChats);
    }

    [Fact]
    public void A_run_bound_to_a_session_drops_the_previous_runs_kept_chats()
    {
        var staging = PresentationHost.Create().GetRequiredService<StagingAreaCoordinatorViewModel>();
        staging.SelectedDisplay.KeepChat(Planning);

        staging.BeginRun(Guid.NewGuid(), null, inOwnSession: false);

        Assert.Empty(staging.SelectedDisplay.KeptChats);
    }
}
