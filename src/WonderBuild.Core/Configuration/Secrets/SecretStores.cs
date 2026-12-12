namespace WonderBuild.Core.Configuration.Secrets;

/// <summary>Picks the secret store for the platform the Brain runs on.</summary>
public static class SecretStores
{
    /// <summary>The service name keys are filed under in the Keychain and the Secret Service.</summary>
    public const string DefaultService = "Contrepoint";

    /// <summary>
    /// The store for this platform. <paramref name="profileFolder"/> is the profile's app folder; a profile other than the
    /// default one (tests, isolated e2e windows) gets its own Keychain and Secret Service entries, as it gets its own
    /// vault folder on Windows.
    /// </summary>
    public static ISecretStore ForCurrentPlatform(string profileFolder, bool isDefaultProfile)
    {
        if (OperatingSystem.IsWindows()) return new DpapiFileSecretStore(Path.Combine(profileFolder, "vault"));

        string service = isDefaultProfile ? DefaultService : $"{DefaultService}:{profileFolder}";
        if (OperatingSystem.IsMacOS())
        {
            // The Keychain store refuses spaces in the service name, and profile paths can hold them: a hash of the path
            // instead, still reading (and clearing) keys saved under the full path before.
            return isDefaultProfile
                ? new MacKeychainSecretStore(DefaultService)
                : new MacKeychainSecretStore(MacProfileService(profileFolder), legacyService: service);
        }
        if (OperatingSystem.IsLinux()) return new SecretServiceSecretStore(service);

        throw new PlatformNotSupportedException("Contrepoint keeps API keys only on Windows, macOS and Linux.");
    }

    /// <summary>
    /// The Keychain service name of a profile other than the default one: <c>Contrepoint:</c> and the first 12 hex
    /// characters of the SHA-256 of its folder as given. Stable across runs (never string.GetHashCode, which is not).
    /// </summary>
    public static string MacProfileService(string profileFolder)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(profileFolder));
        return $"{DefaultService}:{Convert.ToHexStringLower(hash)[..12]}";
    }
}
