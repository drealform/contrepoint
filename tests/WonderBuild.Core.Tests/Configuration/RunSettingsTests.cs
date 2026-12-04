using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;

namespace WonderBuild.Core.Tests.Configuration;

public sealed class RunSettingsTests
{
    private static UserSettings Settings() => new()
    {
        ActiveProfileName = "Flash",
        LimitFileInventoryToScope = false, // the non-default, so the capture is seen to carry it
        NarrowPhase2Outline = true,
        MutationSynthesisMode = MutationSynthesisMode.Batch,
        AgentProfiles = new List<ModelProviderConfig>
        {
            new() { ProfileName = "Flash", FallbackProfileName = "Pro" },
            new() { ProfileName = "Pro" }
        }
    };

    [Fact]
    public void Captures_the_values_a_run_depends_on()
    {
        var run = RunSettings.Capture(Settings());

        Assert.False(run.LimitFileInventoryToScope);
        Assert.True(run.NarrowPhase2Outline);
        Assert.Equal(MutationSynthesisMode.Batch, run.MutationSynthesisMode);
        Assert.Equal("Flash", run.ActiveProfile?.ProfileName);
        Assert.Equal("Pro", run.FindProfile("pro")?.ProfileName);
    }

    [Fact]
    public void The_file_inventory_is_limited_to_the_scope_unless_said_otherwise()
    {
        var omitted = new RunSettings(new List<ModelProviderConfig>(), null, false, MutationSynthesisMode.Batch, true);
        Assert.True(omitted.LimitFileInventoryToScope);
    }

    [Fact]
    public void Settings_changed_after_the_run_started_do_not_reach_it()
    {
        var settings = Settings();
        var run = RunSettings.Capture(settings);

        settings.AgentProfiles.RemoveAt(1);
        settings.AgentProfiles.Add(new ModelProviderConfig { ProfileName = "Argon" });
        settings.ActiveProfileName = "Argon";
        settings.MutationSynthesisMode = MutationSynthesisMode.Parallel;

        Assert.Equal(new[] { "Flash", "Pro" }, run.AgentProfiles.Select(p => p.ProfileName));
        Assert.Equal("Flash", run.ActiveProfile?.ProfileName);
        Assert.Equal(MutationSynthesisMode.Batch, run.MutationSynthesisMode);
    }

    [Fact]
    public void A_plan_task_can_run_on_its_own_profile_and_an_unknown_or_missing_one_falls_back_to_the_first_configured()
    {
        Assert.Equal("Pro", RunSettings.Capture(Settings(), profileName: "Pro").ActiveProfile?.ProfileName);

        var unknown = RunSettings.Capture(Settings(), profileName: "Gone");
        var none = RunSettings.Capture(new UserSettings { ActiveProfileName = "" , AgentProfiles = Settings().AgentProfiles });

        Assert.Equal("Flash", unknown.ActiveProfile?.ProfileName);
        Assert.Equal("Flash", none.ActiveProfile?.ProfileName);
        Assert.Null(RunSettings.Capture(new UserSettings { AgentProfiles = new() }).ActiveProfile);
    }
}
