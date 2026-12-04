using System.Collections.Generic;
using System.Threading;
using WonderBuild.Core.Models;

namespace WonderBuild.Core.Orchestration.Pipelines.Stages;

/// <summary>One step of the pipeline. It reads and extends the run, and streams its progress.</summary>
internal interface IPipelineStage
{
    IAsyncEnumerable<PromptExecutionProgress> RunAsync(PipelineRun run, CancellationToken ct);
}
