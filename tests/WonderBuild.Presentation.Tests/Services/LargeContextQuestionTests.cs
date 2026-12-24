using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.History;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>The large-context question is asked until the first Yes, once per session.</summary>
public sealed class LargeContextQuestionTests
{
    [Fact]
    public async Task It_is_asked_until_the_first_yes_and_again_in_a_new_session()
    {
        var dialog = new Answers(false, true, false);
        var host = PresentationHost.Create(services => services.AddSingleton<IUserConfirmationService>(dialog));
        var pipeline = host.GetRequiredService<PromptPipelineCoordinator>();
        var history = host.GetRequiredService<SessionHistoryService>();
        await history.CreateNewSessionAsync();

        Assert.False(await pipeline.ConfirmLargeContextAsync(162_000, CancellationToken.None)); // a No is not remembered
        Assert.True(await pipeline.ConfirmLargeContextAsync(162_000, CancellationToken.None));
        Assert.True(await pipeline.ConfirmLargeContextAsync(900_000, CancellationToken.None));
        Assert.Equal(2, dialog.Messages.Count);
        Assert.Contains($"{162_000:N0} tokens", dialog.Messages[0]);
        Assert.Contains("this session won't ask again", dialog.Messages[0]);

        await history.CreateNewSessionAsync();
        Assert.False(await pipeline.ConfirmLargeContextAsync(162_000, CancellationToken.None));
        Assert.Equal(3, dialog.Messages.Count);
    }

    private sealed class Answers(params bool[] answers) : IUserConfirmationService
    {
        public List<string> Messages { get; } = new();

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
        {
            Messages.Add(message);
            return Task.FromResult(answers[Messages.Count - 1]);
        }

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
