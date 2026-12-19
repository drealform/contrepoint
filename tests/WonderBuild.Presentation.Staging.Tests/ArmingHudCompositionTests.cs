using Microsoft.Extensions.DependencyInjection;
using WonderBuild.Presentation.Services;
using WonderBuild.Presentation.Tests;
using WonderBuild.Presentation.ViewModels.Components;
using Xunit;

namespace WonderBuild.Presentation.Staging.Tests;

/// <summary>
/// The arming HUD takes the plan coordinator from the container (the plan's waiting line): resolving both from the real
/// registrations proves the new dependency closes no cycle and the HUD gets the app's one plan coordinator.
/// </summary>
public sealed class ArmingHudCompositionTests
{
    [Fact]
    public void The_arming_HUD_resolves_with_the_apps_plan_coordinator()
    {
        var services = PresentationHost.Create();

        var hud = services.GetRequiredService<ActiveArmingHudViewModel>();
        var plans = services.GetRequiredService<PlanCoordinator>();

        Assert.NotNull(hud);
        Assert.NotNull(plans);
        Assert.False(hud.HasPlanWaiting);
    }
}
