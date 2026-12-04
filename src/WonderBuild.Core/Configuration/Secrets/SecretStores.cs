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
        if (OperatingSystem.IsMacOS()) return new MacKeychainSecretStore(service);
        if (OperatingSystem.IsLinux()) return new SecretServiceSecretStore(service);

        throw new PlatformNotSupportedException("Contrepoint keeps API keys only on Windows, macOS and Linux.");
    }
}
