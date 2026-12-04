using WonderBuild.Core.Configuration;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>The Architecture DAG switch in user settings (the DAG itself is tested in WonderBuild.Architecture.Tests).</summary>
public sealed class ArchitectureDagSettingTests
{
    [Fact]
    public void EnableArchitectureDag_DefaultsToTrue_AndRoundTripsInSettingsJson()
    {
        var defaults = new UserSettings();
        Assert.True(defaults.EnableArchitectureDag);

        var options = UserSettingsJsonContext.CreateOptions();
        string json = System.Text.Json.JsonSerializer.Serialize(new UserSettings { EnableArchitectureDag = false }, options);
        var restored = System.Text.Json.JsonSerializer.Deserialize<UserSettings>(json, options);

        Assert.NotNull(restored);
        Assert.False(restored!.EnableArchitectureDag);

        // A settings file without the key (written before it existed) gets the default: on.
        var old = System.Text.Json.JsonSerializer.Deserialize<UserSettings>("{}", options);
        Assert.True(old!.EnableArchitectureDag);
    }
}
