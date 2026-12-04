using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Services;

namespace WonderBuild.Presentation.Tests.Services;

public sealed class PipelineWiringTests
{
    [Fact]
    public void The_correction_pipeline_is_the_one_prompt_pipeline_coordinator()
    {
        // INVARIANT: CorrectionPassService must subscribe to the coordinator that runs the tasks, not a second instance.
        var sp = PresentationHost.Create();

        Assert.Same(sp.GetRequiredService<PromptPipelineCoordinator>(), sp.GetRequiredService<ICorrectionPipeline>());
    }
}
