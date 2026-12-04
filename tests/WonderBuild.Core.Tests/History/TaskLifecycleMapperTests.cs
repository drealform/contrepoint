using System;
using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Models;
using Xunit;

namespace WonderBuild.Core.Tests.History;

public sealed class TaskLifecycleMapperTests
{
    private static TaskLlmCallRecord Call(int input, int output, int cached, bool succeeded = true) =>
        new("Phase 1", "Luna", "gpt-6-luna", "medium", "json", false, 1000, input, output, cached, succeeded, null);

    private static TaskCompletionInfo Completion(TokenUsageInfo? lastUsage, params TaskLlmCallRecord[] calls) =>
        new(Guid.NewGuid(), TaskRunStatus.Completed, DateTime.UtcNow, TimeSpan.FromSeconds(5), lastUsage, "done",
            LlmCalls: calls.Length > 0 ? calls : null);

    [Fact]
    public void ToTaskRecord_ValidInfo_InitializesRunningTaskRecord()
    {
        var taskId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var startTime = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);

        var startInfo = new TaskStartInfo(
            TaskId: taskId,
            UserPrompt: "Fix bug in calculation",
            ActiveFilePath: "src/Calc.cs",
            ProfileName: "Architect",
            ProviderId: "openai",
            ModelName: "gpt-4o",
            ReasoningLevel: "medium",
            PromptType: PromptType.Task,
            StartedAtUtc: startTime);

        var record = TaskLifecycleMapper.ToTaskRecord(startInfo, sessionId, 3, "Calculate Total", graphSchemaVersion: 2);

        Assert.Equal(taskId, record.Id);
        Assert.Equal(sessionId, record.SessionId);
        Assert.Equal(3, record.Sequence);
        Assert.Equal("Calculate Total", record.Title);
        Assert.Equal("Fix bug in calculation", record.UserPrompt);
        Assert.Equal(TaskRunStatus.Running, record.Status);
        Assert.Equal("Architect", record.ProfileName);
        Assert.Equal("openai", record.ProviderId);
        Assert.Equal("gpt-4o", record.ModelName);
        Assert.Equal("medium", record.ReasoningLevel);
        Assert.Equal("Task", record.PromptType);
        Assert.Equal("src/Calc.cs", record.ActiveFilePath);
        Assert.Equal(startTime, record.StartedAtUtc);
        Assert.Null(record.CompletedAtUtc);
        Assert.Null(record.DurationMs);
        Assert.Null(record.ErrorMessage);
        Assert.Equal(TaskTokenUsage.Zero, record.Usage);
        Assert.Equal(TaskMutationSummary.Empty, record.MutationSummary);
        Assert.Equal(2, record.GraphSchemaVersion);
    }

    [Theory]
    [InlineData(false)] // nothing new supplied: ids and challenge level fall back to the running record
    [InlineData(true)]  // ids, challenge level and error supplied: they replace the running record's values
    public void CompleteTask_AppliesCompletion_AndFallsBackOnlyWhenNothingNewIsSupplied(bool supplyNewValues)
    {
        var initialContextId = Guid.NewGuid();
        var initialLogId = Guid.NewGuid();
        var current = new TaskRecord() with
        {
            Id = Guid.NewGuid(),
            Status = TaskRunStatus.Running,
            PromptType = "code",
            StartedAtUtc = DateTime.UtcNow.AddSeconds(-5),
            DurationMs = 0,
            Usage = TaskTokenUsage.Zero,
            MutationSummary = TaskMutationSummary.Empty,
            GraphSchemaVersion = 1,
            ContextId = initialContextId,
            LogId = initialLogId,
            ChallengeLevel = "Moderate"
        };

        var completedAt = DateTime.UtcNow;
        var completion = new TaskCompletionInfo(
            TaskId: current.Id,
            Status: supplyNewValues ? TaskRunStatus.Failed : TaskRunStatus.Completed,
            CompletedAtUtc: completedAt,
            Duration: TimeSpan.FromMilliseconds(4500),
            Usage: null,
            FinalAgentResponse: "done",
            ErrorMessage: supplyNewValues ? "Timeout occurred" : null,
            ChallengeLevel: supplyNewValues ? "Challenging" : null);
        Guid? newContextId = supplyNewValues ? Guid.NewGuid() : null;
        Guid? newLogId = supplyNewValues ? Guid.NewGuid() : null;
        var finalUsage = new TaskTokenUsage(100, 50, 150, 20);
        var finalSummary = new TaskMutationSummary(3, 2, 1, 0);

        var completed = TaskLifecycleMapper.CompleteTask(current, completion, finalUsage, finalSummary, "{\"graph\":true}", newContextId, newLogId);

        Assert.Equal(completion.Status, completed.Status);
        Assert.Equal(completedAt, completed.CompletedAtUtc);
        Assert.Equal(4500, completed.DurationMs);
        Assert.Equal(completion.ErrorMessage, completed.ErrorMessage);
        Assert.Equal(finalUsage, completed.Usage);
        Assert.Equal(finalSummary, completed.MutationSummary);
        Assert.Equal("{\"graph\":true}", completed.GraphJson);
        Assert.Equal(newContextId ?? initialContextId, completed.ContextId);
        Assert.Equal(newLogId ?? initialLogId, completed.LogId);
        Assert.Equal(supplyNewValues ? "Challenging" : "Moderate", completed.ChallengeLevel);
    }

    [Fact]
    public void ResolveTaskUsage_SumsEveryCall_IncludingFailedRetries()
    {
        var info = Completion(new TokenUsageInfo(10, 1, 11, 0), Call(5000, 300, 2000), Call(4000, 900, 0, succeeded: false), Call(6000, 1200, 500));

        var usage = TaskLifecycleMapper.ResolveTaskUsage(info, TaskTokenUsage.Zero);

        Assert.Equal(new TaskTokenUsage(15000, 2400, 17400, 2500), usage);
    }

    [Fact]
    public void ResolveTaskUsage_WithoutCallRecords_FallsBackToLastUsage()
    {
        var usage = TaskLifecycleMapper.ResolveTaskUsage(Completion(new TokenUsageInfo(100, 20, 120, 40)), TaskTokenUsage.Zero);

        Assert.Equal(new TaskTokenUsage(100, 20, 120, 40), usage);
    }

    [Fact]
    public void CompleteTask_StoresCallRecords_AndHeaderCarriesRunDetails()
    {
        var start = new TaskStartInfo(Guid.NewGuid(), "Add tests", null, "Luna", "openai", "gpt-6-luna", "Medium", PromptType.Task, DateTime.UtcNow);
        var record = TaskLifecycleMapper.ToTaskRecord(start, Guid.NewGuid(), 1, "Add tests");
        var info = Completion(null, Call(1000, 100, 0));

        var completed = TaskLifecycleMapper.CompleteTask(record, info, TaskLifecycleMapper.ResolveTaskUsage(info, record.Usage), TaskMutationSummary.Empty, null, null, null);
        var header = completed.ToHeaderRecord();

        Assert.Single(completed.LlmCalls!);
        Assert.Equal(("Luna", "gpt-6-luna", "Medium", 5000L, 1100L), (header.ProfileName, header.ModelName, header.ReasoningLevel, header.DurationMs!.Value, header.TotalTokens));
    }

    [Fact]
    public void ScopeOfTheRun_IsKeptOnTheRecord_AndNamesReachTheHeader()
    {
        var start = new TaskStartInfo(Guid.NewGuid(), "Add tests", null, "Luna", "openai", "gpt-6-luna", "Medium", PromptType.Task, DateTime.UtcNow,
            ScopeNames: new[] { "Core", "Core.Tests" }, ScopePatterns: new[] { "src/WonderBuild.Core/**", "tests/WonderBuild.Core.Tests/**" });

        var record = TaskLifecycleMapper.ToTaskRecord(start, Guid.NewGuid(), 1, "Add tests");

        Assert.Equal(new[] { "src/WonderBuild.Core/**", "tests/WonderBuild.Core.Tests/**" }, record.ScopePatterns);
        Assert.Equal(new[] { "Core", "Core.Tests" }, record.ToHeaderRecord().ScopeNames);
    }

    [Theory]
    [InlineData(PromptType.Task, true)]
    [InlineData(PromptType.Bug, true)]
    [InlineData(PromptType.Ask, false)]
    [InlineData(PromptType.Plan, false)]
    public void ToTaskRecord_MarksTaskPipelineRuns_AndTheHeaderCarriesIt(PromptType type, bool expected)
    {
        var start = new TaskStartInfo(Guid.NewGuid(), "Fix the crash", null, "Luna", "openai", "gpt-6-luna", "Medium", type, DateTime.UtcNow);

        var record = TaskLifecycleMapper.ToTaskRecord(start, Guid.NewGuid(), 1, "Fix the crash");

        Assert.Equal(expected, record.RanTaskPipeline);
        Assert.Equal(expected, record.ToHeaderRecord().RanTaskPipeline);
        Assert.Equal(type, RecordedPromptType.Of(record));
    }
}
