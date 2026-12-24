using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;
using WonderBuild.Core.Llm;
using WonderBuild.Core.Llm.Providers;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>
/// A profile's key is stored under one keyring account, an older copy under a previous name is moved there, and a stored key that
/// cannot be read is an error, never replaced by the profile's environment variable.
/// </summary>
public sealed class StoredApiKeyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WonderBuildStoredKeyTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _profile = "Stored Key " + Guid.NewGuid().ToString("N")[..8];

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ProfileApiKeyNames.Stored(_profile), null);
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    /// <summary>A case-sensitive store, like the macOS Keychain and the Secret Service.</summary>
    private sealed class MemoryStore : ISecretStore
    {
        public Dictionary<string, string> Items { get; } = new(StringComparer.Ordinal);
        public string? Get(string name) => Items.TryGetValue(name, out var value) ? value : null;
        public void Set(string name, string value) => Items[name] = value;
        public void Delete(string name) => Items.Remove(name);
    }

    private sealed class LockedStore : ISecretStore
    {
        public string? Get(string name) => throw new SecretStoreException("The keyring is locked.");
        public void Set(string name, string value) => throw new SecretStoreException("The keyring is locked.");
        public void Delete(string name) => throw new SecretStoreException("The keyring is locked.");
    }

    /// <summary>A system without a keyring: nothing is stored, and saving says which variable to set instead.</summary>
    private sealed class NoKeyring : ISecretStore
    {
        public string? Get(string name) => null;
        public void Set(string name, string value) => throw new SecretStoreException($"No keyring. Set the {name} environment variable instead.");
        public void Delete(string name) { }
    }

    [Fact]
    public void A_key_that_cannot_be_saved_names_the_variable_the_profile_reads()
    {
        var manager = new UserSettingsManager(_root, new NoKeyring());
        string variable = ProfileApiKeyNames.Stored(_profile);

        var error = Assert.Throws<SecretStoreException>(() => manager.SetProfileApiKey(_profile, "key"));

        Assert.Equal($"No keyring. Set the {variable} environment variable instead.", error.Message);
        Environment.SetEnvironmentVariable(variable, "from-variable");
        Assert.Equal("from-variable", manager.GetProfileApiKey(_profile));
    }

    [Fact]
    public void A_key_stored_only_under_the_legacy_name_is_read_and_moved_to_the_keyring_account()
    {
        var store = new MemoryStore();
        store.Set(ProfileApiKeyNames.Legacy(_profile), "old-key");
        var manager = new UserSettingsManager(_root, store);

        Assert.Equal("old-key", manager.GetProfileApiKey(_profile));

        Assert.Equal(new[] { ProfileApiKeyNames.Keyring(_profile) }, store.Items.Keys);
        Assert.Equal("old-key", store.Items[ProfileApiKeyNames.Keyring(_profile)]);
    }

    [Fact]
    public void The_stored_key_wins_over_the_environment_variable()
    {
        var store = new MemoryStore();
        store.Set(ProfileApiKeyNames.Stored(_profile), "stored-key");
        Environment.SetEnvironmentVariable(ProfileApiKeyNames.Stored(_profile), "env-key");

        Assert.Equal("stored-key", new UserSettingsManager(_root, store).GetProfileApiKey(_profile));
    }

    [Fact]
    public void A_stored_key_that_cannot_be_read_is_an_error_even_with_an_environment_variable()
    {
        Environment.SetEnvironmentVariable(ProfileApiKeyNames.Stored(_profile), "env-key");
        var manager = new UserSettingsManager(_root, new LockedStore());

        var ex = Assert.Throws<SecretStoreException>(() => manager.GetProfileApiKey(_profile));
        Assert.Contains("locked", ex.Message);
    }

    [Fact]
    public async Task A_profile_whose_key_cannot_be_read_is_registered_and_says_why_on_every_call()
    {
        var manager = new UserSettingsManager(_root, new LockedStore());
        manager.Current.AgentProfiles = [new ModelProviderConfig { ProfileName = _profile, ProviderId = "openai", ModelName = "m" }];
        manager.Current.ActiveProfileName = _profile;
        var factory = new LlmServiceFactory(manager);

        await factory.InitializeFromSettingsAsync();

        var client = Assert.IsType<UnreadableKeyClient>(factory.Current);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GenerateAsync(new LlmRequest([])));
        Assert.Contains($"'{_profile}' is stored but cannot be read: The keyring is locked.", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in client.GenerateStreamAsync(new LlmRequest([]))) { }
        });
    }

    // The guard below returns on other systems; the analyzer cannot see it reach into the lambda.
    [Fact, System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void Dpapi_A_key_that_cannot_be_decrypted_is_an_error()
    {
        if (!OperatingSystem.IsWindows()) return;
        string vault = Path.Combine(_root, "vault");
        var store = new DpapiFileSecretStore(vault);
        File.WriteAllBytes(Path.Combine(vault, "openai_api_key.dat"), [1, 2, 3, 4]);

        var ex = Assert.Throws<SecretStoreException>(() => store.Get("OPENAI_API_KEY"));
        Assert.Contains("cannot be decrypted", ex.Message);
        Assert.Null(store.Get("OTHER_API_KEY"));
    }
}
