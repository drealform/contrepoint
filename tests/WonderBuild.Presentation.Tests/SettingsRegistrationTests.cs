using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Core.Configuration;
using WonderBuild.Presentation;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The app has one settings object. Readers get it as <see cref="IUserSettingsSource"/>, writers as
/// <see cref="UserSettingsManager"/>; if the two ever resolved to different objects, a save would not reach the readers
/// and settings would stop applying live.
/// </summary>
public sealed class SettingsRegistrationTests
{
    [Fact]
    public void The_app_registration_hands_out_the_process_settings_to_readers_and_writers()
    {
        using var services = new ServiceCollection().AddBrainPresentation().BuildServiceProvider();

        Assert.Same(UserSettingsManager.Instance, services.GetRequiredService<UserSettingsManager>());
        Assert.Same(UserSettingsManager.Instance, services.GetRequiredService<IUserSettingsSource>());
    }

    [Fact]
    public void A_test_container_has_its_own_settings_and_readers_see_the_same_object()
    {
        var services = PresentationHost.Create();
        var settings = services.GetRequiredService<UserSettingsManager>();

        Assert.NotSame(UserSettingsManager.Instance, settings);
        Assert.Same(settings, services.GetRequiredService<IUserSettingsSource>());
    }
}
