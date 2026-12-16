using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WonderBuild.Core.Models;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Graph;

namespace WonderBuild.Presentation.Staging.Abstractions;

public interface IStagingBranchSynthesisService : IMutationBranchSynthesisService
{
    /// <param name="contextFiles">The change set's hydrated files: the context the code is generated in after a restart.</param>
    /// <param name="readFilesAgain">
    /// Read the files again even while the planning run's context is cached: a change in conflict is regenerated from
    /// the code as it is now, not from the text the run read.
    /// </param>
    Task RetryMutationSynthesisAsync(
        ScopedMutationId targetId,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default,
        IReadOnlyList<string>? contextFiles = null,
        bool readFilesAgain = false);

    /// <param name="contextFiles">The change set's hydrated files: the context the code is generated in after a restart.</param>
    Task SynthesizeMutationsBatchAsync(
        IReadOnlyList<MutationVertex> mutations,
        string taskTitle,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default,
        IReadOnlyList<string>? contextFiles = null);

    Task SynthesizeAlternativeBranchAsync(
        PlanAlternative option,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default);
}
