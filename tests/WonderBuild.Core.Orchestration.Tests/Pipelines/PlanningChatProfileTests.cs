using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Pipelines.Phases.Synthesis;
using WonderBuild.Core.Orchestration.Pipelines.Stages;

namespace WonderBuild.Core.Orchestration.Tests.Pipelines;

/// <summary>
/// The planning chat Phase 2 continues belongs to the profile Phase 1 actually ran on: after a fallback that is the
/// fallback profile, so its setting decides whether the chat is kept, not the run's initial profile's.
/// </summary>
public sealed class PlanningChatProfileTests
{
    private static ModelProviderConfig Profile(string name, bool keeps) => new()
    {
        ProfileName = name,
        ProviderId = "scripted",
        ModelName = "scripted",
        KeepProxyChats = keeps,
        CacheRunContext = true,
        SupportsForcedToolChoice = false,
    };

    private static Phase1Result PlanOn(ModelProviderConfig profile, bool isFallback) =>
        new(new TaskOutlineSchema { ArchitecturalNotes = "n", TargetChanges = new List<TargetChangeItem>() },
            new List<TargetChangeItem>(), Client: null!, profile, isFallback, TimeSpan.FromSeconds(1));

    private static ComposedPrompt Composed() => PromptLayoutComposer.Compose(
        new LedgerSnapshot(L0_SystemInstruction: "sys", L1_WorkspaceKnowledge: string.Empty),
        new RunSegment(R0_BaseContext: "base"),
        new PhaseTail(UserPrompt: "Plan it"),
        supportsForcedTools: false);

    [Fact]
    public void AfterFallingBackToAProfileThatKeepsChats_ItsChatIsOfferedToPhase2()
    {
        var main = Profile("Main", keeps: false);
        var fallback = Profile("Gateway", keeps: true);
        var stage = new PlanningStage(null!, null!, main, TestPrompts.Catalog);
        var kept = new KeptChatHandle("wbchat-Gateway-1", fallback.ProfileName, PipelinePhases.Planning, null);

        var chat = stage.PlanningChat(PlanOn(fallback, isFallback: true), kept, "base", Composed(), effort: null);

        Assert.NotNull(chat);
        Assert.Equal("wbchat-Gateway-1", chat!.Handle);
        Assert.Equal(fallback.ProfileName, chat.ProfileName);
        Assert.True(chat.CanContinue(fallback));   // Phase 2 on the fallback profile continues it
        Assert.False(chat.CanContinue(main));      // Phase 2 on the main profile sends its complete request
    }

    [Fact]
    public void AfterFallingBackToAProfileThatKeepsNoChats_NoChatIsOffered()
    {
        var main = Profile("Gateway", keeps: true);
        var fallback = Profile("Plain", keeps: false);
        var stage = new PlanningStage(null!, null!, main, TestPrompts.Catalog);
        var kept = new KeptChatHandle("wbchat-Plain-1", fallback.ProfileName, PipelinePhases.Planning, null);

        Assert.Null(stage.PlanningChat(PlanOn(fallback, isFallback: true), kept, "base", Composed(), effort: null));
    }

    [Fact]
    public void WithoutAFallback_TheMainProfilesChatIsOffered()
    {
        var main = Profile("Gateway", keeps: true);
        var stage = new PlanningStage(null!, null!, main, TestPrompts.Catalog);
        var kept = new KeptChatHandle("wbchat-Gateway-1", main.ProfileName, PipelinePhases.Planning, null);

        var chat = stage.PlanningChat(PlanOn(main, isFallback: false), kept, "base", Composed(), effort: null);

        Assert.True(chat!.CanContinue(main));
    }
}
