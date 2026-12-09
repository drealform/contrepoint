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
    /// How long the self-test waits for the main view model's startup (history, last session, LLM clients). Generous:
    /// a CI runner is slow, and a good build must not fail on time alone.
    /// </summary>
    public static readonly TimeSpan InitializationTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Waits for the main view model's startup step, which each app starts in the background after the window is shown.
    /// <paramref name="initialization"/> completes with the exception that step ended with, or null when it worked. Null
    /// when it finished cleanly; otherwise what went wrong (it failed, it never started, or it took too long).
    /// </summary>
    public static async Task<string?> CheckInitializationAsync(Task<Exception?>? initialization, TimeSpan timeout, CancellationToken ct = default)
    {
        if (initialization == null) return "the main view model's startup did not start";
        var finished = await Task.WhenAny(initialization, Task.Delay(timeout, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (finished != initialization) return $"the main view model's startup did not finish within {timeout.TotalSeconds:0} s";
        return await initialization.ConfigureAwait(false) is { } error ? $"the main view model's startup failed: {error.Message}" : null;
    }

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
