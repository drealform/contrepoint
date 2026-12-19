using WonderBuild.Core.History;
using WonderBuild.Core.Orchestration.Plans;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Core.Orchestration.Schemas;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PlanDraftMapperTests
{
    private static readonly DateTime Now = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);

    private static PlanDraftReceived Received(PlanDraftSchema draft, params PlanDraftIssue[] issues) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Add an outline cache", "Flash", "Low", new PlanDraftOutcome(draft, issues, null));

    private static readonly PlanDraftSchema TwoTasks = new(
        PlanLevel.High,
        " Core first. ",
        new[] { new PlanChallengeItem(PlanChallengeCategory.Alternative, "Use MemoryCache.", WonderBuild.Core.Llm.Schemas.ChallengeSeverity.Minor) },
        new[]
        {
            new PlanDraftTask("t1", "Cache store", "Add OutlineCache.", new[] { ".\\src\\Core\\OutlineCache.cs" }, null, PlanLevel.Low, null),
            new PlanDraftTask("t2", "Use it", "Read through OutlineCache.", new[] { "src/App/Coordinator.cs" }, new[] { "t1" }, PlanLevel.Moderate, null)
        });

    [Fact]
    public void ToDraft_KeepsTheFilesATaskCreates()
    {
        var draft = TwoTasks with
        {
            Tasks = new[]
            {
                new PlanDraftTask("t1", "Cache store", "Add OutlineCache.", new[] { "src/Core/Existing.cs" }, null, PlanLevel.Low, null,
                    Creates: new[] { ".\\src\\Core\\OutlineCache.cs" })
            }
        };

        var task = PlanDraftMapper.ToDraft(Received(draft), Guid.NewGuid(), Now).Tasks.Single();

        Assert.Equal(new[] { "src/Core/Existing.cs", "src/Core/OutlineCache.cs" }, task.ExpectedFiles); // named only under creates: still a file of the task
        Assert.Equal(new[] { "src/Core/OutlineCache.cs" }, task.NewFiles);
    }

    [Fact]
    public void ToDraft_KeepsTheCheckTrimmed_AndNoneWhenBlank()
    {
        var draft = TwoTasks with
        {
            Tasks = new[]
            {
                TwoTasks.Tasks![0] with { Check = "  Run the app: outlines load once. " },
                TwoTasks.Tasks[1] with { Check = "  " }
            }
        };

        var plan = PlanDraftMapper.ToDraft(Received(draft), Guid.NewGuid(), Now);

        Assert.Equal("Run the app: outlines load once.", plan.Tasks[0].Check);
        Assert.Null(plan.Tasks[1].Check);
    }

    [Fact]
    public void ToDraft_KeepsThePlanIdTheRootAndTheDependencies()
    {
        var received = Received(TwoTasks, new PlanDraftIssue("t2", "'src/App/Coordinator.cs' is not in the workspace outline (a new file?).", IsError: false)) with { LargeOutlineConfirmed = true };
        var session = Guid.NewGuid();
        var previous = Guid.NewGuid();

        var plan = PlanDraftMapper.ToDraft(received, session, Now, revisedFromPlanId: previous);

        Assert.Equal((received.PlanId, session, "Add an outline cache", "Flash", "Low"), (plan.Id, plan.SessionId, plan.Goal, plan.DefaultProfileName, plan.DefaultReasoningLevel));
        Assert.Equal((PlanState.Draft, "High", "Core first.", received.PlanningTaskId), (plan.State, plan.ChallengeLevel, plan.Approach, plan.PlanningTaskId));
        Assert.Equal(new PlanRootChallenge("Alternative", "Use MemoryCache.", "Minor"), plan.Challenges!.Single());

        var (first, second) = (plan.Tasks[0], plan.Tasks[1]);
        Assert.Equal((0, "Cache store", "Low", "t1", PlanTaskStatus.Pending), (first.Order, first.Title, first.ChallengeLevel, first.DraftId, first.Status));
        Assert.Equal(new[] { "src/Core/OutlineCache.cs" }, first.ExpectedFiles);
        Assert.Equal(new[] { first.Id }, second.DependsOn);
        Assert.False(second.CanRunInParallel); // not asked of the model (decision 49)
        Assert.Null(first.Warnings);
        Assert.Single(second.Warnings!);
        Assert.Equal(previous, plan.RevisedFromPlanId); // records the revised plan
        Assert.True(plan.LargeOutlineConfirmed); // keeps the large-outline answer of the planning run
    }

    [Fact]
    public void Summary_ListsTheTasksAndChallengesInsteadOfJson()
    {
        string summary = PlanDraftSummary.ToMarkdown(Received(TwoTasks).Outcome);

        Assert.Contains("2 task(s)", summary);
        Assert.Contains("1. **Cache store** [t1]: Add OutlineCache.", summary);
        Assert.Contains("2. **Use it** [t2] (after t1)", summary);
        Assert.Contains("- Alternative (Minor): Use MemoryCache.", summary);
        Assert.DoesNotContain("{", summary);
    }

    [Fact]
    public void ToDraft_RefusesARejectedAnswer()
    {
        var rejected = new PlanDraftReceived(Guid.NewGuid(), Guid.NewGuid(), "Goal", null, null, new PlanDraftOutcome(null, Array.Empty<PlanDraftIssue>(), "bad needs"));

        Assert.Throws<InvalidOperationException>(() => PlanDraftMapper.ToDraft(rejected, Guid.NewGuid(), Now));
    }

    [Fact]
    public void ToDraft_ExtractsCraftTag_StripsTitleAndDefaultsUseCraftStub()
    {
        var draft = TwoTasks with
        {
            Tasks = new[]
            {
                new PlanDraftTask("t1", "[Craft] Topological sort", "Implement DAG sort.", new[] { "src/Core/Sort.cs" }, null, PlanLevel.Moderate, null),
                new PlanDraftTask("t2", "Wire into service", "Call DAG sort.", new[] { "src/App/Service.cs" }, new[] { "t1" }, PlanLevel.Low, null),
                new PlanDraftTask("t3", "Conflict resolver [craft]", "Resolve overlaps.", new[] { "src/Core/Resolve.cs" }, new[] { "t1" }, PlanLevel.Moderate, null)
            }
        };

        var plan = PlanDraftMapper.ToDraft(Received(draft), Guid.NewGuid(), Now);

        Assert.Equal("Topological sort", plan.Tasks[0].Title);
        Assert.True(plan.Tasks[0].IsCraftCandidate);
        Assert.True(plan.Tasks[0].UseCraftStub);

        Assert.Equal("Wire into service", plan.Tasks[1].Title);
        Assert.False(plan.Tasks[1].IsCraftCandidate);
        Assert.False(plan.Tasks[1].UseCraftStub);

        Assert.Equal("Conflict resolver", plan.Tasks[2].Title);
        Assert.True(plan.Tasks[2].IsCraftCandidate);
        Assert.True(plan.Tasks[2].UseCraftStub);
    }

    [Theory]
    [InlineData("[Craft]: Parse dates", "Parse dates")]
    [InlineData("[Craft] - Parse dates", "Parse dates")]
    [InlineData("[Craft] — Parse dates", "Parse dates")]
    [InlineData("Parse dates - [Craft]", "Parse dates")]
    [InlineData("Parse dates: [Craft]", "Parse dates")]
    public void ParseCraftTag_StripsAdjacentSeparatorPunctuation(string rawTitle, string expectedTitle)
    {
        var (title, isCraft) = PlanDraftMapper.ParseCraftTag(rawTitle);

        Assert.True(isCraft);
        Assert.Equal(expectedTitle, title);
    }
}
