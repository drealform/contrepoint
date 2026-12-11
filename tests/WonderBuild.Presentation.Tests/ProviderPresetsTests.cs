using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels.Settings;

namespace WonderBuild.Presentation.Tests;

public sealed class ProviderPresetsTests
{
    private static ModelProviderConfig Config(string provider, string? baseUrl = null) => new()
    {
        ProfileName = "P",
        ProviderId = provider,
        ModelName = "m",
        BaseUrl = baseUrl
    };

    [Theory]
    [InlineData("openai", null, "OpenAI API")]
    [InlineData("openai", "https://api.openai.com/v1", "OpenAI API")]
    [InlineData("anthropic", null, "Claude API")]
    [InlineData("gemini", null, "Gemini API")]
    [InlineData("openai", "https://api.meta.ai/v1", "Meta Model API")]
    [InlineData("openai", "http://127.0.0.1:8000/v1", "Local proxy (kept chats)")]
    [InlineData("openai", "http://localhost:8000/v1", "Local proxy (kept chats)")]
    [InlineData("ollama", "http://localhost:11434", "Ollama")]
    [InlineData("deepseek", null, "Other API (tool calling)")]
    [InlineData("openai", "https://openrouter.ai/api/v1", "Other API (tool calling)")]
    public void Detect_ChoosesTheEntryForTheEndpoint(string provider, string? baseUrl, string expected) =>
        Assert.Equal(expected, ProviderPresets.Detect(provider, baseUrl).Name);

    [Fact]
    public void AChosenPreset_WritesEveryFlag_AndReadsBackAsItself()
    {
        var profile = new AgentProfileItemViewModel(Config("openai", "https://api.meta.ai/v1"));

        profile.ProviderPresetName = "Meta Model API + cache";

        Assert.False(profile.UseStrictJsonSchema);
        Assert.True(profile.SendJsonSchemaInPrompt);
        Assert.False(profile.SupportsForcedToolChoice);
        Assert.True(profile.CacheRunContext);
        Assert.True(profile.CacheDiscoveryOutline);
        Assert.True(profile.WarmRunContextCache);
        Assert.False(profile.HasNone);
        Assert.True(profile.HasMinimal);
        Assert.Equal("Meta Model API + cache", profile.ProviderPresetName);
        Assert.True(profile.ToConfig().WarmRunContextCache);
    }

    [Fact]
    public void ASavedProfile_KeepsItsFlags_WhenItLoads()
    {
        // Proxy-Flash as saved: reuse on, kept chats off, which no entry has.
        var saved = Config("openai", "http://127.0.0.1:8000/v1") with
        {
            SupportsForcedToolChoice = false, UseStrictJsonSchema = true, SendJsonSchemaInPrompt = true,
            KeepProxyChats = false, CacheRunContext = true
        };

        var profile = new AgentProfileItemViewModel(saved);

        Assert.False(profile.KeepProxyChats);
        Assert.True(profile.CacheRunContext);
        Assert.Equal(ProviderPresets.CustomName, profile.ProviderPresetName);
    }

    [Fact]
    public void ANewBaseUrl_AppliesTheDetectedEntry_WhenTheFlagsMatchedOne()
    {
        var profile = new AgentProfileItemViewModel(Config("openai"));
        profile.ProviderPresetName = "OpenAI API";

        profile.BaseUrl = "https://api.meta.ai/v1";

        Assert.Equal("Meta Model API", profile.ProviderPresetName);
        Assert.False(profile.SupportsForcedToolChoice);
        Assert.False(profile.HasNone);
    }

    [Fact]
    public void CustomFlags_AreNeverReplaced_ByADetectedEntry()
    {
        var profile = new AgentProfileItemViewModel(Config("openai"));
        profile.ProviderPresetName = "OpenAI API";
        profile.KeepProxyChats = true; // matches no entry: Custom

        profile.BaseUrl = "https://api.meta.ai/v1";

        Assert.Equal(ProviderPresets.CustomName, profile.ProviderPresetName);
        Assert.True(profile.KeepProxyChats);
        Assert.True(profile.SupportsForcedToolChoice);
    }

    [Fact]
    public void CustomChosenByHand_IsNeverReplaced_EvenWhileTheFlagsMatchAnEntry()
    {
        var profile = new AgentProfileItemViewModel(Config("openai"));
        profile.ProviderPresetName = "OpenAI API";
        profile.ProviderPresetName = ProviderPresets.CustomName;

        profile.BaseUrl = "https://api.meta.ai/v1";

        Assert.True(profile.SupportsForcedToolChoice);
        Assert.Equal(ProviderPresets.CustomName, profile.ProviderPresetName);
    }

    [Fact]
    public void Match_PrefersTheEntryMeantForTheProvider_OverAnotherWithTheSameFlags()
    {
        var claude = new AgentProfileItemViewModel(Config("anthropic"));
        claude.ProviderPresetName = "Claude API";
        var gemini = new AgentProfileItemViewModel(Config("gemini"));
        gemini.ProviderPresetName = "Claude API"; // the same flags as Gemini API

        Assert.Equal("Claude API", claude.ProviderPresetName);
        Assert.Equal("Gemini API", gemini.ProviderPresetName);
    }

    [Fact]
    public void ANewProfile_GetsTheEntryForItsEndpoint()
    {
        var section = new AgentProfilesSettingsSectionViewModel(TestSettings.NewManager());

        section.AddProfileCommand.Execute(null);

        Assert.Equal("OpenAI API", section.SelectedProfile!.ProviderPresetName);
    }

    [Theory]
    [InlineData("Local proxy (kept chats)")]
    [InlineData("Local proxy")]
    public void LocalProxyPresets_OfferNeitherNoneNorMinimal(string name)
    {
        var preset = ProviderPresets.FindPreset(name)!;

        Assert.False(preset.HasNone);
        Assert.False(preset.HasMinimal);
    }
}
