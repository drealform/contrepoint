using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using WonderBuild.Core.Configuration;
using WonderBuild.Core.Llm;
using WonderBuild.Presentation.ViewModels.Settings;
using Xunit;

namespace WonderBuild.Presentation.Tests;

/// <summary>
/// The key box shows and saves only the stored key: a key from an environment variable is never copied into the
/// store, a cleared box deletes the stored key, and a rename moves it.
/// </summary>
public sealed class AgentProfileApiKeyStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WonderBuildKeyTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _profile = "KeyTest" + Guid.NewGuid().ToString("N")[..8];
    private readonly UserSettingsManager _manager;

    public AgentProfileApiKeyStorageTests()
    {
        _manager = new UserSettingsManager(_root, TestSecretStore.ForThisPlatform());
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(KeyName(_profile), null);
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string KeyName(string profile) => profile.ToUpperInvariant() + "_API_KEY";

    private AgentProfilesSettingsSectionViewModel Load(string profileName)
    {
        var section = new AgentProfilesSettingsSectionViewModel(_manager);
        section.LoadFrom(new UserSettings
        {
            ActiveProfileName = profileName,
            AgentProfiles = { new ModelProviderConfig { ProfileName = profileName, ProviderId = "openai", ModelName = "m" } },
        });
        return section;
    }

    [Fact]
    public async Task A_key_from_an_environment_variable_is_not_shown_or_stored()
    {
        Environment.SetEnvironmentVariable(KeyName(_profile), "env-key");
        var section = Load(_profile);

        Assert.Equal(string.Empty, section.Profiles[0].ApiKey);
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Null(_manager.GetStoredSecret(KeyName(_profile)));
        Assert.Null(_manager.GetStoredSecret(_profile + "_API_KEY"));
    }

    [Fact]
    public void A_key_from_an_environment_variable_is_named_next_to_the_box()
    {
        Environment.SetEnvironmentVariable(KeyName(_profile), "env-key");
        var item = Load(_profile).Profiles[0];

        Assert.StartsWith($"Using the {KeyName(_profile)} environment variable", item.ApiKeyNote);

        item.ApiKey = "typed-key";
        Assert.Contains("never in settings.json", item.ApiKeyNote);
    }

    [Fact]
    public void Without_a_key_the_note_names_the_variable_to_set_and_follows_a_rename()
    {
        var item = Load(_profile).Profiles[0];

        Assert.StartsWith($"Or set the {KeyName(_profile)} environment variable", item.ApiKeyNote);

        item.ProfileName = "Claude Opus";
        Assert.StartsWith("Or set the CLAUDE_OPUS_API_KEY environment variable", item.ApiKeyNote);
    }

    private sealed class LockedStore : WonderBuild.Core.Configuration.Secrets.ISecretStore
    {
        public List<string> Writes { get; } = new();
        public string? Get(string name) =>
            throw new WonderBuild.Core.Configuration.Secrets.SecretStoreException("The keyring is locked.");
        public void Set(string name, string value) => Writes.Add($"set {name}");
        public void Delete(string name) => Writes.Add($"delete {name}");
    }

    [Fact]
    public async Task A_stored_key_that_cannot_be_read_is_named_under_the_box_and_left_alone_by_saving()
    {
        var store = new LockedStore();
        var section = new AgentProfilesSettingsSectionViewModel(new UserSettingsManager(Path.Combine(_root, "locked"), store));
        section.LoadFrom(new UserSettings
        {
            ActiveProfileName = _profile,
            AgentProfiles = { new ModelProviderConfig { ProfileName = _profile, ProviderId = "openai", ModelName = "m" } },
        });
        var item = section.Profiles[0];

        Assert.Equal(string.Empty, item.ApiKey);
        Assert.Equal("The stored key cannot be read: The keyring is locked. Or enter it again here.", item.ApiKeyNote);

        await section.SaveSecretsOrSideEffectsAsync();
        Assert.Empty(store.Writes);

        item.ApiKey = "typed-key";
        Assert.Contains("never in settings.json", item.ApiKeyNote);
    }

    [Fact]
    public async Task A_saved_key_is_stored_under_one_name_and_an_older_copy_is_removed()
    {
        string profile = "Claude Opus " + Guid.NewGuid().ToString("N")[..8];
        _manager.SetSecret(ProfileApiKeyNames.Legacy(profile), "old-key");
        var section = Load(profile);
        Assert.Equal("old-key", section.Profiles[0].ApiKey);

        section.Profiles[0].ApiKey = "new-key";
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Equal("new-key", _manager.GetStoredSecret(ProfileApiKeyNames.Keyring(profile)));
        Assert.Null(_manager.GetStoredSecret(ProfileApiKeyNames.Stored(profile)));
        Assert.Null(_manager.GetStoredSecret(ProfileApiKeyNames.Legacy(profile)));
    }

    private sealed class NoKeyringStore : WonderBuild.Core.Configuration.Secrets.ISecretStore
    {
        public string? Get(string name) => null;
        public void Set(string name, string value) =>
            throw new WonderBuild.Core.Configuration.Secrets.SecretStoreException("No keyring to keep the API key in.");
        public void Delete(string name) { }
    }

    [Fact]
    public async Task Without_a_keyring_saving_a_key_fails_so_Settings_can_say_so()
    {
        var section = new AgentProfilesSettingsSectionViewModel(new UserSettingsManager(Path.Combine(_root, "nokeyring"), new NoKeyringStore()));
        section.LoadFrom(new UserSettings
        {
            ActiveProfileName = _profile,
            AgentProfiles = { new ModelProviderConfig { ProfileName = _profile, ProviderId = "openai", ModelName = "m" } },
        });

        section.Profiles[0].ApiKey = "typed-key";

        await Assert.ThrowsAsync<WonderBuild.Core.Configuration.Secrets.SecretStoreException>(() => section.SaveSecretsOrSideEffectsAsync());
    }

    [Fact]
    public async Task A_cleared_key_is_deleted_from_the_store()
    {
        _manager.SetSecret(KeyName(_profile), "stored-key");
        var section = Load(_profile);
        Assert.Equal("stored-key", section.Profiles[0].ApiKey);

        section.Profiles[0].ApiKey = string.Empty;
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Null(_manager.GetSecret(KeyName(_profile)));
        Assert.Null(_manager.GetStoredProfileApiKey(_profile));
    }

    [Fact]
    public async Task A_deleted_profile_takes_its_key_along_and_leaves_the_others()
    {
        string other = _profile + "Other";
        _manager.SetSecret(KeyName(_profile), "deleted-key");
        _manager.SetSecret(KeyName(other), "kept-key");
        var section = new AgentProfilesSettingsSectionViewModel(_manager);
        section.LoadFrom(new UserSettings
        {
            ActiveProfileName = other,
            AgentProfiles =
            {
                new ModelProviderConfig { ProfileName = _profile, ProviderId = "openai", ModelName = "m" },
                new ModelProviderConfig { ProfileName = other, ProviderId = "openai", ModelName = "m" },
            },
        });

        section.Profiles.Remove(section.Profiles.Single(p => p.ProfileName == _profile));
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Null(_manager.GetSecret(KeyName(_profile)));
        Assert.Null(_manager.GetStoredProfileApiKey(_profile));
        Assert.Equal("kept-key", _manager.GetStoredProfileApiKey(other));
    }

    [Fact]
    public async Task A_renamed_profile_takes_its_key_along()
    {
        _manager.SetSecret(KeyName(_profile), "stored-key");
        var section = Load(_profile);
        string renamed = _profile + "Renamed";

        section.Profiles[0].ProfileName = renamed;
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Equal("stored-key", _manager.GetStoredProfileApiKey(renamed));
        Assert.Null(_manager.GetStoredProfileApiKey(_profile));
    }

    [Fact]
    public async Task Clearing_a_key_removes_both_case_variants_and_the_migrated_account()
    {
        _manager.SetSecret(ProfileApiKeyNames.Stored(_profile), "old-key");
        _manager.SetSecret(ProfileApiKeyNames.Legacy(_profile), "old-key");
        var section = Load(_profile);
        Assert.Equal("old-key", section.Profiles[0].ApiKey);

        section.Profiles[0].ApiKey = string.Empty;
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Null(_manager.GetStoredProfileApiKey(_profile));
        Assert.Null(_manager.GetStoredSecret(ProfileApiKeyNames.Legacy(_profile)));
    }

    [Fact]
    public async Task Two_profiles_with_the_same_old_account_can_save_distinct_keys()
    {
        const string first = "Keyring Smoke";
        const string second = "Keyring-Smoke";
        string[] names = [first, second];
        var settings = new UserSettings { AgentProfiles = names.Select(name => new ModelProviderConfig { ProfileName = name }).ToList() };
        var section = new AgentProfilesSettingsSectionViewModel(_manager);
        _manager.SetSecret(ProfileApiKeyNames.Stored(first), "shared-old-key");
        section.LoadFrom(settings);
        Assert.All(section.Profiles, profile => Assert.Contains("shared by multiple profiles", profile.ApiKeyNote));

        section.Profiles[0].ApiKey = "first-key";
        section.Profiles[1].ApiKey = "second-key";
        section.PrepareSave();
        await section.SaveSecretsOrSideEffectsAsync();

        Assert.Equal("first-key", _manager.GetStoredProfileApiKey(first, names));
        Assert.Equal("second-key", _manager.GetStoredProfileApiKey(second, names));
        Assert.Null(_manager.GetStoredSecret(ProfileApiKeyNames.Stored(first)));
    }

    [Fact]
    public void Removing_an_ambiguous_profile_does_not_assign_the_old_key_to_the_other()
    {
        const string first = "Keyring Smoke";
        const string second = "Keyring-Smoke";
        var settings = new UserSettings { AgentProfiles = [new() { ProfileName = first }, new() { ProfileName = second }] };
        var section = new AgentProfilesSettingsSectionViewModel(_manager);
        _manager.SetSecret(ProfileApiKeyNames.Stored(first), "shared-old-key");
        section.LoadFrom(settings);

        section.Profiles.RemoveAt(0);
        section.PrepareSave();

        Assert.Null(_manager.GetStoredProfileApiKey(second, [second]));
    }

    [Fact]
    public void Renaming_a_profile_updates_active_fallback_discovery_and_synthesis_references()
    {
        var settings = new UserSettings
        {
            ActiveProfileName = "Fast",
            AgentProfiles =
            [
                new() { ProfileName = "Fast", ProviderId = "openai", ModelName = "m1" },
                new()
                {
                    ProfileName = "Main",
                    ProviderId = "openai",
                    ModelName = "m2",
                    FallbackProfileName = "Fast",
                    DiscoveryProfileName = "Fast",
                    SynthesisProfileName = "Fast"
                }
            ]
        };
        var section = new AgentProfilesSettingsSectionViewModel(_manager);
        section.LoadFrom(settings);

        // Simulate clearing the textbox before typing the new name
        section.Profiles[0].ProfileName = "";
        section.Profiles[0].ProfileName = "Fast v2";

        Assert.Equal("Fast v2", section.ActiveProfileName);
        Assert.Equal("Fast v2", section.Profiles[1].FallbackProfileName);
        Assert.Equal("Fast v2", section.Profiles[1].DiscoveryProfileName);
        Assert.Equal("Fast v2", section.Profiles[1].SynthesisProfileName);
        Assert.Contains("Fast v2", section.AvailableFallbackProfiles);

        var saved = new UserSettings();
        section.SaveTo(saved);
        Assert.Equal("Fast v2", saved.ActiveProfileName);
        Assert.Equal("Fast v2", saved.AgentProfiles[1].FallbackProfileName);
        Assert.Equal("Fast v2", saved.AgentProfiles[1].DiscoveryProfileName);
        Assert.Equal("Fast v2", saved.AgentProfiles[1].SynthesisProfileName);
    }

    [Fact]
    public void Deleting_a_profile_clears_dangling_fallback_and_phase_references()
    {
        var settings = new UserSettings
        {
            ActiveProfileName = "Main",
            AgentProfiles =
            [
                new() { ProfileName = "Helper", ProviderId = "openai", ModelName = "m1" },
                new()
                {
                    ProfileName = "Main",
                    ProviderId = "openai",
                    ModelName = "m2",
                    FallbackProfileName = "Helper",
                    DiscoveryProfileName = "Helper",
                    SynthesisProfileName = "Helper"
                }
            ]
        };
        var section = new AgentProfilesSettingsSectionViewModel(_manager);
        section.LoadFrom(settings);

        section.SelectedProfile = section.Profiles[0];
        section.DeleteProfileCommand.Execute(null);

        var remaining = Assert.Single(section.Profiles);
        Assert.Equal(AgentProfilesSettingsSectionViewModel.NoneOption, remaining.FallbackProfileName);
        Assert.Equal(AgentProfilesSettingsSectionViewModel.NoneOption, remaining.DiscoveryProfileName);
        Assert.Equal(AgentProfilesSettingsSectionViewModel.NoneOption, remaining.SynthesisProfileName);
    }
}
