using WonderBuild.Core.Configuration.Secrets;

namespace WonderBuild.Core.Tests.Configuration;

/// <summary>
/// The key store for a test's UserSettingsManager. Windows keeps the real DPAPI store (its files under the test's own
/// folder); Linux and macOS get one in memory, so a test never writes into the user's Keychain or keyring, and needs
/// none (CI runners have none).
/// </summary>
internal sealed class TestSecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _items = new(StringComparer.Ordinal);

    public static ISecretStore? ForThisPlatform() => OperatingSystem.IsWindows() ? null : new TestSecretStore();

    public string? Get(string name) => _items.TryGetValue(name, out var value) ? value : null;
    public void Set(string name, string value) => _items[name] = value;
    public void Delete(string name) => _items.Remove(name);
}
