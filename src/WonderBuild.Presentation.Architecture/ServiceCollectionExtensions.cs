using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Architecture;
using WonderBuild.Architecture.Llm;
using WonderBuild.Architecture.Staleness;
using WonderBuild.Presentation.Abstractions;

namespace WonderBuild.Presentation.Architecture;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Architecture DAG tab: its view model (also the <see cref="IArchTabCoordinator"/> the host talks to),
    /// the staleness evaluator and the on-demand Level 1 extraction and Refine services. The host bridge
    /// (<see cref="IArchHostBridge"/>) comes from <c>AddBrainPresentation</c>.
    /// </summary>
    public static IServiceCollection AddBrainPresentationArchitecture(this IServiceCollection services)
    {
        services.AddSingleton<ArchStalenessEvaluator>();
        services.AddSingleton<ArchLevel1ExtractionService>();
        services.AddSingleton<ArchSubsystemRefineService>();

        services.AddSingleton<ArchTabViewModel>();
        services.AddSingleton<IArchTabCoordinator>(sp => sp.GetRequiredService<ArchTabViewModel>());

        return services;
    }
}
