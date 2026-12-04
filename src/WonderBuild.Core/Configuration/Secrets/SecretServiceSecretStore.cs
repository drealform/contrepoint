namespace WonderBuild.Core.Configuration.Secrets;

/// <summary>
/// Linux: the freedesktop Secret Service (GNOME Keyring, KWallet), through secret-tool from libsecret. secret-tool
/// store reads the secret from stdin, so it never appears in a process's arguments.
/// </summary>
public sealed class SecretServiceSecretStore : ISecretStore
{
    private const string Tool = "secret-tool";

    private readonly ICommandRunner _runner;
    private readonly string _service;

    public SecretServiceSecretStore(string service, ICommandRunner? runner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        _service = service;
        _runner = runner ?? new ProcessCommandRunner();
    }

    public string? Get(string name)
    {
        CommandResult result;
        try
        {
            result = _runner.Run(Tool, ["lookup", "service", _service, "account", name]);
        }
        catch (SecretStoreException ex) when (ex.InnerException is System.ComponentModel.Win32Exception)
        {
            // No secret-tool means no keyring to have stored anything in; an environment variable may hold the key.
            return null;
        }
        catch (SecretStoreException ex)
        {
            throw new SecretStoreException($"The keyring cannot be read ({ex.Message}). Unlock it and try again.", ex);
        }

        // Not found is exit 1 with nothing on stderr; a missing or locked keyring says why on stderr.
        if (result.ExitCode != 0)
        {
            string error = result.StandardError.Trim();
            if (error.Length == 0 || IsNoSecretService(error)) return null;
            throw new SecretStoreException($"The keyring cannot be read ({error}). Unlock it and try again.");
        }
        return result.StandardOutput.TrimEnd('\r', '\n');
    }

    public void Set(string name, string value)
    {
        CommandResult result;
        try
        {
            result = _runner.Run(Tool, ["store", $"--label=Contrepoint {name}", "service", _service, "account", name], value);
        }
        catch (SecretStoreException ex)
        {
            throw Unavailable(name, ex.Message, ex);
        }
        if (result.ExitCode != 0) throw Unavailable(name, result.StandardError.Trim(), null);
    }

    public void Delete(string name)
    {
        CommandResult result;
        try
        {
            result = _runner.Run(Tool, ["clear", "service", _service, "account", name]);
        }
        catch (SecretStoreException ex)
        {
            throw Unavailable(name, ex.Message, ex);
        }
        // clear succeeds with nothing to clear; a non-zero exit with a reason means the keyring is not reachable.
        if (result.ExitCode != 0 && !string.IsNullOrWhiteSpace(result.StandardError)) throw Unavailable(name, result.StandardError.Trim(), null);
    }

    /// <summary>
    /// No Secret Service on the session bus (no D-Bus session, or no keyring daemon): nothing can have been stored, so
    /// an environment variable may supply the key. Not verified on a real Linux machine yet (docs/linux-wsl-check.md).
    /// </summary>
    internal static bool IsNoSecretService(string error) =>
        error.Contains("org.freedesktop.secrets", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("D-Bus", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("DBus", StringComparison.OrdinalIgnoreCase);

    private static SecretStoreException Unavailable(string name, string reason, Exception? inner) =>
        new($"No keyring to keep the API key in ({reason}). Install and unlock a Secret Service keyring such as GNOME " +
            $"Keyring or KWallet (secret-tool comes with libsecret), or set the {name} environment variable instead.", inner);
}
