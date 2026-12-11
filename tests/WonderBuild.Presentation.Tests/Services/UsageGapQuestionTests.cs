using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Orchestration.Pipelines.Phases;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>The question a task asks when the editor could not look up the usages it needs.</summary>
public sealed class UsageGapQuestionTests
{
    private static readonly UsageGap Gap = new(
        new[] { "BillingService.Charge" },
        "the editor has not loaded 7 of 24 C# projects",
        Enumerable.Range(1, 7).Select(i => $"tests/P{i}/P{i}.csproj").ToList());

    [Theory]
    [InlineData(0, UsageGapChoice.Retry)]
    [InlineData(1, UsageGapChoice.ContinueWithout)]
    [InlineData(2, UsageGapChoice.Cancel)]
    public async Task EachButton_MapsToItsChoice_AndClosingTheDialogCancels(int button, UsageGapChoice expected)
    {
        var dialog = new ChoosingConfirmation(button);
        var pipeline = PresentationHost.Create(services => services.AddSingleton<IUserConfirmationService>(dialog))
            .GetRequiredService<PromptPipelineCoordinator>();

        var choice = await pipeline.ResolveUsageGapAsync(Gap, CancellationToken.None);

        Assert.Equal(expected, choice);
        Assert.Equal(PromptPipelineCoordinator.UsagesUnavailableTitle, dialog.Title);
        Assert.Equal(new[] { "Retry", "Run without usages", "Cancel" }, dialog.Choices); // the last is what closing picks
    }

    [Fact]
    public void TheQuestion_NamesTheSymbols_TheReason_AndAtMostFiveProjects()
    {
        string message = PromptPipelineCoordinator.UsageGapMessage(Gap);

        Assert.Contains("BillingService.Charge", message);
        Assert.Contains("the editor has not loaded 7 of 24 C# projects", message);
        Assert.Contains("Not loaded: P1, P2, P3, P4, P5 and 2 more.", message);
        Assert.Contains(".NET SDK", message);
    }

    private sealed class ChoosingConfirmation : IUserConfirmationService
    {
        private readonly int _button;

        public ChoosingConfirmation(int button) => _button = button;

        public string? Title { get; private set; }
        public IReadOnlyList<string>? Choices { get; private set; }

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Title = title;
            Choices = choices;
            return Task.FromResult(_button);
        }
    }
}
