using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Staging.Abstractions;
using WonderBuild.Presentation.Staging.Coordination;
using WonderBuild.Presentation.Staging.Services;
using WonderBuild.Presentation.Staging.ViewModels.Components;
using WonderBuild.Presentation.Staging.ViewModels.Manuscript;

namespace WonderBuild.Presentation.Staging;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddBrainPresentationStaging(this IServiceCollection services)
    {
        services.AddSingleton<IStagingGraphBuilder, StagingGraphBuilder>();
        services.AddSingleton<IMutationStagingDispatcher, MutationStagingDispatcher>();

        // Each task's staging session owns its change queue and workflow engine; the rest of the app acts on the
        // selected session's engine.
        services.AddSingleton<ITaskStagingSessionFactory, TaskStagingSessionFactory>();
        services.AddSingleton<IStagingSessions, StagingSessions>();
        services.AddSingleton<IMutationWorkflowEngine, SelectedSessionWorkflowEngine>();
        services.AddSingleton<IStagingBranchSynthesisService, MutationBranchSynthesisService>();
        services.AddSingleton<IMutationBranchSynthesisService>(sp => sp.GetRequiredService<IStagingBranchSynthesisService>());

        services.AddSingleton<StagingAreaCoordinatorViewModel>();
        services.AddSingleton<IStagingAreaCoordinator>(sp => sp.GetRequiredService<StagingAreaCoordinatorViewModel>());

        services.AddSingleton<LinearManuscriptCoordinator>();
        services.AddSingleton<ILinearManuscriptCoordinator>(sp => sp.GetRequiredService<LinearManuscriptCoordinator>());
        
        services.AddSingleton<InspectionFocusModalViewModel>();
        services.AddSingleton<IInspectionFocusModal>(sp => sp.GetRequiredService<InspectionFocusModalViewModel>());

        return services;
    }
}