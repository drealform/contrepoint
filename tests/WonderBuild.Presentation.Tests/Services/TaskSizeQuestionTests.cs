using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

/// <summary>What the user is told when a task's design has many changes; closing the question stops the task.</summary>
public sealed class TaskSizeQuestionTests
{
    [Theory]
    [InlineData(false, "Plan mode")]
    [InlineData(true, "Re-plan")] // a plan's task is split in its plan
    public async Task It_recommends_smaller_tasks_and_goes_on_only_when_told_to(bool isPlanTask, string advice)
    {
        var dialog = new Dialog();
        var pipeline = PresentationHost.Create(services => services.AddSingleton<IUserConfirmationService>(dialog))
            .GetRequiredService<PromptPipelineCoordinator>();

        dialog.Answer = "Generate anyway";
        Assert.True(await pipeline.ConfirmTaskSizeAsync(18, isPlanTask, CancellationToken.None));
        dialog.Answer = null; // closed
        Assert.False(await pipeline.ConfirmTaskSizeAsync(18, isPlanTask, CancellationToken.None));

        Assert.Contains("18 changes", dialog.Message);
        Assert.Contains(advice, dialog.Message);
        Assert.Equal("Stop", dialog.Choices[^1]);
    }

    private sealed class Dialog : IUserConfirmationService
    {
        public string? Answer { get; set; }
        public string Message { get; private set; } = string.Empty;
        public IReadOnlyList<string> Choices { get; private set; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> ChooseAsync(string title, string message, IReadOnlyList<string> choices, CancellationToken ct = default)
        {
            Message = message;
            Choices = choices;
            return Task.FromResult(Answer == null ? choices.Count - 1 : choices.ToList().IndexOf(Answer));
        }
    }
}
