using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests;

public sealed class AgentProfileMapperTests
{
    private static ModelProviderConfig Config(string profileName) => new()
    {
        ProfileName = profileName,
        ProviderId = "openai",
        ModelName = "gpt-4o"
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AgentProfileMapper_Roundtrips_SendJsonSchemaInPrompt(bool expectedValue)
    {
        var config = Config("Test Agent") with { UseStrictJsonSchema = true, SendJsonSchemaInPrompt = expectedValue };

        var itemVm = new AgentProfileItemViewModel(config);
        Assert.Equal(expectedValue, itemVm.SendJsonSchemaInPrompt);

        var mappedConfig = itemVm.ToConfig();
        Assert.Equal(expectedValue, mappedConfig.SendJsonSchemaInPrompt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AgentProfileMapper_Roundtrips_KeepProxyChats(bool expectedValue)
    {
        var itemVm = new AgentProfileItemViewModel(Config("Gateway Agent") with { KeepProxyChats = expectedValue });
        Assert.Equal(expectedValue, itemVm.KeepProxyChats);

        itemVm.KeepProxyChats = !expectedValue;
        Assert.Equal(!expectedValue, itemVm.ToConfig().KeepProxyChats);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AgentProfileMapper_Roundtrips_CacheRunContext(bool expectedValue)
    {
        var itemVm = new AgentProfileItemViewModel(Config("Gateway Agent") with { CacheRunContext = expectedValue });
        Assert.Equal(expectedValue, itemVm.CacheRunContext);

        itemVm.CacheRunContext = !expectedValue;
        Assert.Equal(!expectedValue, itemVm.ToConfig().CacheRunContext);
    }

    [Fact]
    public void CacheRunContext_IsOffByDefault()
    {
        Assert.False(new WonderBuild.Core.Llm.ModelProviderConfig().CacheRunContext);
        Assert.False(new AgentProfileItemViewModel(Config("Fresh")).CacheRunContext);
    }

    [Fact]
    public void AgentProfileItemViewModel_WhenUseStrictJsonSchemaIsFalse_EnforcesSendJsonSchemaInPromptIsTrue()
    {
        var config = Config("NoSchemaApiAgent") with { UseStrictJsonSchema = false, SendJsonSchemaInPrompt = false };

        var itemVm = new AgentProfileItemViewModel(config);
        Assert.False(itemVm.UseStrictJsonSchema);
        Assert.True(itemVm.SendJsonSchemaInPrompt);

        // Attempting to set SendJsonSchemaInPrompt to false while strict schema is off should stay true
        itemVm.SendJsonSchemaInPrompt = false;
        Assert.True(itemVm.SendJsonSchemaInPrompt);

        var mapped = itemVm.ToConfig();
        Assert.False(mapped.UseStrictJsonSchema);
        Assert.True(mapped.SendJsonSchemaInPrompt);

        // Toggling strict json schema off after construction forces it to true as well
        var toggled = new AgentProfileItemViewModel(Config("ToggleAgent") with { UseStrictJsonSchema = true, SendJsonSchemaInPrompt = false });
        Assert.True(toggled.UseStrictJsonSchema);
        Assert.False(toggled.SendJsonSchemaInPrompt);
        toggled.UseStrictJsonSchema = false;
        Assert.True(toggled.SendJsonSchemaInPrompt);
    }

    [Theory]
    [InlineData("Flash Triage", "Low", "Flash Triage", "Low")] // values round-trip
    [InlineData(null, null, "[None]", "[Use Selected]")] // null shows the placeholder options, config stays null
    [InlineData(null, "None", "[None]", "None")] // explicit "None" effort is preserved
    public void AgentProfileMapper_Roundtrips_DiscoveryAndSynthesisPhaseSettings(string? profile, string? effort, string vmProfile, string vmEffort)
    {
        var config = Config("Planner Agent") with
        {
            DiscoveryProfileName = profile,
            DiscoveryReasoningEffort = effort,
            SynthesisProfileName = profile,
            SynthesisReasoningEffort = effort
        };

        var itemVm = new AgentProfileItemViewModel(config);
        Assert.Equal(vmProfile, itemVm.DiscoveryProfileName);
        Assert.Equal(vmEffort, itemVm.DiscoveryReasoningEffort);
        Assert.Equal(vmProfile, itemVm.SynthesisProfileName);
        Assert.Equal(vmEffort, itemVm.SynthesisReasoningEffort);

        var mappedConfig = itemVm.ToConfig();
        Assert.Equal(profile, mappedConfig.DiscoveryProfileName);
        Assert.Equal(effort, mappedConfig.DiscoveryReasoningEffort);
        Assert.Equal(profile, mappedConfig.SynthesisProfileName);
        Assert.Equal(effort, mappedConfig.SynthesisReasoningEffort);
    }

    [Fact]
    public void AgentProfileMapper_KeepsDiscoveryAndSynthesisSettingsApart()
    {
        // The Theory above feeds both phases the same values; distinct values catch a Discovery/Synthesis cross-wiring.
        var config = Config("Planner Agent") with
        {
            DiscoveryProfileName = "Flash Triage",
            DiscoveryReasoningEffort = "Low",
            SynthesisProfileName = "Pro Synth",
            SynthesisReasoningEffort = "High"
        };

        var itemVm = new AgentProfileItemViewModel(config);
        Assert.Equal("Flash Triage", itemVm.DiscoveryProfileName);
        Assert.Equal("Low", itemVm.DiscoveryReasoningEffort);
        Assert.Equal("Pro Synth", itemVm.SynthesisProfileName);
        Assert.Equal("High", itemVm.SynthesisReasoningEffort);

        var mappedConfig = itemVm.ToConfig();
        Assert.Equal("Flash Triage", mappedConfig.DiscoveryProfileName);
        Assert.Equal("Low", mappedConfig.DiscoveryReasoningEffort);
        Assert.Equal("Pro Synth", mappedConfig.SynthesisProfileName);
        Assert.Equal("High", mappedConfig.SynthesisReasoningEffort);
    }
}
