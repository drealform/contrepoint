using System;
using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Abstractions;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Architecture;
using WonderBuild.Presentation.Staging;
using WonderBuild.Presentation.Staging.Services;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// Builds the real Presentation container with test doubles for every host service.
/// </summary>
internal static class PresentationHost
{
    /// <param name="configure">
    /// Runs after the default doubles and before the Presentation registrations, so it can replace a double
    /// (last registration wins) or supply a service Presentation only adds when missing, such as ISessionRepository.
    /// </param>
    /// <param name="replace">Runs after the Presentation registrations: replaces one of Presentation's own services.</param>
    public static IServiceProvider Create(Action<IServiceCollection>? configure = null, Action<IServiceCollection>? replace = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IUiDispatcher, ImmediateUiDispatcher>();
        services.AddSingleton<IClipboardService, DummyClipboardService>();
        services.AddSingleton<IHostDockingService, DummyHostDockingService>();
        services.AddSingleton<IUserConfirmationService, FakeConfirmationService>();
        services.AddSingleton<ISettingsDialogService, DummySettingsDialogService>();
        services.AddSingleton<IHydrationFilesDialogService, DummyHydrationFilesDialogService>();
        services.AddSingleton<ICommitDialogService, FakeCommitDialogService>();
        services.AddSingleton<ISessionManagerDialogService, FakeSessionManagerDialogService>();
        services.AddSingleton<IPromptDraftStore, InMemoryPromptDraftStore>();
        services.AddSingleton(WonderBuild.Tests.Shared.TestPrompts.Catalog);
        // Each container its own settings, so tests that save settings do not reach each other (they run in parallel).
        services.AddSingleton(WonderBuild.Tests.Shared.TestSettings.NewManager());
        services.AddSingleton<WonderBuild.Core.Audio.Phonon.IPhononVoice, FakePhononVoice>(); // never a real download
        configure?.Invoke(services);
        services.AddBrainPresentationStaging();
        services.AddBrainPresentationArchitecture();
        services.AddBrainPresentation();
        replace?.Invoke(services);
        return services.BuildServiceProvider();
    }
}
