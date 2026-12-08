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
    Task RetryMutationSynthesisAsync(
        ScopedMutationId targetId,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default,
        IReadOnlyList<string>? contextFiles = null);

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
