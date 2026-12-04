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
    Task RetryMutationSynthesisAsync(
        ScopedMutationId targetId,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default);

    Task SynthesizeMutationsBatchAsync(
        IReadOnlyList<MutationVertex> mutations,
        string taskTitle,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default);

    Task SynthesizeAlternativeBranchAsync(
        PlanAlternative option,
        IStagingSynthesisTarget coordinator,
        IAgentProfileProvider agentConfig,
        CancellationToken ct = default);
}
