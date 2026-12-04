using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using Xunit;

namespace WonderBuild.Core.Tests.Llm;

public sealed class PromptTypesTests
{
    [Theory]
    [InlineData("Task", PromptType.Task)]
    [InlineData("ask", PromptType.Ask)]
    [InlineData("Plan", PromptType.Plan)]
    [InlineData("Bug", PromptType.Bug)]
    // Saved before the Plan feature: a Markdown consultation, read as Ask rather than as a plan.
    [InlineData("Architecture", PromptType.Ask)]
    [InlineData(null, PromptType.Task)]
    [InlineData("Unknown", PromptType.Task)]
    [InlineData("1", PromptType.Task)]
    public void ParseStored_ReadsHistoryNames(string? stored, PromptType expected) =>
        Assert.Equal(expected, PromptTypes.ParseStored(stored));

    [Theory]
    [InlineData(PromptType.Task, true)]
    [InlineData(PromptType.Bug, true)]
    [InlineData(PromptType.Ask, false)]
    [InlineData(PromptType.Plan, false)]
    public void IsTaskLike_TaskAndBugRunThePipeline(PromptType type, bool expected)
    {
        Assert.Equal(expected, PromptTypes.IsTaskLike(type));
        Assert.Equal(expected, PromptTypes.IsTaskLike(type.ToString()));
    }

    [Theory]
    // A Bug run saved when Bug was a consultation carries no task-pipeline flag.
    [InlineData("Bug", false, PromptType.Ask)]
    [InlineData("Bug", true, PromptType.Bug)]
    [InlineData("Task", false, PromptType.Task)]
    [InlineData("Task", true, PromptType.Task)]
    [InlineData("Ask", false, PromptType.Ask)]
    public void RecordedPromptType_ReadsLegacyBugConsultationsAsAsk(string stored, bool ranTaskPipeline, PromptType expected) =>
        Assert.Equal(expected, RecordedPromptType.Of(stored, ranTaskPipeline));
}
