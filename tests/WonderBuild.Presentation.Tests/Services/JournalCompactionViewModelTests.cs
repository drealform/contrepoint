using WonderBuild.Core.History;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.PromptCache;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.ViewModels.Components;
using WonderBuild.Tests.Shared;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class JournalCompactionViewModelTests
{
    private static async Task<(JournalCompactionViewModel Vm, CountingModel Model, StubConfirmation Confirmation)> Create(bool confirm)
    {
        var repo = new EphemeralInMemorySessionRepository();
        var history = new SessionHistoryService(repo);
        var session = await history.CreateNewSessionAsync("s");
        for (int i = 1; i <= 2; i++)
        {
            await repo.SaveTaskAsync(new TaskRecord
            {
                Id = Guid.NewGuid(), SessionId = session.Id, Sequence = i, Title = $"Q{i}", UserPrompt = $"Q{i}",
                StartedAtUtc = DateTime.UtcNow, CompletedAtUtc = DateTime.UtcNow, Status = TaskRunStatus.Completed, PromptType = "Ask"
            });
        }

        var model = new CountingModel();
        var confirmation = new StubConfirmation(confirm);
        var compactor = new JournalCompactor(new ConversationJournalCoordinator(repo, history), history, TestPrompts.Catalog, model);
        return (new JournalCompactionViewModel(compactor, confirmation, () => new StubProfiles()), model, confirmation);
    }

    [Fact]
    public async Task Declining_the_confirmation_makes_no_model_call()
    {
        var (vm, model, confirmation) = await Create(confirm: false);

        await vm.CompactJournalAsync();

        Assert.Equal(1, confirmation.Calls);
        Assert.Equal(0, model.Calls);
        Assert.Equal(string.Empty, vm.StatusText);
    }

    [Fact]
    public async Task Confirming_compacts_and_reports_how_many_runs_were_summarised()
    {
        var (vm, model, _) = await Create(confirm: true);

        await vm.CompactJournalAsync();

        Assert.Equal(1, model.Calls);
        Assert.Equal("Journal compacted: 1 run summarised.", vm.StatusText);
        Assert.False(vm.IsCompacting);
    }

    private sealed class CountingModel : IJournalCompactionModel
    {
        public int Calls { get; private set; }

        public Task<string> CompleteAsync(
            ModelProviderConfig profile, string? reasoningEffort, IReadOnlyList<LlmChatMessage> messages, string phaseName,
            CancellationToken ct)
        {
            Calls++;
            return Task.FromResult("Summary.");
        }
    }

    private sealed class StubConfirmation(bool answer) : IUserConfirmationService
    {
        public int Calls { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(answer);
        }

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) =>
            Task.FromResult(answer ? 0 : 1);
    }

    private sealed class StubProfiles : IAgentProfileProvider
    {
        public ModelProviderConfig? GetActiveProfileConfig() => new() { ProfileName = "Test" };
        public string SelectedReasoningLevel => "Medium";
    }
}
