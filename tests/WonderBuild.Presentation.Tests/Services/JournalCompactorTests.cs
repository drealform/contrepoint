using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Core.Prompts;
using WonderBuild.Presentation.Services;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class JournalCompactorTests
{
    private static readonly ModelProviderConfig Profile = new() { ProfileName = "Test" };

    private static TaskRecord Run(Guid sessionId, int sequence, string prompt) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        Sequence = sequence,
        Title = prompt,
        UserPrompt = prompt,
        StartedAtUtc = DateTime.UtcNow,
        CompletedAtUtc = DateTime.UtcNow,
        Status = TaskRunStatus.Completed,
        PromptType = "Ask",
        GraphJson = TaskSnapshotSerializer.Serialize(new TaskGraphSnapshot() with { RawAgentResponse = $"Answer to {prompt}" })
    };

    private static async Task<(JournalCompactor Compactor, ConversationJournalCoordinator Journal, SessionHistoryService History, FakeModel Model, List<TaskRecord> Runs, EphemeralInMemorySessionRepository Repo)>
        Create(params string[] prompts)
    {
        var repo = new EphemeralInMemorySessionRepository();
        var history = new SessionHistoryService(repo);
        var session = await history.CreateNewSessionAsync("s");
        var runs = prompts.Select((p, i) => Run(session.Id, i + 1, p)).ToList();
        foreach (var run in runs) await repo.SaveTaskAsync(run);

        var journal = new ConversationJournalCoordinator(repo, history);
        var model = new FakeModel();
        return (new JournalCompactor(journal, history, TestPrompts.Catalog, model), journal, history, model, runs, repo);
    }

    [Fact]
    public async Task Compacting_sends_the_older_runs_and_the_summary_replaces_them_in_the_journal()
    {
        var (compactor, journal, history, model, runs, _) = await Create("First question", "Second question", "Latest question");

        var (result, count) = await compactor.CompactAsync(Profile, null);

        Assert.Equal(JournalCompactionResult.Compacted, result);
        Assert.Equal(2, count);
        Assert.Equal(TestPrompts.Catalog.Get(PromptIds.AskJournalCompact), model.Messages![0].Content);
        Assert.Contains("First question", model.Messages[1].Content);
        Assert.DoesNotContain("Latest question", model.Messages[1].Content);

        string text = await journal.BuildCurrentSessionJournalAsync();
        Assert.Contains("SUMMARY OF EARLIER RUNS", text);
        Assert.DoesNotContain("First question", text);
        Assert.Contains("Latest question", text);
        Assert.Equal(new[] { runs[0].Id, runs[1].Id }, history.ActiveSession!.JournalCompaction!.TaskIds);
    }

    [Fact]
    public async Task A_second_compaction_merges_the_earlier_summary_and_keeps_its_runs_covered()
    {
        var (compactor, _, history, model, runs, repo) = await Create("One", "Two", "Three");
        await compactor.CompactAsync(Profile, null);
        await repo.SaveTaskAsync(Run(history.ActiveSession!.Id, 4, "Four"));

        await compactor.CompactAsync(Profile, null);

        Assert.Contains("SUMMARY OF EARLIER RUNS", model.Messages![1].Content);
        Assert.Equal(new[] { runs[0].Id, runs[1].Id, runs[2].Id }, history.ActiveSession!.JournalCompaction!.TaskIds);
    }

    [Fact]
    public async Task With_one_run_there_is_nothing_to_compact_and_no_model_call()
    {
        var (compactor, _, history, model, _, _) = await Create("Only question");

        var (result, _) = await compactor.CompactAsync(Profile, null);

        Assert.Equal(JournalCompactionResult.NothingToCompact, result);
        Assert.Null(model.Messages);
        Assert.Null(history.ActiveSession!.JournalCompaction);
    }

    [Fact]
    public async Task An_empty_summary_fails_and_stores_nothing()
    {
        var (compactor, _, history, model, _, _) = await Create("One", "Two");
        model.Answer = "   ";

        await Assert.ThrowsAsync<InvalidOperationException>(() => compactor.CompactAsync(Profile, null));

        Assert.Null(history.ActiveSession!.JournalCompaction);
    }

    private sealed class FakeModel : IJournalCompactionModel
    {
        public IReadOnlyList<LlmChatMessage>? Messages { get; private set; }
        public string Answer { get; set; } = "SUMMARY OF EARLIER RUNS";

        public Task<string> CompleteAsync(
            ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
            CancellationToken ct)
        {
            Messages = messages;
            return Task.FromResult(Answer);
        }
    }
}
