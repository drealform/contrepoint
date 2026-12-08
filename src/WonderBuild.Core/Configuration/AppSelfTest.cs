using WonderBuild.Core.Configuration.Secrets;

namespace WonderBuild.Core.Configuration;

/// <summary>
/// The checks behind <c>--self-test</c>: the release workflow starts each exported app
/// headless with it, so a build that does not start, or a key store that cannot keep a key (the macOS Keychain and the
/// Linux Secret Service are never tried by hand), fails the release instead of a user's first run.
/// </summary>
public static class AppSelfTest
{
    /// <summary>The entry the key store check writes and removes again; never a real profile's name.</summary>
    public const string KeyStoreProbeName = "CONTREPOINT_SELF_TEST_PROBE";

    /// <summary>
    /// Saves a random value under <see cref="KeyStoreProbeName"/>, reads it back and deletes it. Null when it worked;
    /// otherwise what went wrong.
    /// </summary>
    public static string? CheckKeyStore(UserSettingsManager settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string value = "probe-" + Guid.NewGuid().ToString("N");
        try
        {
            settings.SetSecret(KeyStoreProbeName, value);
            string? read = settings.GetStoredSecret(KeyStoreProbeName);
            if (read != value) return read == null ? "the saved key reads back as nothing" : "the saved key reads back different";
            settings.SetSecret(KeyStoreProbeName, string.Empty);
            if (settings.GetStoredSecret(KeyStoreProbeName) != null) return "the key is still there after deleting it";
            return null;
        }
        catch (SecretStoreException ex)
        {
            return ex.Message;
        }
        finally
        {
            try { settings.SetSecret(KeyStoreProbeName, string.Empty); } catch (SecretStoreException) { }
        }
    }
}
