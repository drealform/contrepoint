using System.Text.Json;
using WonderBuild.Core.Audio;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Schemas;
using WonderBuild.Core.Models;
using Xunit;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>The generated settings metadata must read and write exactly the JSON the reflection metadata did.</summary>
public sealed class UserSettingsJsonContextTests
{
    private static readonly JsonSerializerOptions Reflection = new() { WriteIndented = true };

    private static UserSettings Populated() => new()
    {
        ActiveProfileName = "Fast",
        GraphTheme = CelestialGraphTheme.AquinasNaturalLaw,
        MutationSynthesisMode = MutationSynthesisMode.Batch,
        TaskCircleDecorator = TaskCircleDecoratorStyle.LissajousCurve,
        SelectedNarrator = NarratorType.EdgeNeural,
        SoundTheme = CueSoundTheme.MusicaUniversalis,
        ReadingVolumePercent = 65,
        EffectsVolumePercent = 40,
        NotifyOnTaskSynthesized = false,
        DefaultCollapseSeverityThreshold = ChallengeSeverity.Minor,
        DefaultMutationExpandThreshold = MutationExpandThreshold.Integration,
        DefaultAttachmentPhases = AttachmentPhases.Discovery | AttachmentPhases.CodeGen,
        HistoryDatabasePath = null,
        GlobalFontSizeOffset = -2,
        CodexZoomScale = 1.3,
        AgentProfiles =
        {
            new ModelProviderConfig { ProfileName = "Fast", ModelName = "m1", MaxOutputTokens = 4096, DiscoveryProfileName = "Cheap", SynthesisReasoningEffort = "High" },
            new ModelProviderConfig { ProfileName = "Cheap", BaseUrl = "http://localhost:1234", UseStreaming = false }
        }
    };

    [Fact]
    public void Writes_the_same_json_as_reflection()
    {
        var settings = Populated();

        Assert.Equal(
            JsonSerializer.Serialize(settings, Reflection),
            JsonSerializer.Serialize(settings, UserSettingsJsonContext.CreateOptions()));
    }

    [Fact]
    public void Reads_reflection_json_back_unchanged()
    {
        string json = JsonSerializer.Serialize(Populated(), Reflection);

        var read = JsonSerializer.Deserialize<UserSettings>(json, UserSettingsJsonContext.CreateOptions());

        Assert.Equal(json, JsonSerializer.Serialize(read, Reflection));
    }

    [Fact]
    public void Uses_the_generated_metadata_for_the_settings()
    {
        var info = UserSettingsJsonContext.CreateOptions().GetTypeInfo(typeof(UserSettings));

        Assert.Same(UserSettingsJsonContext.Default, info.OriginatingResolver);
    }

    [Fact]
    public void EnableArchitectureDag_DefaultsToTrue_AndRoundTripsInSettingsJson()
    {
        Assert.True(new UserSettings().EnableArchitectureDag);

        var options = UserSettingsJsonContext.CreateOptions();
        string json = JsonSerializer.Serialize(new UserSettings { EnableArchitectureDag = false }, options);
        var restored = JsonSerializer.Deserialize<UserSettings>(json, options);
        Assert.NotNull(restored);
        Assert.False(restored!.EnableArchitectureDag);

        var old = JsonSerializer.Deserialize<UserSettings>("{}", options);
        Assert.True(old!.EnableArchitectureDag);
    }
}
