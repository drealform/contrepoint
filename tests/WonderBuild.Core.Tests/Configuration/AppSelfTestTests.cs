using WonderBuild.Core.Configuration;
using WonderBuild.Core.Configuration.Secrets;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>--self-test: the key store keeps, reads and deletes a probe key, and says what went wrong when it cannot.</summary>
public sealed class AppSelfTestTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WonderBuildSelfTest_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class NoKeyring : ISecretStore
    {
        public string? Get(string name) => null;
        public void Set(string name, string value) => throw new SecretStoreException("No keyring to keep the API key in.");
        public void Delete(string name) { }
    }

    /// <summary>Keeps nothing: every write is lost.</summary>
    private sealed class ForgetfulStore : ISecretStore
    {
        public string? Get(string name) => null;
        public void Set(string name, string value) { }
        public void Delete(string name) { }
    }

    [Fact]
    public void A_working_key_store_passes_and_keeps_no_probe()
    {
        var store = new TestSecretStore();
        Assert.Null(AppSelfTest.CheckKeyStore(new UserSettingsManager(_root, store)));
        Assert.Null(store.Get(AppSelfTest.KeyStoreProbeName));
    }

    [Fact]
    public void A_missing_keyring_or_a_store_that_loses_keys_fails_with_the_reason()
    {
        Assert.Contains("No keyring", AppSelfTest.CheckKeyStore(new UserSettingsManager(_root, new NoKeyring())));
        Assert.Equal("the saved key reads back as nothing", AppSelfTest.CheckKeyStore(new UserSettingsManager(_root, new ForgetfulStore())));
    }

    [Fact]
    public void The_self_test_switch_is_read_and_implies_unattended()
    {
        var options = BrainLaunchOptions.Parse(new[] { "Brain.exe", "--wb-brain", "--self-test" }, _ => null);
        Assert.True(options.IsSelfTest);
        Assert.True(options.IsUnattended);
        Assert.False(options.SelfTestSkipsKeyStore);
        Assert.False(BrainLaunchOptions.Parse(new[] { "Brain.exe" }, _ => null).IsSelfTest);

        var startOnly = BrainLaunchOptions.Parse(new[] { "Brain.exe", "--self-test-no-keystore" }, _ => null);
        Assert.True(startOnly.IsSelfTest);
        Assert.True(startOnly.SelfTestSkipsKeyStore);
    }
}
