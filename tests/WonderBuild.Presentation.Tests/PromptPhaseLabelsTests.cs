using WonderBuild.Core.Llm;
using WonderBuild.Core.Orchestration.Pipelines;
using WonderBuild.Presentation.Common;
using Xunit;

namespace WonderBuild.Presentation.Tests;

public class PromptPhaseLabelsTests
{
    [Theory]
    [InlineData(null, PromptPhaseLabels.Hydration)]
    [InlineData(PipelinePhases.Discovery, PromptPhaseLabels.Hydration)]
    [InlineData(PipelinePhases.Design, PromptPhaseLabels.Design)]
    [InlineData(PipelinePhases.DesignPass2, PromptPhaseLabels.Design)]
    [InlineData(PipelinePhases.Synthesis, PromptPhaseLabels.Coding)]
    public void Task_NamesItsPipelinePhase(string? phaseId, string expected)
    {
        Assert.Equal(expected, PromptPhaseLabels.For(PromptType.Task, phaseId));
        Assert.Equal(expected, PromptPhaseLabels.For(PromptType.Bug, phaseId));
    }

    [Fact]
    public void Task_UnknownPhase_KeepsTheCurrentLabel()
    {
        Assert.Null(PromptPhaseLabels.For(PromptType.Task, "Something else"));
    }

    [Theory]
    [InlineData(PromptType.Ask, null, PromptPhaseLabels.Answering)]
    [InlineData(PromptType.Ask, "Ask", PromptPhaseLabels.Answering)]
    [InlineData(PromptType.Plan, "Plan", PromptPhaseLabels.Planning)]
    [InlineData(PromptType.Plan, null, PromptPhaseLabels.Planning)]
    [InlineData(PromptType.Plan, PipelinePhases.Discovery, PromptPhaseLabels.Hydration)]
    public void Consultations_AnswerAndPlansPlan(PromptType type, string? phaseId, string expected)
    {
        Assert.Equal(expected, PromptPhaseLabels.For(type, phaseId));
    }

    [Theory]
    [InlineData(null, PromptPhaseLabels.Hydration)]
    [InlineData(PipelinePhases.Discovery, PromptPhaseLabels.Hydration)]
    [InlineData("Ask", PromptPhaseLabels.Answering)]
    public void OwnHydrationAsk_HydratesThenAnswers(string? phaseId, string expected)
    {
        Assert.Equal(expected, PromptPhaseLabels.For(PromptType.Ask, phaseId, AskContextMode.OwnHydration));
    }

    [Theory]
    [InlineData(AskContextMode.Outline)]
    [InlineData(AskContextMode.SelectedTaskContext)]
    public void OtherAsks_AnswerFromTheStart(AskContextMode mode)
    {
        Assert.Equal(PromptPhaseLabels.Answering, PromptPhaseLabels.For(PromptType.Ask, null, mode));
    }

    [Theory]
    [InlineData(PromptPhaseLabels.Hydration, "Hydration (background)")]
    [InlineData(PromptPhaseLabels.Coding, "Coding (background)")]
    [InlineData(PromptPhaseLabels.Planning, "Planning (background)")]
    [InlineData("", "Generating (background)")]
    [InlineData(null, "Generating (background)")]
    public void Background_NamesThePhaseWithAPostfix(string? phase, string expected)
    {
        Assert.Equal(expected, PromptPhaseLabels.Background(phase));
    }
}
