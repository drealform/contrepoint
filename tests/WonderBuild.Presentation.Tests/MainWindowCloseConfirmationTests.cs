using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.ViewModels;

namespace WonderBuild.Presentation.Tests;

public sealed class MainWindowCloseConfirmationTests
{
    private static IServiceProvider CreateServices() => PresentationHost.Create();

    [Theory]
    [InlineData("", false, false)]
    [InlineData("   ", false, false)]
    [InlineData("Refactor this architecture", false, true)]
    [InlineData("", true, true)]
    public void ShouldConfirmClose_EvaluatesPromptAndExecutionState(string prompt, bool isGenerating, bool expectedConfirm)
    {
        var sp = CreateServices();
        var mainVm = sp.GetRequiredService<MainWindowViewModel>();

        mainVm.UserPrompt = prompt;
        mainVm.PromptExecution.PipelineCoordinator.IsGenerating = isGenerating;

        Assert.Equal(expectedConfirm, mainVm.ShouldConfirmClose());
    }
}
