using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>Revising a change set with the user's note (the change set's Push back and Revise).</summary>
public sealed class ChangeSetRevisionTests
{
    [Fact]
    public void The_revision_follows_the_original_prompt_and_replaces_an_earlier_one()
    {
        string first = ChangeSetRevisionPrompt.Compose("Add a cache.", "Use a lock.");
        string second = ChangeSetRevisionPrompt.Compose(first, "Use a concurrent dictionary instead.");

        Assert.StartsWith("Add a cache.", first);
        Assert.Contains("Use a lock.", first);
        Assert.StartsWith("Add a cache.", second);
        Assert.Contains("Use a concurrent dictionary instead.", second);
        Assert.DoesNotContain("Use a lock.", second); // the earlier revision was already answered by the change set revised now
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(second, ChangeSetRevisionPrompt.Heading));
    }

    [Theory]
    [InlineData("Task", true, PromptType.Task)]
    [InlineData("Bug", true, PromptType.Bug)]
    public async Task A_typed_tasks_change_set_is_revised_by_running_its_prompt_again_with_the_note(string storedType, bool ranTaskPipeline, PromptType expectedType)
    {
        var repository = new EphemeralInMemorySessionRepository();
        var runner = new FakeRunner();
        var staged = new FakeStagedRun();
        var services = PresentationHost.Create(s =>
        {
            s.AddSingleton<ISessionRepository>(repository);
            s.AddSingleton<ITaskPromptRunner>(runner);
            s.AddSingleton<IStagedRunSource>(staged);
        });
        var run = new TaskRecord { Id = Guid.NewGuid(), SessionId = Guid.NewGuid(), UserPrompt = "Add a cache.", PromptType = storedType, RanTaskPipeline = ranTaskPipeline, StartedAtUtc = DateTime.UtcNow };
        await repository.SaveTaskAsync(run);
        staged.StagedRunId = run.Id;

        await services.GetRequiredService<ChangeSetRevisionService>().ReviseAsync("Use a lock.");

        Assert.Equal(ChangeSetRevisionPrompt.Compose("Add a cache.", "Use a lock."), Assert.Single(runner.Prompts));
        Assert.Equal(expectedType, Assert.Single(runner.Types));
    }

    [Fact]
    public async Task Revise_PreservesUseCraftStubFromOriginalTaskRecord()
    {
        var repository = new EphemeralInMemorySessionRepository();
        var runner = new FakeRunner();
        var staged = new FakeStagedRun();
        var services = PresentationHost.Create(s =>
        {
            s.AddSingleton<ISessionRepository>(repository);
            s.AddSingleton<ITaskPromptRunner>(runner);
            s.AddSingleton<IStagedRunSource>(staged);
        });

        var run = new TaskRecord
        {
            Id = Guid.NewGuid(),
            SessionId = Guid.NewGuid(),
            UserPrompt = "Add a cache.",
            PromptType = nameof(PromptType.Task),
            RanTaskPipeline = true,
            UseCraftStub = true,
            StartedAtUtc = DateTime.UtcNow
        };
        await repository.SaveTaskAsync(run);
        staged.StagedRunId = run.Id;

        await services.GetRequiredService<ChangeSetRevisionService>().ReviseAsync("Add boundary tests.");

        Assert.True(Assert.Single(runner.CraftStubs));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // outside a plan there are no earlier tasks: it simply runs again
    public async Task A_change_set_outside_a_plan_is_regenerated_from_the_Task_Root_by_running_its_prompt_again(bool withoutEarlierChanges)
    {
        var repository = new EphemeralInMemorySessionRepository();
        var runner = new FakeRunner();
        var staged = new FakeStagedRun();
        var services = PresentationHost.Create(s =>
        {
            s.AddSingleton<ISessionRepository>(repository);
            s.AddSingleton<ITaskPromptRunner>(runner);
            s.AddSingleton<IStagedRunSource>(staged);
        });
        var run = new TaskRecord { Id = Guid.NewGuid(), SessionId = Guid.NewGuid(), UserPrompt = "Fix the crash.", PromptType = nameof(PromptType.Bug), RanTaskPipeline = true, UseCraftStub = true, StartedAtUtc = DateTime.UtcNow };
        await repository.SaveTaskAsync(run);
        staged.StagedRunId = run.Id;

        await services.GetRequiredService<ChangeSetRevisionService>().RegenerateAsync(withoutEarlierChanges);

        Assert.Equal("Fix the crash.", Assert.Single(runner.Prompts));
        Assert.Equal(PromptType.Bug, Assert.Single(runner.Types));
        Assert.True(Assert.Single(runner.CraftStubs));
    }

    private sealed class FakeRunner : ITaskPromptRunner
    {
        public List<string> Prompts { get; } = new();
        public List<PromptType> Types { get; } = new();
        public List<bool> CraftStubs { get; } = new();

        public Task RunTaskAsync(string prompt, PromptType promptType, bool useCraftStub = false)
        {
            Prompts.Add(prompt);
            Types.Add(promptType);
            CraftStubs.Add(useCraftStub);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStagedRun : IStagedRunSource
    {
        public Guid? StagedRunId { get; set; }
        public event Action? StagedRunChanged { add { } remove { } }
        public Task StagePlanRunAsync(Guid planId, Guid runId) => Task.CompletedTask;

    }
}
